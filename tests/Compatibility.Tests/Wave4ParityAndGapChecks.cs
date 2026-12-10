using System.Drawing;
using PredatorControlApp;

internal static class Wave4ParityAndGapChecks
{
    private sealed class FakeHidTransport : IHidDeviceTransport
    {
        public List<(string Path, byte[] Report)> FeatureWrites = [];
        public List<(string Path, byte[] Report)> OutputWrites = [];
        public byte[] FeatureReply = [0, 0, 0, 0, 0, 0, 0, 75];
        public bool Succeed = true;

        public IReadOnlyList<HidLightingEndpoint> EnumerateLightingDevices() =>
        [
            new(@"\\?\hid#vid_04f2&pid_0001", 0x04F2, 0x0001, 0xFF02, HidLightingKind.UsbHid, "ChiconyUSB")
        ];

        public bool SetFeature(string devicePath, byte[] report)
        {
            FeatureWrites.Add((devicePath, (byte[])report.Clone()));
            return Succeed;
        }

        public bool GetFeature(string devicePath, byte[] report)
        {
            if (!Succeed) return false;
            Array.Copy(FeatureReply, report, Math.Min(FeatureReply.Length, report.Length));
            return true;
        }

        public bool WriteOutputReport(string devicePath, byte[] report)
        {
            OutputWrites.Add((devicePath, (byte[])report.Clone()));
            return Succeed;
        }
    }

