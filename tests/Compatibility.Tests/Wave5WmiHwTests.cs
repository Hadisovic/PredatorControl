using System.Drawing;
using PredatorControlApp;

internal static class Wave5WmiHwTests
{
    private sealed class Wave5TestIo : IHardwareTestIo, IDisposable
    {
        public List<(string Method, ulong Input)> Writes = [];
        public List<byte[]> LightingPayloads = [];
        public List<byte[]> GamingLedPayloads = [];
        public Func<uint, ulong?>? ReadMiscHandler;
        public Func<string, ulong, (bool, ulong)>? ReadWmiHandler;
        public bool Succeed = true;
        public bool FailFanBehaviorMode1;
        public bool ManualFanActiveFlag { get; set; }
        public FakeKeyboard KeyboardIo = new();
        public IKeyboardFirmware Keyboard => KeyboardIo;
        public bool IsOnAc => true;

        public (bool, ulong) SendWmi(string method, ulong input)
        {
            Writes.Add((method, input));
            if (FailFanBehaviorMode1 && method == "SetGamingFanBehavior" && ((input >> 16) & 0x3F) == 1)
                return (false, 1UL);
            return (Succeed, Succeed ? 0UL : 1UL);
        }

        public ulong? ReadGamingMiscSetting(uint input) => ReadMiscHandler != null ? ReadMiscHandler(input) : null;
        public bool SendLighting(byte[] payload) { LightingPayloads.Add((byte[])payload.Clone()); return Succeed; }
        public bool SendGamingLed(byte[] payload) { GamingLedPayloads.Add((byte[])payload.Clone()); return Succeed; }
        public (bool, ulong) ReadWmi(string method, ulong input) => ReadWmiHandler != null ? ReadWmiHandler(method, input) : (false, 0UL);
        public HardwareOperationResult SetWindowsPowerMode(byte mode) => new("confirmed", "Synthetic");
        public HardwareOperationResult SetWindowsPowerPlan(Guid scheme) => new("confirmed", "Synthetic");
        public ulong? SendNitroSense(ushort command, ulong input, bool wide) => null;
        public int? ReadSensor(ulong sensor) => null;
        public bool SetBatteryLimit(bool enabled) => Succeed;
        public bool? ReadBatteryLimit() => null;
        public bool SetGpuMode(int mode) => Succeed;
        public int AgentFanWrites;
        public HardwareOperationResult SetReviewedAgentFanMode(byte mode, byte? cpuSpeed, byte? gpuSpeed)
        {
            AgentFanWrites++;
            return new(Succeed ? "confirmed" : "failed", "Synthetic agent fan");
        }
        public void Dispose() { }
    }

