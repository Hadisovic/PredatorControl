using System.Drawing;
using PredatorControlApp;

internal static class Wave6GameSyncTests
{
    internal static void Run(Action<bool, string> check)
    {
        // 1. GameProfile backward-compatible defaults & new fields
        var def = new GameProfile();
        check(def.PowerMode == 0x01 && def.FanMode == 0x01 && def.RgbProfileName == "" && GameProfile.DontChangeMode == 255,
            "Wave6: GameProfile keeps backward-compatible defaults and defines DontChangeMode=255");

        var manualSnap = new DashboardSnapshot();
        check(manualSnap.TouchPower && manualSnap.TouchFan && manualSnap.TouchBatteryLimit && manualSnap.TouchRgb,
            "Wave6: DashboardSnapshot Touch* flags default to true for backward compatibility");

        // 2. Zero-polling when idle + ProfilesChanged event + Dispose safety
        string tempDir = Path.Combine(Path.GetTempPath(), "PredatorControl-wave6-gs-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        string savePath = Path.Combine(tempDir, "game_sync.json");
        try
        {
            using (var gs = new GameSyncController(savePath))
            {
                int changedCount = 0;
                gs.ProfilesChanged += () => changedCount++;

                gs.IsEnabled = true;
                check(!gs.IsPollingActive,
                    "Wave6: GameSyncController stays idle (zero-polling) when IsEnabled=true but Profiles.Count==0");

                gs.AddProfile(new GameProfile { ExecutableName = "gameA.exe", DisplayName = "Game A", PowerMode = 0x04 });
                check(gs.IsPollingActive && changedCount == 1,
                    "Wave6: AddProfile arms polling when IsEnabled=true and fires ProfilesChanged");

                gs.RemoveProfile("nonexistent.exe");
                check(changedCount == 1,
                    "Wave6: RemoveProfile for unknown exe does not fire ProfilesChanged");

                gs.RemoveProfile("gameA.exe");
                check(!gs.IsPollingActive && changedCount == 2,
                    "Wave6: RemoveProfile disarms polling when Profiles becomes empty and fires ProfilesChanged");

                gs.UpdateProfile(new GameProfile { ExecutableName = "gameB.exe", DisplayName = "Game B", PowerMode = 255, FanMode = 255, RgbMode = 0, RgbProfileName = "Cyberpunk" });
                check(gs.IsPollingActive && changedCount == 3,
                    "Wave6: UpdateProfile transitions Profiles.Count>0 and re-arms polling");
            }

            // 3. Persistence & Load() normalization (validates IsValidProfile, defaults invalid PowerMode/FanMode, preserves 255 & RgbProfileName)
            File.WriteAllText(savePath, """
            {
              "Enabled": true,
              "Profiles": [
                null,
                { "ExecutableName": "../bad.exe" },
                { "ExecutableName": "valid1.exe", "DisplayName": null, "PowerMode": 255, "FanMode": 255, "RgbMode": 0, "RgbProfileName": "Cyberpunk" },
                { "ExecutableName": "valid1.exe", "DisplayName": "Duplicate" },
                { "ExecutableName": "valid2.exe", "PowerMode": 99, "FanMode": 0 }
              ]
            }
            """);
            using (var gsLoaded = new GameSyncController(savePath))
            {
                check(gsLoaded.IsEnabled && gsLoaded.Profiles.Count == 2 && gsLoaded.IsPollingActive,
                    "Wave6: Load() filters invalid/duplicate profiles and arms polling when Enabled && Count>0");
                var p1 = gsLoaded.Profiles[0];
                var p2 = gsLoaded.Profiles[1];
                check(p1.PowerMode == 255 && p1.FanMode == 255 && p1.RgbProfileName == "Cyberpunk" && p1.DisplayName == "",
                    "Wave6: Load() preserves DontChangeMode=255 and RgbProfileName");
                check(p2.PowerMode == 0x01 && p2.FanMode == 0x01,
                    "Wave6: Load() defaults invalid PowerMode and FanMode to 0x01");
            }

            // 4. Multi-game switching without prematurely restoring desktop snapshot
            var prevCtx = SynchronizationContext.Current;
            SynchronizationContext.SetSynchronizationContext(null);
            try
            {
                using var gsMulti = new GameSyncController(savePath);
                gsMulti.IsEnabled = true;
                gsMulti.RemoveProfile("valid1.exe");
                gsMulti.RemoveProfile("valid2.exe");
                gsMulti.AddProfile(new GameProfile { ExecutableName = "alpha.exe", DisplayName = "Alpha", PowerMode = 0x04 });
                gsMulti.AddProfile(new GameProfile { ExecutableName = "beta.exe", DisplayName = "Beta", PowerMode = 0x05 });

                var detected = new List<string>();
                var exited = new List<DashboardSnapshot>();
                gsMulti.GameDetected += p => detected.Add(p.ExecutableName);
                gsMulti.GameExited += s => exited.Add(s);

                var desktopSnap = new DashboardSnapshot { PowerMode = 0x01, FanMode = 0x01, TouchPower = true };
                gsMulti.PollProcessesCore(_ => new HashSet<string>(["alpha", "beta"], StringComparer.OrdinalIgnoreCase));
                gsMulti.SetPreGameSnapshot(desktopSnap);
                check(gsMulti.ActiveGameExe == "alpha.exe" && detected.SequenceEqual(["alpha.exe"]) && exited.Count == 0,
                    "Wave6: Multi-game first poll detects alpha.exe");

                // Alpha exits while Beta is still running -> switch to beta.exe, do NOT fire GameExited
                gsMulti.PollProcessesCore(_ => new HashSet<string>(["beta"], StringComparer.OrdinalIgnoreCase));
                check(gsMulti.ActiveGameExe == "beta.exe" && detected.SequenceEqual(["alpha.exe", "beta.exe"]) && exited.Count == 0 && ReferenceEquals(gsMulti.PreGameSnapshot, desktopSnap),
                    "Wave6: Multi-game switches active profile to beta.exe without restoring desktop snapshot mid-game");

                // Beta exits -> no configured games left -> fire GameExited with original desktopSnap
                gsMulti.PollProcessesCore(_ => new HashSet<string>(StringComparer.OrdinalIgnoreCase));
                check(gsMulti.ActiveGameExe == null && exited.Count == 1 && ReferenceEquals(exited[0], desktopSnap),
                    "Wave6: Multi-game restores original desktop snapshot once last configured game exits");

                // Disposed controller must skip polling
                gsMulti.Dispose();
                gsMulti.PollProcessesCore(_ => new HashSet<string>(["alpha"], StringComparer.OrdinalIgnoreCase));
                check(gsMulti.ActiveGameExe == null && !gsMulti.IsPollingActive,
                    "Wave6: Disposed GameSyncController skips polling");
            }
            finally
            {
                SynchronizationContext.SetSynchronizationContext(prevCtx);
            }
        }
        finally
        {
            try { Directory.Delete(tempDir, true); } catch { }
        }

        // 5. Toolhelp32 SnapshotActiveProcessNames & ListRunningApps
        var activeProcs = GameSyncController.SnapshotActiveProcessNames();
        string currentProc = Path.GetFileNameWithoutExtension(Environment.ProcessPath ?? "") ?? "";
        check(activeProcs.Count > 0 && (string.IsNullOrEmpty(currentProc) || activeProcs.Contains(currentProc)),
            "Wave6: Toolhelp32 SnapshotActiveProcessNames enumerates live processes without opening process handles");

        var runningApps = GameSyncController.ListRunningApps();
        check(runningApps.Count > 0 &&
              runningApps.All(a => a.ExeName.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) && a.Title != null) &&
              runningApps.Select(a => a.ExeName).Distinct(StringComparer.OrdinalIgnoreCase).Count() == runningApps.Count &&
              !runningApps.Any(a => a.ExeName.Equals("svchost.exe", StringComparison.OrdinalIgnoreCase) ||
                                    a.ExeName.Equals("csrss.exe", StringComparison.OrdinalIgnoreCase) ||
                                    a.ExeName.Equals("PredatorControlApp.exe", StringComparison.OrdinalIgnoreCase)),
            "Wave6: ListRunningApps returns deduplicated .exe entries excluding system/app processes");

        bool orderValid = true;
        bool seenUntitled = false;
        string prevExeInBucket = "";
        foreach (var app in runningApps)
        {
            bool untitled = string.IsNullOrEmpty(app.Title);
            if (!untitled && seenUntitled) { orderValid = false; break; }
            if (untitled && !seenUntitled) { seenUntitled = true; prevExeInBucket = ""; }
            if (string.Compare(prevExeInBucket, app.ExeName, StringComparison.OrdinalIgnoreCase) > 0) { orderValid = false; break; }
            prevExeInBucket = app.ExeName;
        }
        check(orderValid,
            "Wave6: ListRunningApps orders titled apps first then alphabetically by ExeName");

        // 6. Form1 ApplyGameProfile decision helpers (255 Don't Change, AllowsPower AC/DC, BatteryLimit no-op, 4-zone RgbProfileName)
        var powerCaps = new HardwareCapabilities
        {
            PowerModes = [new(0, "Quiet"), new(1, "Balanced"), new(4, "Performance", OnBattery: false), new(5, "Turbo", OnBattery: false)],
            Results = new Dictionary<HardwareFeature, CapabilityEvidence>
            {
                [HardwareFeature.Power] = new(CapabilityStatus.Supported, "synthetic", "Test", Writable: true)
            }
        };
        check(!Form1.ShouldApplyGamePowerMode(powerCaps, GameProfile.DontChangeMode, true) &&
              !Form1.ShouldApplyGamePowerMode(powerCaps, 5, false) &&
              Form1.ShouldApplyGamePowerMode(powerCaps, 5, true),
            "Wave6: ShouldApplyGamePowerMode skips 255 and blocks AC-only Turbo on battery");

        check(!Form1.ShouldApplyGameBatteryLimit(-1, false) &&
              !Form1.ShouldApplyGameBatteryLimit(1, true) &&
              !Form1.ShouldApplyGameBatteryLimit(0, false) &&
              Form1.ShouldApplyGameBatteryLimit(1, false) &&
              Form1.ShouldApplyGameBatteryLimit(0, true),
            "Wave6: ShouldApplyGameBatteryLimit skips -1 and avoids redundant WMI/EC calls when state already matches");

        var rgbProfiles = new List<RgbProfile>
        {
            new() { Name = "Cyberpunk", Zones = ["#00E5FF", "#D500F9", "#FF1744", "#FFEA00"], Brightness = 100 }
        };
        var matchingProfile = new GameProfile { RgbMode = 0, RgbProfileName = "cyberpunk" };
        var parsed = Form1.ResolveGameRgbProfileColors(matchingProfile, rgbProfiles);
        check(parsed != null && parsed.Length == 4 &&
              parsed[0] == Color.FromArgb(0x00, 0xE5, 0xFF) &&
              parsed[3] == Color.FromArgb(0xFF, 0xEA, 0x00) &&
              Form1.ResolveGameRgbProfileColors(new GameProfile { RgbMode = 1, RgbProfileName = "Cyberpunk" }, rgbProfiles) == null &&
              Form1.ResolveGameRgbProfileColors(new GameProfile { RgbMode = 0, RgbProfileName = "" }, rgbProfiles) == null,
            "Wave6: ResolveGameRgbProfileColors resolves 4-zone RGB profile colors for mode 0 and falls back otherwise");
    }
}