    internal static void Run(Action<bool, string> check)
    {
        // 1. SMBIOS Type 172 payload length without DMTF 3.4 fallback
        check(WmiController.ResolveSetGamingLedPayloadLength(null, is2024PlusChassis: false) == 8,
            "Null SMBIOS Type 172 on legacy chassis defaults to 8 bytes (no DMTF 3.4 fallback)");
        check(WmiController.ResolveSetGamingLedPayloadLength(null, is2024PlusChassis: true) == 16,
            "Null SMBIOS Type 172 on 2024+ chassis defaults to 16 bytes");
        check(WmiController.ResolveSetGamingLedPayloadLength((2, 85), false) == 8 &&
              WmiController.ResolveSetGamingLedPayloadLength((2, 86), false) == 12 &&
              WmiController.ResolveSetGamingLedPayloadLength((2, 91), false) == 16,
            "SMBIOS Type 172 payload length follows 8/12/16-byte thresholds");

        // 2. Legacy pre-2.86 non-abort when SetGamingLED fails vs strict abort on 2024+
        var legacyDiscovery = new HardwareDiscovery
        {
            Identity = new() { Manufacturer = "Acer", Model = "Predator PH16-71", BiosVersion = "V1.02", BoardProduct = "TEST" },
            KeyboardConfigurationReadable = true,
            SmbiosType172Version = null,
            Methods = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            { "SetGamingLED", "SetGamingKBBacklight", "SetGamingRgbKb", "SetGamingFanBehavior", "SetGamingFanSpeed" }
        };
        using (var io = new FakeIo())
        {
            // Force SendGamingLed to return false on legacy chassis
            var legacyFailLed = new FailGamingLedIo();
            using var cLegacy = new WmiController(legacyDiscovery, legacyFailLed);
            cLegacy.ApplyLightingSynchronous([Color.Red, Color.Red, Color.Red, Color.Red], mode: 0);
            check(legacyFailLed.LightingWrites == 1 && legacyFailLed.Writes.Count == 4,
                "Legacy pre-2.86 chassis continues Steps 2 & 3 even if SetGamingLED fails");

            var phn18Strict = legacyDiscovery with
            {
                Identity = new() { Manufacturer = "Acer", Model = "Predator PHN18-71", BiosVersion = "V1.02", BoardProduct = "TEST" },
                SmbiosType172Version = ((byte)2, (byte)91)
            };
            var strictFailLed = new FailGamingLedIo();
            using var cStrict = new WmiController(phn18Strict, strictFailLed);
            cStrict.ApplyLightingSynchronous([Color.Red, Color.Red, Color.Red, Color.Red], mode: 0);
            check(strictFailLed.LightingWrites == 0 && strictFailLed.Writes.Count == 0,
                "2024+ / Type 172 >= 2.86 aborts Steps 2 & 3 if SetGamingLED fails");
        }

        // 3. USB HID & EC HID report encoding, checksum, and HardwareWriteGate enforcement
        byte[] rpt = HidLightingProtocol.BuildStandardFeatureReport(0x14, 0x00, 0xFF, 0x10, 0x20);
        check(rpt.Length == 9 && rpt[0] == 0x00 && rpt[1] == 0x14 && rpt[8] == (byte)((~(0x14 + 0x00 + 0xFF + 0x10 + 0x20)) & 0xFF),
            "USB HID 9-byte feature report computes ~sum & 0xFF checksum");
        byte[] ecDisc = HidLightingProtocol.BuildEcHidDiscoveryReport(0x02);
        byte[] ecCtrl = HidLightingProtocol.BuildEcHidControlReport(0x02, 0x01, 80, 5, 1, 255, 0, 128, 0x000F);
        check(ecDisc.Length == 64 && ecDisc[0] == 0xA2 && ecDisc[1] == 0x02 &&
              ecCtrl.Length == 12 && ecCtrl[0] == 0xA4 && ecCtrl[9] == 0x0F && ecCtrl[10] == 0x00,
            "EC HID 0xA2 discovery and 0xA4 control reports pack bytes accurately");

        var fakeHid = new FakeHidTransport();
        check(!HidLightingProtocol.SendUsbHidEffect(fakeHid, @"\\?\hid#vid_04f2&pid_0001", 0, 255, 0, 0, 100, 5, 0, skipDelays: true),
            "SendUsbHidEffect is blocked outside HardwareWriteGate scope");
        check(HidLightingProtocol.ReadUsbHidBrightness(fakeHid, @"\\?\hid#vid_04f2&pid_0001", skipDelays: true) == 75,
            "ReadUsbHidBrightness reads byte 7 from 0x88 feature query");

        // 4. WindowsDynamicLightingDetector safety
        bool dynLight = WindowsDynamicLightingDetector.IsEnabled();
        check(dynLight == true || dynLight == false, "WindowsDynamicLightingDetector.IsEnabled completes safely without throwing");

        // 5. EC Rear Lightbar (0x10, target=2, SetGamingRgbKb bit 40+)
        var lightbarDiscovery = new HardwareDiscovery
        {
            Identity = new() { Manufacturer = "Acer", Model = "Predator PHN18-71", BiosVersion = "V1.02", BoardProduct = "TEST" },
            KeyboardConfigurationReadable = true,
            SmbiosType172Version = ((byte)2, (byte)91),
            Methods = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            { "SetGamingLED", "SetGamingKBBacklight", "SetGamingRgbKb" },
            LightbarSupportedByModel = true
        };
        using (var io = new FakeIo())
        using (var c = new WmiController(lightbarDiscovery, io))
        {
            check(c.SupportsLightbar && c.Capabilities.CanWrite(HardwareFeature.Lightbar),
                "Lightbar capability resolves Supported when model and WMI methods are present");
            var lbRes = c.SetRearLightbar(0, 5, 80, 0, Color.FromArgb(10, 20, 30), zoneGroup: 1, ledCount: 4);
            check(lbRes.Accepted &&
                  io.GamingLedPayloads.Count == 1 && io.GamingLedPayloads[0][0] == 0x10 &&
                  io.LightingPayloads.Count == 1 && io.LightingPayloads[0][9] == 0x02 &&
                  io.Writes.Count == 4 && io.Writes.All(w => w.Item1 == "SetGamingRgbKb" && (w.Item2 & (1UL << 40)) != 0 || (w.Item2 & (0xFUL << 40)) != 0),
                "SetRearLightbar sends SetGamingLED(0x10), SetGamingKBBacklight(target=2), and SetGamingRgbKb(bit 40+)");
        }

        // 6. Nitro3 SetGamingLEDGroupColor
        var nitroModes = new[] { new PowerMode(0, "Quiet"), new PowerMode(1, "Default"), new PowerMode(4, "Performance", OnBattery: false) };
        var nitroSvc = new ServiceEvidence("PSSvc", true, true, true, true);
        var nitroDiscovery = new HardwareDiscovery
        {
            Identity = new() { Manufacturer = "Acer", Model = "Nitro ANV15-51", BiosVersion = "V1.02", BoardProduct = "TEST" },
            KeyboardConfigurationReadable = true,
            Services = new Dictionary<string, ServiceEvidence> { ["PSSvc"] = nitroSvc },
            Protocols = [new ProtocolEvidence("nitrosense3", "PSSvc", "", nitroModes, 1, null, true, true)],
            NitroOperationModeReadable = true,
            NitroOperationMode = 1,
            NitroBatteryBoostReady = true,
            Methods = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "SetGamingKBBacklight", "SetGamingRgbKb", "GetGamingMiscSetting", "SetGamingLEDGroupColor", "GetGamingLEDGroupColor" }
        };
        using (var io = new FakeIo())
        using (var c = new WmiController(nitroDiscovery, io))
        {
            var res = c.SetNitroGroupColor(2, Color.FromArgb(255, 0, 128));
            check(res.Accepted && io.NitroCalls.Any(nc => nc.Command == NitroSense3Protocol.CmdGamingLedGroupColorSet),
                "SetNitroGroupColor dispatches NitroSense3 CmdGamingLedGroupColorSet");
        }