    public static void Run(Action<bool, string> check)
    {
        // 1. Export mismatch: Results.*.Confidence must match Resolutions.*.Confidence
        var phn72 = new HardwareDiscovery
        {
            Identity = new() { Manufacturer = "Acer", ProductVendor = "Acer", Model = "Predator PHN16-72", ProductName = "Predator PHN16-72", GpuNames = ["Intel(R) UHD Graphics", "NVIDIA GeForce RTX 4060 Laptop GPU"] },
            Methods = new HashSet<string>(["GetGamingSysInfo", "SetGamingFanBehavior", "SetGamingFanSpeed", "SetGamingKBBacklight", "SetGamingRgbKb", "SetGamingLED", "GetGamingMiscSetting", "SetGamingMiscSetting"]),
            PredatorDirectOperationModeReadable = true,
            PredatorOperationMode = 1,
            PredatorOperationModes = DynamicDeviceProfileCatalog.PredatorStandardModes,
            WmiMuxReadable = true,
            BatteryStatusReadable = true,
            BatteryLimitEnabled = false
        };
        var phn72Caps = DeviceProfileResolver.Resolve(phn72);
        bool confMatch = phn72Caps.Results.All(kv => kv.Value.Confidence == phn72Caps.Resolutions[kv.Key].Confidence);
        check(confMatch && phn72Caps.Results[HardwareFeature.Power].Confidence == ConfidenceLevel.High &&
              phn72Caps.Results[HardwareFeature.FanManual].Confidence == ConfidenceLevel.Medium,
            "Results.*.Confidence matches Resolutions.*.Confidence");

        // 2. Predator WMI power-mode readback verification (#159 item 1)
        using (var io = new Wave5TestIo { ReadMiscHandler = _ => (0UL << 8) | 0x00UL }) // mismatch: returns mode 0 when mode 4 requested
        using (var ctrl = new WmiController(phn72, io))
        {
            var mismatchRes = ctrl.SetPowerMode(4);
            check(!mismatchRes.Accepted && mismatchRes.Status == "failed" && mismatchRes.Code == "readback-mismatch",
                "ApplyPredatorOperationModeWmi fails on readback mismatch instead of bypassing in production");
        }
        using (var io = new Wave5TestIo { ReadMiscHandler = _ => null })
        using (var ctrl = new WmiController(phn72, io))
        {
            var unverifiedRes = ctrl.SetPowerMode(4);
            check(unverifiedRes.Status == "unverified" && !unverifiedRes.Confirmed,
                "ApplyPredatorOperationModeWmi returns unverified when readback is unavailable");
        }

        // 3. MUX bios-dgpu-only reachable & WmiMuxReadable=false blocks speculative mux=7 (#159 item 4)
        var dgpuLocked = phn72 with
        {
            Services = new Dictionary<string, ServiceEvidence>
            {
                ["AASSvc"] = new("AASSvc", true, true, true, true, "1.2.2108.0", VerifiedAcerProtocol.CentralSha256_2108, 1234, VerifiedAcerProtocol.AgentSha256_2108)
            },
            GpuModeMask = 0,
            WmiMuxReadable = null
        };
        var dgpuLockedCaps = DeviceProfileResolver.Resolve(dgpuLocked);
        check(dgpuLockedCaps.Results[HardwareFeature.GpuMux].Status == CapabilityStatus.RestrictedByFirmware &&
              dgpuLockedCaps.Results[HardwareFeature.GpuMux].RestrictionCode == "bios-dgpu-only" &&
              !dgpuLockedCaps.Results[HardwareFeature.GpuMux].CanWrite,
            "Operational AASSvc with GpuModeMask=0 resolves RestrictedByFirmware (bios-dgpu-only)");

        var noMuxWmi = phn72 with { GpuModeMask = 0, WmiMuxReadable = false };
        var noMuxCaps = DeviceProfileResolver.Resolve(noMuxWmi);
        check(!noMuxCaps.SupportsGpuMux && noMuxCaps.GpuModeMask == 0,
            "WmiMuxReadable=false prevents speculative mux=7 fallback");

        // 4. MachineType=0 NitroSense3 & desktops not classified as Predator (#159 item 5)
        var an51552 = new HardwareDiscovery
        {
            Identity = new() { Manufacturer = "Acer", ProductVendor = "Acer", Model = "Nitro AN515-52", ProductName = "Nitro AN515-52" },
            Methods = new HashSet<string>(["GetGamingMiscSetting", "SetGamingMiscSetting", "SetGamingKBBacklight", "SetGamingRgbKb"]),
            PredatorDirectOperationModeReadable = true,
            PredatorOperationMode = 1
        };
        var an51552Caps = DeviceProfileResolver.Resolve(an51552);
        check(!an51552Caps.ProfileId.StartsWith("predator-", StringComparison.OrdinalIgnoreCase) && an51552Caps.PowerModes.Count == 0,
            "MachineType=0 Nitro AN515-52 is not misclassified as Predator");

        var po3650 = new HardwareDiscovery
        {
            Identity = new() { Manufacturer = "Acer", ProductVendor = "Acer", Model = "Predator PO3-650", ProductName = "Predator PO3-650" },
            Methods = new HashSet<string>(["GetGamingMiscSetting", "SetGamingMiscSetting", "SetGamingKBBacklight", "SetGamingRgbKb"]),
            PredatorDirectOperationModeReadable = true,
            PredatorOperationMode = 1
        };
        var po3650Caps = DeviceProfileResolver.Resolve(po3650);
        check(!po3650Caps.ProfileId.StartsWith("predator-", StringComparison.OrdinalIgnoreCase) && po3650Caps.PowerModes.Count == 0,
            "MachineType=0 desktop PO3-650 is not misclassified as Predator laptop");

        // 5. Lightbar requires SetGamingLED & SetRearLightbar len==8 uses scalar (#159 item 6)
        var lightbarMissingLed = new HardwareDiscovery
        {
            Identity = new() { Manufacturer = "Acer", ProductVendor = "Acer", Model = "Predator PHN16-71", ProductName = "Predator PHN16-71" },
            Methods = new HashSet<string>(["SetGamingKBBacklight", "SetGamingRgbKb"]),
            LightbarSupportedByModel = true
        };
        check(!DeviceProfileResolver.Resolve(lightbarMissingLed).CanWrite(HardwareFeature.Lightbar),
            "Lightbar capability requires SetGamingLED method");

        var lightbarLegacy = lightbarMissingLed with
        {
            Methods = new HashSet<string>(["SetGamingLED", "SetGamingKBBacklight", "SetGamingRgbKb"]),
            SmbiosType172Version = null
        };
        using (var io = new Wave5TestIo())
        using (var ctrl = new WmiController(lightbarLegacy, io))
        {
            var lbRes = ctrl.SetRearLightbar(0, 5, 100, 0, Color.Cyan, 1, 4);
            check(lbRes.Accepted && io.Writes.Any(w => w.Method == "SetGamingLED" && w.Input == 0xFFF5000000000010UL),
                "SetRearLightbar len==8 uses scalar SetGamingLED without IndexOutOfRangeException");
        }

        // 6. WMI manual fan FanCurveSafety & RecoverAutomaticFans (#159 item 9)
        using (var io = new Wave5TestIo())
        using (var ctrl = new WmiController(phn72, io))
        {
            ctrl.ObserveTelemetry(new TelemetrySnapshot(95, 95, 3000, 3000, PowerLineStatus.Online));
            bool ok = ctrl.SetFanSpeed(10, 10);
            int expectedFloor = FanCurveSafety.FloorSpeed(95, 95);
            check(ok && ctrl.CustomCpuFanSpeed == expectedFloor && ctrl.CustomGpuFanSpeed == expectedFloor &&
                  io.Writes.Any(w => w.Method == "SetGamingFanSpeed" && (w.Input >> 8) == (ulong)expectedFloor),
                "acer-wmi-fans SetFanSpeed enforces FanCurveSafety floor and saves floored speed");

            io.FailFanBehaviorMode1 = true;
            ctrl.RecoverAutomaticFans();
            check(io.ManualFanActiveFlag,
                "RecoverAutomaticFans preserves ManualFanActive flag when SetFanBehavior(1) fails");

            io.FailFanBehaviorMode1 = false;
            ctrl.RecoverAutomaticFans();
            check(!io.ManualFanActiveFlag,
                "RecoverAutomaticFans clears ManualFanActive flag when SetFanBehavior(1) succeeds");
        }

        // 7. Keyboard write-gate feature isolation (#159 item 11)
        var kbTimeoutOnly = new HardwareDiscovery
        {
            Identity = new() { Manufacturer = "Acer", ProductVendor = "Acer", Model = "Nitro AN515-58", ProductName = "Nitro AN515-58" },
            KeyboardConfigurationReadable = true
        };
        var excludePower = new DeviceProfile("test-timeout-only", "AN515-58", "Test profile",
            Array.Empty<FeatureBinding>(), Array.Empty<PowerMode>(),
            new(KeyboardKind.Binary, "Test", IdleTimeoutSupported: true, PowerToggleSupported: true),
            new Dictionary<string, ulong>(), UnsupportedFeatures: new HashSet<HardwareFeature> { HardwareFeature.KeyboardPower });
        using (var io = new Wave5TestIo())
        using (var ctrl = new WmiController(kbTimeoutOnly, io, [excludePower]))
        {
            var res = ctrl.KeyboardControl.Apply(true, null);
            check(!res.Confirmed && io.KeyboardIo.Writes == 0,
                "KeyboardControl.Apply(power) is blocked when KeyboardPower is excluded even if KeyboardTimeout is writable");
        }

        // 8. SetStaticColor brightness validation & SetChassisLogo full readback (#159 item 16)
        var rgbPhn72 = phn72 with
        {
            Methods = phn72.Methods.Concat(["SetGamingLEDColor", "SetGamingLEDBehavior", "GetGamingLEDColor", "GetGamingLEDBehavior"]).ToHashSet(),
            EcLogoSupportedByModel = true
        };
        using (var io = new Wave5TestIo
        {
            ReadWmiHandler = (m, _) => m switch
            {
                "GetGamingLEDBehavior" => (true, 1UL << 16), // Static
                "GetGamingLEDColor" => (true, 1UL | (0UL << 8) | (0UL << 16) | (255UL << 24) | (50UL << 32)), // wrong color/brightness
                _ => (false, 0UL)
            }
        })
        using (var ctrl = new WmiController(rgbPhn72, io))
        {
            byte before = ctrl.Brightness;
            ctrl.SetStaticColor(255, 0, 0, 150);
            check(ctrl.Brightness == before, "SetStaticColor rejects brightness > 100 without corrupting _brightness");

            var logoRes = ctrl.SetChassisLogo(true, ChassisLogoMode.Static, Color.Red, 100, 1);
            check(!logoRes.Accepted && logoRes.Status == "failed" && logoRes.Code == "readback-mismatch",
                "SetChassisLogo fails on color/brightness readback mismatch even when mode matches");
        }

        // 9. DynamicDeviceProfileCatalog.GetSafeGpuOffsets unmatched PCI ID & no stray underscores (#159 item 18)
        var unmatchedOffsets = DynamicDeviceProfileCatalog.GetSafeGpuOffsets("PH16-72", "PCI\\VEN_10DE&DEV_9999&SUBSYS_00000000", 5);
        check(unmatchedOffsets == (0, 0), "GetSafeGpuOffsets returns (0, 0) on unmatched PCI ID");
        bool noStrayUnderscores = DynamicDeviceProfileCatalog.Entries["AN515-58"].GpuProfiles.All(g => !g.PciSubsystemId.Contains("_&")) &&
                                  DynamicDeviceProfileCatalog.Entries["AN517-55"].GpuProfiles.All(g => !g.PciSubsystemId.Contains("_&"));
        check(noStrayUnderscores, "AN515-58 and AN517-55 GPU profiles contain no stray DEV_*_ underscores");

        // 10. RGB downgrade reconciles KeyboardPower/KeyboardTimeout (#159 item 19) & AcerFeature.AuxFan (#159 item 20)
        var brokenRgb = phn72 with
        {
            Methods = phn72.Methods.Where(m => m != "SetGamingRgbKb").ToHashSet(),
            KeyboardConfigurationReadable = true
        };
        var brokenRgbCaps = DeviceProfileResolver.Resolve(brokenRgb);
        check(brokenRgbCaps.Keyboard.Kind == KeyboardKind.Unknown &&
              !brokenRgbCaps.CanWrite(HardwareFeature.KeyboardPower) &&
              !brokenRgbCaps.CanWrite(HardwareFeature.KeyboardTimeout),
            "RGB downgrade to Unknown reconciles KeyboardPower and KeyboardTimeout to non-writable");

        var auxFanDiscovery = phn72 with
        {
            Services = new Dictionary<string, ServiceEvidence>
            {
                ["AASSvc"] = new("AASSvc", true, true, true, true, "1.2.2108.0", VerifiedAcerProtocol.CentralSha256_2108, 1234, VerifiedAcerProtocol.AgentSha256_2108)
            },
            Protocols = [new(VerifiedAcerProtocol.Family, "AASSvc", VerifiedAcerProtocol.AgentSha256_2108,
                DynamicDeviceProfileCatalog.PredatorStandardModes, 1,
                [new(0, "CPU", 10, 100), new(1, "GPU", 10, 100), new(2, "GPU2", 10, 100)], true, true)]
        };
        var auxFanCaps = DeviceProfileResolver.Resolve(auxFanDiscovery);
        check((auxFanCaps.Features & AcerFeature.AuxFan) == AcerFeature.AuxFan,
            "HardwareCapabilities.Features includes AcerFeature.AuxFan when AuxFan is writable");

        using (var io = new Wave5TestIo())
        using (var ctrl = new WmiController(auxFanDiscovery, io))
        {
            ctrl.ObserveTelemetry(new TelemetrySnapshot(55, 55, 2200, 2200, PowerLineStatus.Online));
            bool auxOk = ctrl.SetAuxFanSpeed(60);
            check(auxOk && io.AgentFanWrites == 1 && io.Writes.Count == 0,
                "SetAuxFanSpeed dispatches via acer-agent-fans instead of rejected WMI SetGamingFanSpeed");
        }
    }
}
