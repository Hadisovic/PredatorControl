using System.Drawing;
using PredatorControlApp;

internal static class Phn18LightingAndCapabilityChecks
{
    internal static void Run(Action<bool, string> check)
    {
        var phn18Discovery = new HardwareDiscovery
        {
            Identity = new() { Manufacturer = "Acer", Model = "Predator PHN18-71", ProductName = "Predator PHN18-71", BiosVersion = "V1.02", BoardProduct = "TEST-BOARD" },
            KeyboardConfigurationReadable = true,
            SmbiosType172Version = ((byte)2, (byte)91),
            Methods = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            {
                "SetGamingProfile", "SetGamingLED", "SetGamingKBBacklight", "GetGamingKBBacklight",
                "SetGamingRgbKb", "SetGamingLEDColor", "SetGamingLEDBehavior",
                "GetGamingLEDColor", "GetGamingLEDBehavior", "SetGamingFanBehavior", "SetGamingFanSpeed",
                "SetGamingMiscSetting", "GetGamingSysInfo"
            }
        };

        // 1. Catalog + PHN18-71 / 2024-2025 model resolution
        foreach (string model in new[] { "PHN18-71", "PHN16S-71", "PH18-73", "PT14-52T", "PH18-72" })
            check(DynamicDeviceProfileCatalog.TryGetModel(model) != null, $"OEM catalog includes {model}");

        check(DynamicDeviceProfileCatalog.TryGetModel("PHN18-71")?.SupportsEcLogo == true, "PHN18-71 catalog entry enables SupportsEcLogo");
        check(DynamicDeviceProfileCatalog.TryGetModel("PHN16-71")?.SupportsEcLogo != true, "PHN16-71 catalog entry does not enable SupportsEcLogo");

        // 2. PHN18-71 Static 4-Zone RGB 3-step EC sequence
        using (var io = new FakeIo())
        using (var controller = new WmiController(phn18Discovery, io))
        {
            controller.ApplyLightingSynchronous([Color.FromArgb(255, 10, 20), Color.FromArgb(255, 10, 20), Color.FromArgb(255, 10, 20), Color.FromArgb(255, 10, 20)], mode: 0);
            check(io.GamingLedPayloads.Count == 1 && io.GamingLedPayloads[0].Length == 16,
                "PHN18-71 static RGB sends 16-byte SetGamingLED payload for SMBIOS 2.91");
            check(io.GamingLedPayloads[0][0] == 0x08 && io.GamingLedPayloads[0][5] == 0x0F,
                "SetGamingLED sets group 0x08 and 4-bit zone mask 0x0F");
            check(io.LightingPayloads.Count == 1 && io.LightingPayloads[0][0] == 0x00 && io.LightingPayloads[0][1] == 0x00 && io.LightingPayloads[0][9] == 0x01,
                "SetGamingKBBacklight sets static mode=0, speed=0, target=1");
            check(io.Writes.Count == 4 && io.Writes.All(w => w.Item1 == "SetGamingRgbKb"),
                "SetGamingRgbKb programs all 4 zones after SetGamingKBBacklight");

            // Dynamic -> Static & Static -> Dynamic transitions
            io.GamingLedPayloads.Clear();
            io.LightingPayloads.Clear();
            io.Writes.Clear();
            controller.SetRgbMode(2, 255, 0, 0, 100, 5, 1); // Neon
            SpinWait.SpinUntil(() => io.LightingPayloads.Count >= 1, 2000);
            check(io.LightingPayloads.Count == 1 && io.LightingPayloads[0][0] == 0x02 && io.GamingLedPayloads.Count == 0,
                "Dynamic mode (Neon) invokes SetGamingKBBacklight without SetGamingLED");

            io.GamingLedPayloads.Clear();
            io.LightingPayloads.Clear();
            io.Writes.Clear();
            controller.SetRgbMode(0, 255, 0, 0, 100, 5, 1); // Back to Static
            SpinWait.SpinUntil(() => io.Writes.Count >= 4, 2000);
            check(io.GamingLedPayloads.Count == 1 && io.LightingPayloads.Count == 1 && io.Writes.Count == 4,
                "Dynamic->Static transition executes full 3-step EC sequence");

            // Direction in static mode should not emit SetGamingKBBacklight
            int beforeDir = io.LightingPayloads.Count;
            controller.SetDirection(1);
            Thread.Sleep(30);
            check(io.LightingPayloads.Count == beforeDir, "SetDirection in static mode does not resend SetGamingKBBacklight");

            // Wave mode (3) direction wire bytes: 0 -> 1 (Left-to-Right), 1 -> 2 (Right-to-Left)
            io.LightingPayloads.Clear();
            controller.SetRgbMode(3, 0, 230, 180, 100, 5, 0);
            SpinWait.SpinUntil(() => io.LightingPayloads.Count >= 1, 2000);
            check(io.LightingPayloads.Count == 1 && io.LightingPayloads[0][4] == 1, "Wave Left-to-Right direction=0 sends wire byte 1");
            controller.SetDirection(1);
            SpinWait.SpinUntil(() => io.LightingPayloads.Count >= 2, 2000);
            check(io.LightingPayloads.Count == 2 && io.LightingPayloads[1][4] == 2, "Wave Right-to-Left direction=1 sends wire byte 2");

            // Single-zone update executes full 3-step sequence
            io.GamingLedPayloads.Clear();
            io.LightingPayloads.Clear();
            io.Writes.Clear();
            controller.SetSingleZoneColor(1, Color.FromArgb(0, 255, 0), mode: 0);
            SpinWait.SpinUntil(() => io.Writes.Count >= 4, 2000);
            check(io.GamingLedPayloads.Count == 1 && io.LightingPayloads.Count == 1 && io.Writes.Count == 4,
                "SetSingleZoneColor in static mode executes full 3-step EC sequence");
        }

        // 3. SMBIOS Type-172 payload sizing (8 / 12 / 16 bytes)
        foreach (var (ver, expectedLen) in new[] { (((byte)1, (byte)5), 8), (((byte)2, (byte)86), 12), (((byte)2, (byte)90), 12), (((byte)2, (byte)91), 16) })
        {
            using var io = new FakeIo();
            using var c = new WmiController(phn18Discovery with { SmbiosType172Version = ver }, io);
            c.ApplyLightingSynchronous([Color.Blue, Color.Blue, Color.Blue, Color.Blue], mode: 0);
            check(io.GamingLedPayloads.Count == 1 && io.GamingLedPayloads[0].Length == expectedLen,
                $"SMBIOS Type-172 v{ver.Item1}.{ver.Item2} produces {expectedLen}-byte SetGamingLED payload");
        }

        // 4. PHN18-71 Rear / Chassis Logo (SetGamingLEDColor + SetGamingLEDBehavior + readback)
        using (var io = new FakeIo())
        {
            ulong storedColor = 0;
            ulong storedBehavior = 0;
            io.ReadWmiHandler = (method, _) => method switch
            {
                "GetGamingLEDColor" => (true, io.Writes.Any(w => w.Item1 == "SetGamingLEDColor") ? io.Writes.Last(w => w.Item1 == "SetGamingLEDColor").Item2 : storedColor),
                "GetGamingLEDBehavior" => (true, io.Writes.Any(w => w.Item1 == "SetGamingLEDBehavior") ? io.Writes.Last(w => w.Item1 == "SetGamingLEDBehavior").Item2 : storedBehavior),
                _ => (false, 0UL)
            };

            using var controller = new WmiController(phn18Discovery, io);
            check(controller.Capabilities.SupportsChassisLogo && controller.Capabilities.CanWrite(HardwareFeature.ChassisLogo),
                "PHN18-71 resolves ChassisLogo to Supported");

            var staticRes = controller.SetChassisLogo(true, ChassisLogoMode.Static, Color.FromArgb(200, 50, 25), 80, 1);
            storedColor = io.Writes.First(w => w.Item1 == "SetGamingLEDColor").Item2;
            storedBehavior = io.Writes.First(w => w.Item1 == "SetGamingLEDBehavior").Item2;
            check(staticRes.Accepted && io.Writes.Count == 2 &&
                  io.Writes[0].Item1 == "SetGamingLEDColor" && io.Writes[1].Item1 == "SetGamingLEDBehavior" &&
                  io.Writes[1].Item2 == ((1UL << 16) | 1UL),
                "SetChassisLogo(Static) sends SetGamingLEDColor then SetGamingLEDBehavior(code=1)");

            var readback = controller.GetChassisLogoState();
            check(readback != null && readback.Enabled && readback.Mode == ChassisLogoMode.Static &&
                  readback.Red == 200 && readback.Green == 50 && readback.Blue == 25 && readback.Brightness == 80,
                "GetChassisLogoState reads back color, mode, and brightness");

            io.Writes.Clear();
            check(controller.SetChassisLogoMode(ChassisLogoMode.Breathing, Color.Cyan, 60, 5) &&
                  io.Writes.Last().Item2 == ((3UL << 16) | 1UL),
                "ChassisLogo Breathing maps to behavior code 3");

            io.Writes.Clear();
            check(controller.SetChassisLogoOff() && io.Writes.Last().Item2 == 1UL,
                "ChassisLogo Off maps to behavior code 0");

            // Out-of-range rejection
            io.Writes.Clear();
            check(!controller.SetChassisLogo(true, ChassisLogoMode.Static, Color.White, 101, 1).Accepted && io.Writes.Count == 0,
                "ChassisLogo rejects brightness > 100 before any WMI write");

            // Non-interference with keyboard RGB
            io.Writes.Clear();
            controller.ApplyLightingSynchronous([Color.Cyan, Color.Cyan, Color.Cyan, Color.Cyan], mode: 0);
            check(controller.SetChassisLogoOn(Color.Magenta, 100) &&
                  io.Writes.Count(w => w.Item1 == "SetGamingRgbKb") == 4 &&
                  io.Writes.Any(w => w.Item1 == "SetGamingLEDColor") &&
                  io.Writes.Any(w => w.Item1 == "SetGamingLEDBehavior"),
                "Keyboard 4-zone RGB and ChassisLogo operate without interference");

            // Stale-revision / concurrency rejection
            controller.InvalidateCompatibility();
            io.Writes.Clear();
            check(!controller.SetChassisLogoOn(Color.Red, 100) && io.Writes.Count == 0,
                "InvalidateCompatibility blocks ChassisLogo writes");
        }

        // 5. PHN16-71 must not gain ChassisLogo write permission
        using (var io = new FakeIo())
        using (var phn16 = new WmiController(phn18Discovery with { Identity = new() { Manufacturer = "Acer", Model = "Predator PHN16-71", ProductName = "Predator PHN16-71" } }, io))
        {
            check(!phn16.Capabilities.CanWrite(HardwareFeature.ChassisLogo) && !phn16.SetChassisLogoOn(Color.Red, 100) && io.Writes.Count == 0,
                "PHN16-71 rejects ChassisLogo writes with zero WMI calls");
        }

        // 6. 7-state CapabilityStatus coverage
        var stoppedSvc = new ServiceEvidence("AASSvc", false, true, false, false, "1.2.2111.0", VerifiedAcerProtocol.CentralSha256, 0, VerifiedAcerProtocol.AgentSha256);
        var stoppedCaps = DeviceProfileResolver.Resolve(new HardwareDiscovery
        {
            Identity = new() { Manufacturer = "Acer", Model = "Predator PHN18-71" },
            Services = new Dictionary<string, ServiceEvidence> { ["AASSvc"] = stoppedSvc }
        });
        check(stoppedCaps.Resolutions.Values.Any(r => r.Status == CapabilityStatus.TemporarilyUnavailable),
            "Stopped trusted AASSvc resolves affected features to TemporarilyUnavailable");
    }
}
