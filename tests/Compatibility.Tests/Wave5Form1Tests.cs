using System.Windows.Forms;
using PredatorControlApp;

internal static class Wave5Form1Tests
{
    internal static void Run(Action<bool, string> check)
    {
        // 1. DebouncePowerLine ignores Unknown and requires 2 matching ticks before flipping
        bool? pending = null;
        int ticks = 0;
        bool? current = null;
        current = Form1.DebouncePowerLine(PowerLineStatus.Unknown, current, ref pending, ref ticks);
        check(current == null && pending == null && ticks == 0,
            "Wave5: DebouncePowerLine ignores Unknown status without resetting current");

        current = Form1.DebouncePowerLine(PowerLineStatus.Online, current, ref pending, ref ticks);
        check(current == null && pending == true && ticks == 1,
            "Wave5: DebouncePowerLine holds current state on first Online tick");

        current = Form1.DebouncePowerLine(PowerLineStatus.Online, current, ref pending, ref ticks);
        check(current == true && ticks == 2,
            "Wave5: DebouncePowerLine confirms Online on second consecutive tick");

        // 2. AllowsPower blocks AC-only Turbo on battery or restricted power
        var caps = new HardwareCapabilities
        {
            PowerModes =
            [
                new(0, "Quiet"),
                new(1, "Balanced"),
                new(4, "Performance", OnBattery: false),
                new(5, "Turbo", OnBattery: false),
            ],
            Results = new Dictionary<HardwareFeature, CapabilityEvidence>
            {
                [HardwareFeature.Power] = new(CapabilityStatus.Supported, "synthetic", "Test", Writable: true)
            }
        };
        check(caps.AllowsPower(5, ac: true) && !caps.AllowsPower(5, ac: false),
            "Wave5: AllowsPower permits AC-only Turbo on AC and blocks it on battery");

        var restrictedCaps = caps with
        {
            Results = new Dictionary<HardwareFeature, CapabilityEvidence>
            {
                [HardwareFeature.Power] = new(CapabilityStatus.RestrictedByPowerState, "synthetic", "Low battery", Writable: true, RestrictionCode: "battery-below-40")
            }
        };
        var fastestOnBattery = restrictedCaps.PowerModes.LastOrDefault(m => restrictedCaps.AllowsPower(m.Value, false));
        check(fastestOnBattery == null || fastestOnBattery.Value != 5,
            "Wave5: Instant Turbo selection via AllowsPower never picks AC-only Turbo on battery");

        // 3. Transient !caps.IsCurrent keeps keyboard projection non-writable
        var rgbCaps = new HardwareCapabilities
        {
            IsCurrent = false,
            Keyboard = new(KeyboardKind.Rgb, "Synthetic RGB", ZoneCount: 4, Effects: [0, 1, 8]),
            Results = new Dictionary<HardwareFeature, CapabilityEvidence>
            {
                [HardwareFeature.Rgb] = new(CapabilityStatus.Supported, "synthetic", "Test", Writable: true)
            }
        };
        var proj = KeyboardControlProjection.From(rgbCaps);
        check(!proj.Rgb && !proj.Power,
            "Wave5: Stale capability snapshot (!IsCurrent) disables RGB and Power keyboard projections");
    }
}