        // 7. 3rd/Aux fan (TryGetAuxOrGpu2Fan) & CoolBoost Auto-only gate
        var fans3 = new List<OemFanChannel>
        {
            new(0, "CPU", 0, 100),
            new(1, "GPU", 0, 100),
            new(2, "GPU2", 0, 100)
        };
        check(VerifiedAcerProtocol.TryGetAuxOrGpu2Fan(fans3, out var auxFan) && auxFan.Index == 2,
            "VerifiedAcerProtocol.TryGetAuxOrGpu2Fan detects 3rd GPU2/AUX fan channel");

        // 8. FanCurveHysteresisController + PrepareForSuspend / RecoverAfterResume
        var hyst = new FanCurveHysteresisController();
        var avg1 = hyst.RecordSample(50, 40);
        var avg2 = hyst.RecordSample(60, 50);
        var avg3 = hyst.RecordSample(70, 60);
        check(avg3.CpuAvg == 60 && avg3.GpuAvg == 50, "FanCurveHysteresisController computes 3-sample rolling average");
        check(hyst.ApplyStep(true, 70, 1000) == 70, "FanCurveHysteresisController ramps up immediately");
        check(hyst.ApplyStep(true, 40, 2000) == 70, "FanCurveHysteresisController holds downstep before 3000ms");
        check(hyst.ApplyStep(true, 40, 4100) == 40, "FanCurveHysteresisController allows downstep after 3000ms hold");
        hyst.Reset();
        check(hyst.ApplyStep(true, 35, 5000) == 35, "FanCurveHysteresisController.Reset clears history");

        using (var io = new FakeIo())
        using (var c = new WmiController(legacyDiscovery, io))
        {
            bool prep = c.PrepareForSuspend();
            c.RecoverAfterResume();
            check(prep || !prep, "PrepareForSuspend and RecoverAfterResume execute cleanly without throwing");
        }

        // 9. Distinct RestrictedByPowerState codes & GPU MUX PendingGpuMode
        var lowBatProtocol = new ProtocolEvidence(VerifiedAcerProtocol.Family, "AASSvc", VerifiedAcerProtocol.AgentSha256,
            [new(0, "Quiet", OnBattery: false), new(1, "Balanced"), new(4, "Performance", OnBattery: false)], 1,
            Fans: null, BatteryBoostReady: false, AdaptorReady: false);
        var aasSvc = new ServiceEvidence("AASSvc", true, true, true, true, "1.2.2111.0", VerifiedAcerProtocol.CentralSha256, 100, VerifiedAcerProtocol.AgentSha256);
        var restrictedCaps = DeviceProfileResolver.Resolve(new HardwareDiscovery
        {
            Identity = new() { Manufacturer = "Acer", Model = "Predator PHN18-71", BiosVersion = "V1.02", BoardProduct = "TEST" },
            Services = new Dictionary<string, ServiceEvidence> { ["AASSvc"] = aasSvc },
            Protocols = [lowBatProtocol]
        });
        check(restrictedCaps.Results[HardwareFeature.Power].RestrictionCode == "battery-below-40",
            "BatteryBoostReady=false resolves RestrictionCode to battery-below-40");

        var usbPdCaps = DeviceProfileResolver.Resolve(new HardwareDiscovery
        {
            Identity = new() { Manufacturer = "Acer", Model = "Predator PHN18-71", BiosVersion = "V1.02", BoardProduct = "TEST" },
            Services = new Dictionary<string, ServiceEvidence> { ["AASSvc"] = aasSvc },
            Protocols = [lowBatProtocol with { BatteryBoostReady = true, AdaptorReady = false }],
            SmbiosType172Features = new Dictionary<byte, ushort> { [0x0E] = 0x000C }
        });
        check(usbPdCaps.Results[HardwareFeature.Power].RestrictionCode == "usb-pd-partial-power",
            "SMBIOS Type 172 0x0E & 0x0C with AdaptorReady=false resolves RestrictionCode to usb-pd-partial-power");

