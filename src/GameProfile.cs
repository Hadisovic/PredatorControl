namespace PredatorControlApp
{
    public sealed record RunningAppInfo(string ExeName, string Title);

    public class GameProfile
    {
        public const byte DontChangeMode = 255; // 0xFF = "Don't Change" for PowerMode and FanMode

        public string ExecutableName { get; set; } = "";
        public string DisplayName { get; set; } = "";

        /// <summary>0x00 Quiet, 0x01 Balanced, 0x04 Performance, 0x05 Turbo, 0x06/0x02 Eco, or 255 (0xFF) = Don't Change.</summary>
        public byte PowerMode { get; set; } = 0x01;
        /// <summary>0x01 Auto, 0x02 Max, 0x03 Custom, or 255 (0xFF) = Don't Change.</summary>
        public byte FanMode { get; set; } = 0x01;
        public int CpuFanSpeed { get; set; } = -1;
        public int GpuFanSpeed { get; set; } = -1;

        public int RefreshRate { get; set; } = -1;

        public int BatteryLimit { get; set; } = -1;

        public int RgbMode { get; set; } = -1;
        /// <summary>Saved 4-zone profile name from RgbProfileManager used when RgbMode == 0; empty falls back to RgbR/G/B.</summary>
        public string RgbProfileName { get; set; } = "";
        public int RgbBrightness { get; set; } = -1;
        public int RgbSpeed { get; set; } = -1;
        public int RgbR { get; set; } = -1;
        public int RgbG { get; set; } = -1;
        public int RgbB { get; set; } = -1;

        public int LockWinKey { get; set; } = -1;         // -1: inherit, 0: unlock, 1: lock
        public int LcdOverdrive { get; set; } = -1;       // -1: inherit, 0: off, 1: on
    }

    public class DashboardSnapshot
    {
        public byte PowerMode { get; set; }
        public byte FanMode { get; set; }
        public int CpuFanSpeed { get; set; }
        public int GpuFanSpeed { get; set; }
        public bool FanCurveWasEnabled { get; set; }
        public int RefreshRate { get; set; }
        public int BatteryLimit { get; set; }
        public int RgbMode { get; set; }
        public int RgbBrightness { get; set; }
        public int RgbSpeed { get; set; }
        public int RgbR { get; set; }
        public int RgbG { get; set; }
        public int RgbB { get; set; }
        public Color[]? ZoneColors { get; set; }
        public bool WasWinKeyLocked { get; set; }
        public bool WasLcdOverdriveEnabled { get; set; }

        // Tracks which fields were actually modified during the Game Sync session.
        // Defaults to true so manually constructed snapshots preserve legacy restore behavior.
        public bool TouchPower { get; set; } = true;
        public bool TouchFan { get; set; } = true;
        public bool TouchRefreshRate { get; set; } = true;
        public bool TouchBatteryLimit { get; set; } = true;
        public bool TouchRgb { get; set; } = true;
        public bool TouchWinKey { get; set; } = true;
        public bool TouchLcdOverdrive { get; set; } = true;
    }
}
