using System.Collections.ObjectModel;

namespace PredatorControlApp;

public enum FeatureCategory
{
    Power,
    Cooling,
    Lighting,
    Display,
    Battery,
    System,
    Diagnostics
}

public enum FeatureControlKind
{
    ModeSelector,
    Toggle,
    Slider,
    ColorPicker,
    Action,
    ReadOnlyTelemetry
}

public sealed record FeatureDescriptor(
    string Id,
    HardwareFeature? Feature,
    string Label,
    FeatureCategory Category,
    FeatureControlKind ControlKind,
    CapabilityStatus Status,
    ConfidenceLevel Confidence,
    string Backend,
    bool Writable,
    bool CanVerify,
    string? RestrictionCode,
    string Explanation);

public static class FeatureRegistry
{
    private sealed record FeatureSpec(
        string Id,
        HardwareFeature Feature,
        string Label,
        FeatureCategory Category,
        FeatureControlKind ControlKind);

    private static readonly FeatureSpec[] Specs =
    [
        new("power.mode", HardwareFeature.Power, "Operating Mode", FeatureCategory.Power, FeatureControlKind.ModeSelector),
        new("fans.auto", HardwareFeature.FanAuto, "Fan Auto", FeatureCategory.Cooling, FeatureControlKind.Action),
        new("fans.max", HardwareFeature.FanMax, "Fan Max", FeatureCategory.Cooling, FeatureControlKind.Action),
        new("fans.manual", HardwareFeature.FanManual, "Custom Fan Speed", FeatureCategory.Cooling, FeatureControlKind.Slider),
        new("fans.curve", HardwareFeature.FanCurve, "Fan Curve", FeatureCategory.Cooling, FeatureControlKind.Action),
        new("fans.aux", HardwareFeature.AuxFan, "Auxiliary / GPU2 Fan", FeatureCategory.Cooling, FeatureControlKind.Slider),
        new("fans.coolboost", HardwareFeature.CoolBoost, "CoolBoost", FeatureCategory.Cooling, FeatureControlKind.Toggle),
        new("keyboard.power", HardwareFeature.KeyboardPower, "Keyboard Backlight Power", FeatureCategory.Lighting, FeatureControlKind.Toggle),
        new("keyboard.timeout", HardwareFeature.KeyboardTimeout, "Keyboard 30s Idle Timeout", FeatureCategory.Lighting, FeatureControlKind.Toggle),
        new("keyboard.rgb", HardwareFeature.Rgb, "Keyboard RGB Lighting", FeatureCategory.Lighting, FeatureControlKind.ColorPicker),
        new("chassis.logo", HardwareFeature.ChassisLogo, "Rear / Cover Logo Lighting", FeatureCategory.Lighting, FeatureControlKind.ColorPicker),
        new("chassis.lightbar", HardwareFeature.Lightbar, "Chassis Lightbar", FeatureCategory.Lighting, FeatureControlKind.ColorPicker),
        new("display.gpumux", HardwareFeature.GpuMux, "GPU Working Mode (MUX)", FeatureCategory.Display, FeatureControlKind.ModeSelector),
        new("display.overdrive", HardwareFeature.LcdOverdrive, "LCD Overdrive", FeatureCategory.Display, FeatureControlKind.Toggle),
        new("display.autorefresh", HardwareFeature.AutoRefreshRate, "Auto Refresh Rate", FeatureCategory.Display, FeatureControlKind.Toggle),
        new("display.paneldfr", HardwareFeature.PanelDfrMode, "Dual-Rate Panel Mode (DFR)", FeatureCategory.Display, FeatureControlKind.ModeSelector),
        new("battery.limit", HardwareFeature.BatteryLimit, "80% Charge Limit", FeatureCategory.Battery, FeatureControlKind.Toggle),
        new("hardware.bootsound", HardwareFeature.BootSound, "Startup Sound", FeatureCategory.System, FeatureControlKind.Toggle),
        new("hardware.usbcharging", HardwareFeature.UsbCharging, "Power-Off USB Charging", FeatureCategory.System, FeatureControlKind.Toggle),
        new("hardware.winkey", HardwareFeature.WinKey, "Windows & Menu Key Lock", FeatureCategory.System, FeatureControlKind.Toggle),
        new("hardware.stickykey", HardwareFeature.StickyKey, "Sticky Key", FeatureCategory.System, FeatureControlKind.Toggle)
    ];

    public static IReadOnlyList<FeatureDescriptor> Project(HardwareCapabilities capabilities)
    {
        var list = new List<FeatureDescriptor>(Specs.Length);
        foreach (var spec in Specs)
        {
            capabilities.Results.TryGetValue(spec.Feature, out var ev);
            capabilities.Resolutions.TryGetValue(spec.Feature, out var res);

            var status = res?.Status ?? ev?.Status ?? CapabilityStatus.Unknown;
            var confidence = res?.Confidence ?? ev?.Confidence ?? ConfidenceLevel.None;
            string backend = res?.Backend ?? ev?.Backend ?? "none";
            bool writable = capabilities.CanWrite(spec.Feature);
            bool canVerify = res?.CanVerify ?? ev?.CanVerify ?? false;
            string? restriction = res?.RestrictionCode ?? ev?.RestrictionCode;
            string explanation = ev?.Evidence ?? capabilities.Explanation;

            list.Add(new(
                spec.Id,
                spec.Feature,
                spec.Label,
                spec.Category,
                spec.ControlKind,
                status,
                confidence,
                backend,
                writable,
                canVerify,
                restriction,
                explanation));
        }
        return new ReadOnlyCollection<FeatureDescriptor>(list);
    }
}