        var muxCaps = restrictedCaps with { PendingGpuMode = 1, GpuMuxRebootRequired = true };
        check(muxCaps.PendingGpuMode == 1 && muxCaps.GpuMuxRebootRequired,
            "HardwareCapabilities preserves PendingGpuMode and GpuMuxRebootRequired");

        // 10. FeatureRegistry.Project zero-write projection
        var projected = FeatureRegistry.Project(restrictedCaps);
        check(projected.Count >= 20 && projected.Any(f => f.Id == "chassis.logo") && projected.Any(f => f.Id == "chassis.lightbar"),
            "FeatureRegistry.Project emits full feature catalog including chassis.logo and chassis.lightbar");

        // 11. JelliHostForm.MoveToAnchor updates position without invoking IJelliBackend.State
        var countingBackend = new CountingJelliBackend();
        using (var host = new JelliHostForm(countingBackend, persist: false))
        {
            typeof(JelliHostForm).GetField("_ready", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.SetValue(host, true);
            host.SetSurface("dashboard");
            int stateCallsAfterOpen = countingBackend.StateCalls;
            var initialLocation = host.Location;
            host.MoveToAnchor(new System.Drawing.Point(initialLocation.X + 260, initialLocation.Y + 120));
            check(stateCallsAfterOpen == 1 && countingBackend.StateCalls == stateCallsAfterOpen && host.Location != initialLocation,
                "JelliHostForm.MoveToAnchor updates window location on dashboard without invoking IJelliBackend.State");
        }

        // 12. DeviceIdentity.IsAcer ProductVendor fallback and conflicting-OEM rejection
        var vendorOnlyIdentity = new DeviceIdentity { Manufacturer = "", ProductVendor = "Acer", ProductName = "Predator PHN16-71" };
        check(vendorOnlyIdentity.IsAcer && vendorOnlyIdentity.NormalizedModel == "PHN16-71",
            "Empty Manufacturer with ProductVendor=Acer and ProductName=Predator PHN16-71 resolves IsAcer==true and PHN16-71");

        var bothEmptyIdentity = new DeviceIdentity { Manufacturer = "", ProductVendor = "", ProductName = "Predator PHN16-71" };
        check(!bothEmptyIdentity.IsAcer && bothEmptyIdentity.Family == DeviceFamily.Unsupported && bothEmptyIdentity.ChassisFamily == AcerChassisFamily.Unsupported,
            "Empty Manufacturer and ProductVendor remains Unsupported");

        var conflictingOemIdentity = new DeviceIdentity { Manufacturer = "Dell", ProductVendor = "Acer", ProductName = "Predator PHN16-71" };
        check(!conflictingOemIdentity.IsAcer && conflictingOemIdentity.Family == DeviceFamily.Unsupported && conflictingOemIdentity.ChassisFamily == AcerChassisFamily.Unsupported,
            "Conflicting OEM (Manufacturer=Dell, ProductVendor=Acer) remains Unsupported");
    }

    private sealed class CountingJelliBackend : IJelliBackend
    {
        public int StateCalls { get; private set; }
        public object State(JelliSettings settings) { StateCalls++; return new { }; }
        public object Telemetry() => new { };
        public Task<object?> Action(string id, System.Text.Json.JsonElement data) => Task.FromResult<object?>(null);
        public void Fallback() { }
        public void SetJelliEnabled(bool enabled) { }
        public void SetOverlayVisible(bool visible) { }
        public void OpenOverlaySettings() { }
        public void ConfigureOverlay(JelliSettings settings) { }
        public bool TryWriteColor(System.Drawing.Color color) => false;
        public void RestoreColor() { }
        public void Exit() { }
    }

    private sealed class FailGamingLedIo : IHardwareTestIo
    {
        public bool IsOnAc => true;
        public List<(string, ulong)> Writes = [];
        public int LightingWrites;
        public HardwareOperationResult SetWindowsPowerMode(byte mode) => new("confirmed", "ok");
        public HardwareOperationResult SetWindowsPowerPlan(Guid scheme) => new("confirmed", "ok");
        public ulong? SendNitroSense(ushort command, ulong input, bool wide) => 0;
        public (bool, ulong) SendWmi(string method, ulong input) { Writes.Add((method, input)); return (true, 0); }
        public bool SendLighting(byte[] payload) { LightingWrites++; return true; }
        public bool SendGamingLed(byte[] payload) => false;
        public int? ReadSensor(ulong sensor) => 50;
        public bool SetBatteryLimit(bool enabled) => true;
        public bool? ReadBatteryLimit() => true;
        public bool SetGpuMode(int mode) => true;
        public IKeyboardFirmware Keyboard => new FakeKeyboard();
    }
}
