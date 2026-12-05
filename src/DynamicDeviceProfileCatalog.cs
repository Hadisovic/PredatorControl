using System.Collections.ObjectModel;

namespace PredatorControlApp;

public sealed record OemGpuOverclockOffsets(string PciSubsystemId, int QuietCoreMhz, int DefaultCoreMhz, int ExtremeCoreMhz, int TurboCoreMhz, int QuietRamMhz, int DefaultRamMhz, int ExtremeRamMhz, int TurboRamMhz)
{
    public (int CoreMhz, int RamMhz) GetSafeOffsetsForMode(byte mode) => mode switch
    {
        0 or 6 => (Math.Clamp(QuietCoreMhz, 0, 100), Math.Clamp(QuietRamMhz, 0, 200)),
        1 => (Math.Clamp(DefaultCoreMhz, 0, 100), Math.Clamp(DefaultRamMhz, 0, 200)),
        4 => (Math.Clamp(ExtremeCoreMhz, 0, 100), Math.Clamp(ExtremeRamMhz, 0, 200)),
        5 => (Math.Clamp(TurboCoreMhz, 0, 100), Math.Clamp(TurboRamMhz, 0, 200)),
        _ => (0, 0)
    };
}

public sealed record OemModelCatalogEntry(
    string Model,
    string SourcePackage,
    int MachineType,
    int LightingType,
    bool PerKey,
    int CpuFanCount,
    int GpuFanCount,
    int SystemFanCount,
    IReadOnlyList<OemGpuOverclockOffsets> GpuProfiles,
    bool SupportsEcLogo = false,
    bool Is2024PlusChassis = false,
    bool SupportsLightbar = false,
    bool SupportsMagKey = false,
    bool DynamicLighting = false,
    bool SupportsGpu2Fan = false,
    bool SupportsCoolBoost = false,
    bool SupportsStickyKey = false,
    bool SupportsAutoRefreshRate = false,
    bool SupportsPanelDfrMode = false);

public static class DynamicDeviceProfileCatalog
{
    public const int MaxSafeCoreOffsetMhz = 100;
    public const int MaxSafeMemoryOffsetMhz = 200;

    public static readonly IReadOnlyList<PowerMode> PredatorStandardModes = Array.AsReadOnly(new PowerMode[]
    {
        new(0, "Quiet", OnAc: true, OnBattery: false),
        new(1, "Balanced", OnAc: true, OnBattery: true),
        new(4, "Performance", OnAc: true, OnBattery: false),
        new(5, "Turbo", OnAc: true, OnBattery: false),
        new(6, "Eco", OnAc: false, OnBattery: true)
    });

    public static readonly IReadOnlyDictionary<string, OemModelCatalogEntry> Entries = new ReadOnlyDictionary<string, OemModelCatalogEntry>(new Dictionary<string, OemModelCatalogEntry>(StringComparer.OrdinalIgnoreCase)
    {
        ["AN14-41"] = new("AN14-41", "PredatorSense-5.2.109", 2, 1, false, 1, 1, 0, [new("PCI\\VEN_10DE&DEV_25AC&SUBSYS_17671025", 0, 0, 0, 100, 0, 0, 0, 0), new("PCI\\VEN_10DE&DEV_28E0&SUBSYS_17541025", 0, 0, 0, 100, 0, 0, 0, 0), new("PCI\\VEN_10DE&DEV_28E1&SUBSYS_17541025", 0, 0, 0, 100, 0, 0, 0, 0)]),
        ["AN16-41"] = new("AN16-41", "PredatorSense-5.2.109", 2, 1, false, 1, 1, 0, [new("PCI\\VEN_10DE&DEV_2860&SUBSYS_16791025", 0, 0, 50, 100, 0, 0, 0, 0), new("PCI\\VEN_10DE&DEV_28A1&SUBSYS_168B1025", 0, 0, 50, 100, 0, 0, 0, 0), new("PCI\\VEN_10DE&DEV_28E0&SUBSYS_16791025", 0, 0, 50, 100, 0, 0, 0, 0), new("PCI\\VEN_10DE&DEV_28E1&SUBSYS_16791025", 0, 0, 50, 100, 0, 0, 0, 0)]),
        ["AN16-42"] = new("AN16-42", "PredatorSense-5.2.109", 2, 1, false, 1, 1, 0, [new("PCI\\VEN_10DE&DEV_25AC&SUBSYS_17471025", 0, 0, 50, 100, 0, 0, 0, 0), new("PCI\\VEN_10DE&DEV_2860&SUBSYS_17321025", 0, 0, 50, 100, 0, 0, 0, 0), new("PCI\\VEN_10DE&DEV_28E0&SUBSYS_17321025", 0, 0, 50, 100, 0, 0, 0, 0), new("PCI\\VEN_10DE&DEV_28E1&SUBSYS_17321025", 0, 0, 50, 100, 0, 0, 0, 0)]),
        ["AN16-43"] = new("AN16-43", "PredatorSense-5.2.109", 2, 1, false, 1, 1, 0, [new("PCI\\VEN_10DE&DEV_25AC&SUBSYS_176E1025", 0, 0, 50, 100, 0, 0, 0, 0), new("PCI\\VEN_10DE&DEV_28E0&SUBSYS_176D1025", 0, 0, 50, 100, 0, 0, 0, 0), new("PCI\\VEN_10DE&DEV_28E1&SUBSYS_176D1025", 0, 0, 50, 100, 0, 0, 0, 0)]),
        ["AN16-51"] = new("AN16-51", "PredatorSense-5.2.109", 2, 1, false, 1, 1, 0, [new("PCI\\VEN_10DE&DEV_25AC&SUBSYS_168A1025", 0, 0, 0, 100, 0, 0, 0, 200), new("PCI\\VEN_10DE&DEV_28A1&SUBSYS_168A1025", 0, 0, 0, 100, 0, 0, 0, 200), new("PCI\\VEN_10DE&DEV_28E0&SUBSYS_16781025", 0, 0, 0, 100, 0, 0, 0, 200), new("PCI\\VEN_10DE&DEV_28E1&SUBSYS_16781025", 0, 0, 0, 100, 0, 0, 0, 200)]),
        ["AN16-71"] = new("AN16-71", "PredatorSense-5.2.109", 2, 1, false, 1, 1, 0, [new("PCI\\VEN_10DE&DEV_25AC&SUBSYS_16861025", 0, 0, 0, 100, 0, 0, 0, 200), new("PCI\\VEN_10DE&DEV_28A1&SUBSYS_16861025", 0, 0, 0, 100, 0, 0, 0, 200), new("PCI\\VEN_10DE&DEV_28E0&SUBSYS_16741025", 0, 0, 0, 100, 0, 0, 0, 200)]),
        ["AN16-72"] = new("AN16-72", "PredatorSense-5.2.109", 2, 1, false, 1, 1, 0, [new("PCI\\VEN_10DE&DEV_25AC&SUBSYS_17461025", 0, 0, 0, 100, 0, 0, 0, 200), new("PCI\\VEN_10DE&DEV_28E0&SUBSYS_17421025", 0, 0, 0, 100, 0, 0, 0, 0), new("PCI\\VEN_10DE&DEV_28E1&SUBSYS_17421025", 0, 0, 0, 100, 0, 0, 0, 0)]),
        ["AN16-73"] = new("AN16-73", "PredatorSense-5.2.109", 2, 1, false, 1, 1, 0, [new("PCI\\VEN_10DE&DEV_25AC&SUBSYS_176C1025", 0, 0, 0, 100, 0, 0, 0, 0), new("PCI\\VEN_10DE&DEV_28E0&SUBSYS_176B1025", 0, 0, 0, 100, 0, 0, 0, 0), new("PCI\\VEN_10DE&DEV_28E1&SUBSYS_176B1025", 0, 0, 0, 100, 0, 0, 0, 0)]),
        ["AN17-41"] = new("AN17-41", "PredatorSense-5.2.109", 2, 1, false, 1, 1, 0, [new("PCI\\VEN_10DE&DEV_2860&SUBSYS_16771025", 0, 0, 50, 100, 0, 0, 0, 0), new("PCI\\VEN_10DE&DEV_28A1&SUBSYS_16851025", 0, 0, 50, 100, 0, 0, 0, 0), new("PCI\\VEN_10DE&DEV_28E0&SUBSYS_16771025", 0, 0, 50, 100, 0, 0, 0, 0), new("PCI\\VEN_10DE&DEV_28E1&SUBSYS_16771025", 0, 0, 50, 100, 0, 0, 0, 0)]),
        ["AN17-42"] = new("AN17-42", "PredatorSense-5.2.109", 2, 1, false, 1, 1, 0, [new("PCI\\VEN_10DE&DEV_25AC&SUBSYS_17531025", 0, 0, 50, 100, 0, 0, 0, 0), new("PCI\\VEN_10DE&DEV_2860&SUBSYS_17331025", 0, 0, 50, 100, 0, 0, 0, 0), new("PCI\\VEN_10DE&DEV_28E0&SUBSYS_17331025", 0, 0, 50, 100, 0, 0, 0, 0), new("PCI\\VEN_10DE&DEV_28E1&SUBSYS_17331025", 0, 0, 50, 100, 0, 0, 0, 0)]),
        ["AN17-51"] = new("AN17-51", "PredatorSense-5.2.109", 2, 1, false, 1, 1, 0, [new("PCI\\VEN_10DE&DEV_25AC&SUBSYS_16871025", 0, 0, 0, 100, 0, 0, 0, 200), new("PCI\\VEN_10DE&DEV_28A1&SUBSYS_16871025", 0, 0, 0, 100, 0, 0, 0, 200), new("PCI\\VEN_10DE&DEV_28E0&SUBSYS_16751025", 0, 0, 0, 100, 0, 0, 0, 200), new("PCI\\VEN_10DE&DEV_28E1&SUBSYS_16751025", 0, 0, 0, 100, 0, 0, 0, 200)]),
        ["AN17-71"] = new("AN17-71", "PredatorSense-5.2.109", 2, 1, false, 1, 1, 0, [new("PCI\\VEN_10DE&DEV_28A1&SUBSYS_16861025", 0, 0, 0, 100, 0, 0, 0, 200), new("PCI\\VEN_10DE&DEV_28E0&SUBSYS_16741025", 0, 0, 0, 100, 0, 0, 0, 200), new("PCI\\VEN_10DE&DEV_28E1&SUBSYS_16741025", 0, 0, 0, 100, 0, 0, 0, 200)]),
        ["AN17-72"] = new("AN17-72", "PredatorSense-5.2.109", 2, 1, false, 1, 1, 0, [new("PCI\\VEN_10DE&DEV_25AC&SUBSYS_17451025", 0, 0, 0, 100, 0, 0, 0, 200), new("PCI\\VEN_10DE&DEV_28E0&SUBSYS_17381025", 0, 0, 0, 100, 0, 0, 0, 0), new("PCI\\VEN_10DE&DEV_28E1&SUBSYS_17381025", 0, 0, 0, 100, 0, 0, 0, 0)]),
        ["AN515-42"] = new("AN515-42", "NitroSense-3.01.3056", 0, 0, false, 1, 1, 0, []),
        ["AN515-43"] = new("AN515-43", "NitroSense-3.01.3056", 1, 1, false, 1, 1, 0, []),
        ["AN515-44"] = new("AN515-44", "NitroSense-3.01.3056", 1, 1, false, 1, 1, 0, []),
        ["AN515-45"] = new("AN515-45", "NitroSense-3.01.3056", 1, 1, false, 1, 1, 0, []),
        ["AN515-46"] = new("AN515-46", "NitroSense-3.01.3056", 2, 1, false, 1, 1, 0, [new("PCI\\VEN_10DE&DEV_1F9D&SUBSYS_159E1025", 0, 0, 100, 100, 0, 0, 200, 200), new("PCI\\VEN_10DE&DEV_249D&SUBSYS_159E1025", 0, 0, 100, 100, 0, 0, 200, 200), new("PCI\\VEN_10DE&DEV_24A0&SUBSYS_159E1025", 0, 0, 100, 100, 0, 0, 200, 200), new("PCI\\VEN_10DE&DEV_2520&SUBSYS_159E1025", 0, 0, 100, 100, 0, 0, 200, 200), new("PCI\\VEN_10DE&DEV_25A0&SUBSYS_159E1025", 0, 0, 100, 100, 0, 0, 200, 200), new("PCI\\VEN_10DE&DEV_25A2&SUBSYS_159E1025", 0, 0, 100, 100, 0, 0, 200, 200), new("PCI\\VEN_10DE&DEV_25A5&SUBSYS_159E1025", 0, 0, 100, 100, 0, 0, 200, 200), new("PCI\\VEN_10DE&DEV_25AD&SUBSYS_159E1025", 0, 0, 100, 100, 0, 0, 200, 200)]),
        ["AN515-47"] = new("AN515-47", "NitroSense-3.01.3056", 2, 1, false, 1, 1, 0, [new("PCI\\VEN_10DE&DEV_1F9D&SUBSYS_159E1025", 0, 0, 100, 100, 0, 0, 200, 200), new("PCI\\VEN_10DE&DEV_249D&SUBSYS_159E1025", 0, 0, 100, 100, 0, 0, 200, 200), new("PCI\\VEN_10DE&DEV_24A0&SUBSYS_159E1025", 0, 0, 100, 100, 0, 0, 200, 200), new("PCI\\VEN_10DE&DEV_2520&SUBSYS_159E1025", 0, 0, 100, 100, 0, 0, 200, 200), new("PCI\\VEN_10DE&DEV_25A0&SUBSYS_159E1025", 0, 0, 100, 100, 0, 0, 200, 200), new("PCI\\VEN_10DE&DEV_25A2&SUBSYS_159E1025", 0, 0, 100, 100, 0, 0, 200, 200), new("PCI\\VEN_10DE&DEV_25A5&SUBSYS_159E1025", 0, 0, 100, 100, 0, 0, 200, 200), new("PCI\\VEN_10DE&DEV_25AD&SUBSYS_159E1025", 0, 0, 100, 100, 0, 0, 200, 200)]),
        ["AN515-51S"] = new("AN515-51S", "NitroSense-3.01.3056", 1, 1, false, 1, 1, 0, []),
        ["AN515-52"] = new("AN515-52", "NitroSense-3.01.3056", 0, 0, false, 1, 1, 0, []),
        ["AN515-53"] = new("AN515-53", "NitroSense-3.01.3056", 0, 0, false, 1, 1, 0, []),
        ["AN515-54"] = new("AN515-54", "NitroSense-3.01.3056", 1, 1, false, 1, 1, 0, []),
        ["AN515-55"] = new("AN515-55", "NitroSense-3.01.3056", 1, 1, false, 1, 1, 0, []),
        ["AN515-56"] = new("AN515-56", "NitroSense-3.01.3056", 1, 1, false, 1, 1, 0, []),
        ["AN515-57"] = new("AN515-57", "NitroSense-3.01.3056", 1, 1, false, 1, 1, 0, []),
        ["AN515-58"] = new("AN515-58", "PredatorSense-5.2.109", 2, 1, false, 1, 1, 0, [new("PCI\\VEN_10DE&DEV_1F9D&SUBSYS_159C1025", 0, 0, 100, 100, 0, 0, 200, 200), new("PCI\\VEN_10DE&DEV_249D&SUBSYS_159C1025", 0, 0, 100, 100, 0, 0, 200, 200), new("PCI\\VEN_10DE&DEV_24A0&SUBSYS_159C1025", 0, 0, 100, 100, 0, 0, 200, 200), new("PCI\\VEN_10DE&DEV_2520&SUBSYS_159C1025", 0, 0, 100, 100, 0, 0, 200, 200), new("PCI\\VEN_10DE&DEV_2560&SUBSYS_16461025", 0, 0, 100, 100, 0, 0, 200, 200), new("PCI\\VEN_10DE&DEV_25A0&SUBSYS_159C1025", 0, 0, 100, 100, 0, 0, 200, 200), new("PCI\\VEN_10DE&DEV_25A2&SUBSYS_159C1025", 0, 0, 100, 100, 0, 0, 200, 200), new("PCI\\VEN_10DE&DEV_25A5&SUBSYS_159C1025", 0, 0, 100, 100, 0, 0, 200, 200), new("PCI\\VEN_10DE&DEV_25AD&SUBSYS_159C1025", 0, 0, 100, 100, 0, 0, 200, 200), new("PCI\\VEN_10DE&DEV_25AD_&SUBSYS_159C1025", 0, 0, 100, 100, 0, 0, 200, 200), new("PCI\\VEN_10DE&DEV_28A0&SUBSYS_159C1025", 0, 0, 100, 100, 0, 0, 200, 200), new("PCI\\VEN_10DE&DEV_28A0_&SUBSYS_159C1025", 0, 0, 100, 100, 0, 0, 200, 200), new("PCI\\VEN_10DE&DEV_28A1&SUBSYS_159C1025", 0, 0, 100, 100, 0, 0, 200, 200), new("PCI\\VEN_10DE&DEV_28A1_&SUBSYS_159C1025", 0, 0, 100, 100, 0, 0, 200, 200)]),
        ["AN517-41"] = new("AN517-41", "NitroSense-3.01.3056", 1, 1, false, 1, 1, 0, []),
        ["AN517-42"] = new("AN517-42", "NitroSense-3.01.3056", 2, 1, false, 1, 1, 0, [new("PCI\\VEN_10DE&DEV_1F9D&SUBSYS_159D1025", 0, 0, 100, 100, 0, 0, 200, 200), new("PCI\\VEN_10DE&DEV_249D&SUBSYS_159D1025", 0, 0, 100, 100, 0, 0, 200, 200), new("PCI\\VEN_10DE&DEV_24A0&SUBSYS_159D1025", 0, 0, 100, 100, 0, 0, 200, 200), new("PCI\\VEN_10DE&DEV_2520&SUBSYS_159D1025", 0, 0, 100, 100, 0, 0, 200, 200), new("PCI\\VEN_10DE&DEV_25A0&SUBSYS_159D1025", 0, 0, 100, 100, 0, 0, 200, 200), new("PCI\\VEN_10DE&DEV_25A2&SUBSYS_159D1025", 0, 0, 100, 100, 0, 0, 200, 200), new("PCI\\VEN_10DE&DEV_25A5&SUBSYS_159D1025", 0, 0, 100, 100, 0, 0, 200, 200), new("PCI\\VEN_10DE&DEV_25AD&SUBSYS_159D1025", 0, 0, 100, 100, 0, 0, 200, 200)]),
        ["AN517-43"] = new("AN517-43", "NitroSense-3.01.3056", 2, 1, false, 1, 1, 0, [new("PCI\\VEN_10DE&DEV_1F9D&SUBSYS_159D1025", 0, 0, 100, 100, 0, 0, 200, 200), new("PCI\\VEN_10DE&DEV_249D&SUBSYS_159D1025", 0, 0, 100, 100, 0, 0, 200, 200), new("PCI\\VEN_10DE&DEV_24A0&SUBSYS_159D1025", 0, 0, 100, 100, 0, 0, 200, 200), new("PCI\\VEN_10DE&DEV_2520&SUBSYS_159D1025", 0, 0, 100, 100, 0, 0, 200, 200), new("PCI\\VEN_10DE&DEV_25A0&SUBSYS_159D1025", 0, 0, 100, 100, 0, 0, 200, 200), new("PCI\\VEN_10DE&DEV_25A2&SUBSYS_159D1025", 0, 0, 100, 100, 0, 0, 200, 200), new("PCI\\VEN_10DE&DEV_25A5&SUBSYS_159D1025", 0, 0, 100, 100, 0, 0, 200, 200), new("PCI\\VEN_10DE&DEV_25AD&SUBSYS_159D1025", 0, 0, 100, 100, 0, 0, 200, 200)]),
        ["AN517-51"] = new("AN517-51", "NitroSense-3.01.3056", 1, 1, false, 1, 1, 0, []),
        ["AN517-52"] = new("AN517-52", "NitroSense-3.01.3056", 1, 1, false, 1, 1, 0, []),
        ["AN517-53"] = new("AN517-53", "NitroSense-3.01.3056", 1, 1, false, 1, 1, 0, []),
        ["AN517-54"] = new("AN517-54", "NitroSense-3.01.3056", 1, 1, false, 1, 1, 0, []),
        ["AN517-55"] = new("AN517-55", "PredatorSense-5.2.109", 2, 1, false, 1, 1, 0, [new("PCI\\VEN_10DE&DEV_1F9D&SUBSYS_15971025", 0, 0, 100, 100, 0, 0, 200, 200), new("PCI\\VEN_10DE&DEV_249D&SUBSYS_15971025", 0, 0, 100, 100, 0, 0, 200, 200), new("PCI\\VEN_10DE&DEV_24A0&SUBSYS_15971025", 0, 0, 100, 100, 0, 0, 200, 200), new("PCI\\VEN_10DE&DEV_2520&SUBSYS_15971025", 0, 0, 100, 100, 0, 0, 200, 200), new("PCI\\VEN_10DE&DEV_25A0&SUBSYS_15971025", 0, 0, 100, 100, 0, 0, 200, 200), new("PCI\\VEN_10DE&DEV_25A2&SUBSYS_15971025", 0, 0, 100, 100, 0, 0, 200, 200), new("PCI\\VEN_10DE&DEV_25A5&SUBSYS_15971025", 0, 0, 100, 100, 0, 0, 200, 200), new("PCI\\VEN_10DE&DEV_25AD&SUBSYS_15971025", 0, 0, 100, 100, 0, 0, 200, 200), new("PCI\\VEN_10DE&DEV_25AD_&SUBSYS_15971025", 0, 0, 100, 100, 0, 0, 200, 200), new("PCI\\VEN_10DE&DEV_28A0&SUBSYS_15971025", 0, 0, 100, 100, 0, 0, 200, 200), new("PCI\\VEN_10DE&DEV_28A0_&SUBSYS_15971025", 0, 0, 100, 100, 0, 0, 200, 200), new("PCI\\VEN_10DE&DEV_28A1&SUBSYS_15971025", 0, 0, 100, 100, 0, 0, 200, 200), new("PCI\\VEN_10DE&DEV_28A1_&SUBSYS_15971025", 0, 0, 100, 100, 0, 0, 200, 200)]),
        ["AN715-41"] = new("AN715-41", "NitroSense-3.01.3056", 1, 1, false, 1, 1, 0, []),
        ["AN715-51"] = new("AN715-51", "NitroSense-3.01.3056", 1, 1, false, 1, 1, 0, []),
        ["AN715-52"] = new("AN715-52", "NitroSense-3.01.3056", 1, 1, false, 1, 1, 0, []),
        ["ANV14-61"] = new("ANV14-61", "PredatorSense-5.2.109", 2, 1, false, 1, 1, 0, [new("PCI\\VEN_10DE&DEV_25AC&SUBSYS_17991025", 0, 0, 0, 100, 0, 0, 0, 0), new("PCI\\VEN_10DE&DEV_25AD&SUBSYS_17991025", 0, 0, 0, 100, 0, 0, 0, 0), new("PCI\\VEN_10DE&DEV_28A1&SUBSYS_17991025", 0, 0, 0, 100, 0, 0, 0, 0)]),
        ["ANV15-41"] = new("ANV15-41", "PredatorSense-5.2.109", 2, 1, false, 1, 1, 0, [new("PCI\\VEN_10DE&DEV_25AC&SUBSYS_17581025", 0, 0, 100, 100, 0, 0, 0, 0), new("PCI\\VEN_10DE&DEV_25AD&SUBSYS_17581025", 0, 0, 100, 100, 0, 0, 200, 200), new("PCI\\VEN_10DE&DEV_28A0&SUBSYS_17581025", 0, 0, 100, 100, 0, 0, 200, 200), new("PCI\\VEN_10DE&DEV_28A1&SUBSYS_17581025", 0, 0, 100, 100, 0, 0, 200, 200)]),
        ["ANV15-42"] = new("ANV15-42", "PredatorSense-5.2.109", 2, 1, false, 1, 1, 0, [new("PCI\\VEN_10DE&DEV_25AC&SUBSYS_18551025", 0, 0, 100, 100, 0, 0, 0, 0), new("PCI\\VEN_10DE&DEV_28A1&SUBSYS_18551025", 0, 0, 100, 100, 0, 0, 0, 0)]),
        ["ANV15-51"] = new("ANV15-51", "PredatorSense-5.2.109", 2, 1, false, 1, 1, 0, [new("PCI\\VEN_10DE&DEV_25AC&SUBSYS_171E1025", 0, 0, 100, 100, 0, 0, 0, 0), new("PCI\\VEN_10DE&DEV_25AD&SUBSYS_171E1025", 0, 0, 100, 100, 0, 0, 200, 200), new("PCI\\VEN_10DE&DEV_28A1&SUBSYS_171E1025", 0, 0, 100, 100, 0, 0, 200, 200)]),
        ["ANV15-52"] = new("ANV15-52", "PredatorSense-5.2.109", 2, 1, false, 1, 1, 0, [new("PCI\\VEN_10DE&DEV_25AC&SUBSYS_18541025", 0, 0, 100, 100, 0, 0, 0, 0), new("PCI\\VEN_10DE&DEV_25AD&SUBSYS_18541025", 0, 0, 100, 100, 0, 0, 200, 200), new("PCI\\VEN_10DE&DEV_28A1&SUBSYS_18541025", 0, 0, 100, 100, 0, 0, 200, 200)]),
        ["ANV16-41"] = new("ANV16-41", "PredatorSense-5.2.109", 2, 1, false, 1, 1, 0, [new("PCI\\VEN_10DE&DEV_25AC&SUBSYS_172C1025", 0, 0, 0, 100, 0, 0, 0, 0), new("PCI\\VEN_10DE&DEV_25AD&SUBSYS_172C1025", 0, 0, 0, 100, 0, 0, 0, 200), new("PCI\\VEN_10DE&DEV_28A0&SUBSYS_172C1025", 0, 0, 0, 100, 0, 0, 0, 200), new("PCI\\VEN_10DE&DEV_28A1&SUBSYS_172C1025", 0, 0, 0, 100, 0, 0, 0, 200)]),
        ["ANV16-42"] = new("ANV16-42", "PredatorSense-5.2.109", 2, 1, false, 1, 1, 0, [new("PCI\\VEN_10DE&DEV_25AC&SUBSYS_19091025", 0, 0, 0, 100, 0, 0, 0, 200), new("PCI\\VEN_10DE&DEV_28A1&SUBSYS_19091025", 0, 0, 0, 100, 0, 0, 0, 200)]),
        ["ANV16-61"] = new("ANV16-61", "PredatorSense-5.2.109", 2, 1, false, 1, 1, 0, [new("PCI\\VEN_10DE&DEV_25AC&SUBSYS_18371025", 0, 0, 0, 100, 0, 0, 0, 200), new("PCI\\VEN_10DE&DEV_28A1&SUBSYS_18371025", 0, 0, 0, 100, 0, 0, 0, 200)]),
        ["ANV16-71"] = new("ANV16-71", "PredatorSense-5.2.109", 2, 1, false, 1, 1, 0, [new("PCI\\VEN_10DE&DEV_25AC&SUBSYS_181A1025", 0, 0, 0, 100, 0, 0, 0, 0), new("PCI\\VEN_10DE&DEV_25AD&SUBSYS_181A1025", 0, 0, 0, 100, 0, 0, 0, 200), new("PCI\\VEN_10DE&DEV_28A0&SUBSYS_181A1025", 0, 0, 0, 100, 0, 0, 0, 200), new("PCI\\VEN_10DE&DEV_28A1&SUBSYS_181A1025", 0, 0, 0, 100, 0, 0, 0, 200)]),
        ["ANV17-41"] = new("ANV17-41", "PredatorSense-5.2.109", 2, 1, false, 1, 1, 0, [new("PCI\\VEN_10DE&DEV_25AC&SUBSYS_190A1025", 0, 0, 0, 100, 0, 0, 0, 200), new("PCI\\VEN_10DE&DEV_28A1&SUBSYS_190A1025", 0, 0, 0, 100, 0, 0, 0, 200)]),
        ["ANV17-61"] = new("ANV17-61", "PredatorSense-5.2.109", 2, 1, false, 1, 1, 0, [new("PCI\\VEN_10DE&DEV_25AC&SUBSYS_183B1025", 0, 0, 0, 100, 0, 0, 0, 200), new("PCI\\VEN_10DE&DEV_28A1&SUBSYS_183B1025", 0, 0, 0, 100, 0, 0, 0, 200)]),
        ["PH16-71"] = new("PH16-71", "PredatorSense-5.2.109", 0, 4, false, 1, 1, 0, [new("PCI\\VEN_10DE&DEV_27E0&SUBSYS_166C1025", 0, 0, 0, 100, 0, 0, 0, 200), new("PCI\\VEN_10DE&DEV_27E0&SUBSYS_16811025", 0, 0, 0, 100, 0, 0, 0, 200), new("PCI\\VEN_10DE&DEV_2860&SUBSYS_166C1025", 0, 0, 0, 100, 0, 0, 0, 200), new("PCI\\VEN_10DE&DEV_2860&SUBSYS_16811025", 0, 0, 0, 100, 0, 0, 0, 200), new("PCI\\VEN_10DE&DEV_28E0&SUBSYS_166C1025", 0, 0, 0, 100, 0, 0, 0, 200), new("PCI\\VEN_10DE&DEV_28E0&SUBSYS_16811025", 0, 0, 0, 100, 0, 0, 0, 200)]),
        ["PH16-72"] = new("PH16-72", "PredatorSense-5.2.109", 0, 4, false, 1, 1, 0, [new("PCI\\VEN_10DE&DEV_2757&SUBSYS_172D1025", 0, 0, 0, 100, 0, 0, 0, 200), new("PCI\\VEN_10DE&DEV_27E0&SUBSYS_172D1025", 0, 0, 0, 100, 0, 0, 0, 200), new("PCI\\VEN_10DE&DEV_2860&SUBSYS_172D1025", 0, 0, 0, 100, 0, 0, 0, 0)], SupportsEcLogo: true, Is2024PlusChassis: true),
        ["PH16-73"] = new("PH16-73", "PredatorSense-5.2.109", 0, 4, false, 1, 1, 0, [], SupportsEcLogo: true, Is2024PlusChassis: true),
        ["PH18-71"] = new("PH18-71", "PredatorSense-5.2.109", 0, 4, false, 1, 1, 0, [new("PCI\\VEN_10DE&DEV_27E0&SUBSYS_166E1025", 0, 0, 0, 100, 0, 0, 0, 200), new("PCI\\VEN_10DE&DEV_27E0&SUBSYS_16821025", 0, 0, 0, 100, 0, 0, 0, 200), new("PCI\\VEN_10DE&DEV_2860&SUBSYS_166E1025", 0, 0, 0, 100, 0, 0, 0, 200), new("PCI\\VEN_10DE&DEV_2860&SUBSYS_16821025", 0, 0, 0, 100, 0, 0, 0, 200), new("PCI\\VEN_10DE&DEV_28E0&SUBSYS_166E1025", 0, 0, 0, 100, 0, 0, 0, 200), new("PCI\\VEN_10DE&DEV_28E0&SUBSYS_16821025", 0, 0, 0, 100, 0, 0, 0, 200)]),
        ["PH18-72"] = new("PH18-72", "PredatorSense-5.2.109", 0, 4, false, 1, 1, 0, [new("PCI\\VEN_10DE&DEV_2757&SUBSYS_17361025", 0, 0, 0, 100, 0, 0, 0, 200), new("PCI\\VEN_10DE&DEV_27E0&SUBSYS_17361025", 0, 0, 0, 100, 0, 0, 0, 200), new("PCI\\VEN_10DE&DEV_2860&SUBSYS_17361025", 0, 0, 0, 100, 0, 0, 0, 0)], SupportsEcLogo: true, Is2024PlusChassis: true),
        ["PH18-73"] = new("PH18-73", "PredatorSense-5.2.109", 0, 4, false, 1, 1, 0, [], SupportsEcLogo: true, Is2024PlusChassis: true),
        ["PH315-54"] = new("PH315-54", "PredatorSense-5.2.109", 0, 4, false, 1, 1, 0, []),
        ["PH315-55"] = new("PH315-55", "PredatorSense-5.2.109", 0, 4, false, 1, 1, 0, [new("PCI\\VEN_10DE&DEV_249C&SUBSYS_15981025", 0, 0, 100, 100, 0, 0, 200, 200), new("PCI\\VEN_10DE&DEV_249D&SUBSYS_15981025", 0, 0, 100, 100, 0, 0, 200, 200), new("PCI\\VEN_10DE&DEV_24A0&SUBSYS_15981025", 0, 0, 100, 100, 0, 0, 200, 200), new("PCI\\VEN_10DE&DEV_24DC&SUBSYS_15991025", 0, 0, 100, 100, 0, 0, 200, 200), new("PCI\\VEN_10DE&DEV_24DD&SUBSYS_15991025", 0, 0, 100, 100, 0, 0, 200, 200), new("PCI\\VEN_10DE&DEV_24E0&SUBSYS_15991025", 0, 0, 100, 100, 0, 0, 200, 200), new("PCI\\VEN_10DE&DEV_2520&SUBSYS_15981025", 0, 0, 100, 100, 0, 0, 200, 200), new("PCI\\VEN_10DE&DEV_2560&SUBSYS_15991025", 0, 0, 100, 100, 0, 0, 200, 200)]),
        ["PH315-55S"] = new("PH315-55S", "PredatorSense-5.2.109", 0, 4, false, 1, 1, 0, [new("PCI\\VEN_10DE&DEV_249C&SUBSYS_15981025", 0, 0, 100, 100, 0, 0, 200, 200), new("PCI\\VEN_10DE&DEV_249D&SUBSYS_15981025", 0, 0, 100, 100, 0, 0, 200, 200), new("PCI\\VEN_10DE&DEV_24A0&SUBSYS_15981025", 0, 0, 100, 100, 0, 0, 200, 200), new("PCI\\VEN_10DE&DEV_24DC&SUBSYS_15991025", 0, 0, 100, 100, 0, 0, 200, 200), new("PCI\\VEN_10DE&DEV_24DD&SUBSYS_15991025", 0, 0, 100, 100, 0, 0, 200, 200), new("PCI\\VEN_10DE&DEV_24E0&SUBSYS_15991025", 0, 0, 100, 100, 0, 0, 200, 200), new("PCI\\VEN_10DE&DEV_2520&SUBSYS_15981025", 0, 0, 100, 100, 0, 0, 200, 200), new("PCI\\VEN_10DE&DEV_2560&SUBSYS_15991025", 0, 0, 100, 100, 0, 0, 200, 200)]),
        ["PH317-55"] = new("PH317-55", "PredatorSense-5.2.109", 0, 4, false, 1, 1, 0, []),
        ["PH317-56"] = new("PH317-56", "PredatorSense-5.2.109", 0, 4, false, 1, 1, 0, []),
        ["PH517-52"] = new("PH517-52", "PredatorSense-5.2.109", 0, 4, false, 1, 1, 0, []),
        ["PH3D15-71"] = new("PH3D15-71", "PredatorSense-5.2.109", 0, 4, false, 1, 1, 0, [new("PCI\\VEN_10DE&DEV_24A0&SUBSYS_17091025", 0, 0, 100, 100, 0, 0, 200, 200), new("PCI\\VEN_10DE&DEV_27A0&SUBSYS_17091025", 0, 0, 100, 100, 0, 0, 200, 200)]),
        ["PHN14-51"] = new("PHN14-51", "PredatorSense-5.2.109", 0, 4, false, 1, 1, 0, [new("PCI\\VEN_10DE&DEV_2860&SUBSYS_17291025", 0, 0, 0, 100, 0, 0, 0, 0), new("PCI\\VEN_10DE&DEV_28E0&SUBSYS_17291025", 0, 0, 0, 100, 0, 0, 0, 0), new("PCI\\VEN_10DE&DEV_28E1&SUBSYS_17291025", 0, 0, 0, 100, 0, 0, 0, 0)], SupportsEcLogo: true, Is2024PlusChassis: true),
        ["PHN16-71"] = new("PHN16-71", "PredatorSense-5.2.109", 0, 4, false, 1, 1, 0, [new("PCI\\VEN_10DE&DEV_2860&SUBSYS_170F1025", 0, 0, 0, 100, 0, 0, 0, 200), new("PCI\\VEN_10DE&DEV_28A0&SUBSYS_170F1025", 0, 0, 0, 100, 0, 0, 0, 200), new("PCI\\VEN_10DE&DEV_28A1&SUBSYS_170F1025", 0, 0, 0, 100, 0, 0, 0, 200), new("PCI\\VEN_10DE&DEV_28E0&SUBSYS_170F1025", 0, 0, 0, 100, 0, 0, 0, 200), new("PCI\\VEN_10DE&DEV_28E1&SUBSYS_170F1025", 0, 0, 0, 100, 0, 0, 0, 200)]),
        ["PHN16-72"] = new("PHN16-72", "PredatorSense-5.2.109", 0, 4, false, 1, 1, 0, [new("PCI\\VEN_10DE&DEV_2860&SUBSYS_17311025", 0, 0, 0, 100, 0, 0, 0, 200), new("PCI\\VEN_10DE&DEV_28E0&SUBSYS_17311025", 0, 0, 0, 100, 0, 0, 0, 200), new("PCI\\VEN_10DE&DEV_28E1&SUBSYS_17311025", 0, 0, 0, 100, 0, 0, 0, 200)], SupportsEcLogo: true, Is2024PlusChassis: true),
        ["PHN16-73"] = new("PHN16-73", "PredatorSense-5.2.109", 0, 4, false, 1, 1, 0, [], SupportsEcLogo: true, Is2024PlusChassis: true),
        ["PHN16S-71"] = new("PHN16S-71", "PredatorSense-5.2.109", 0, 4, false, 1, 1, 0, [], SupportsEcLogo: true, Is2024PlusChassis: true),
        ["PHN18-71"] = new("PHN18-71", "PredatorSense-5.2.109", 0, 4, false, 1, 1, 0, [new("PCI\\VEN_10DE&DEV_2860&SUBSYS_17301025", 0, 0, 0, 100, 0, 0, 0, 200), new("PCI\\VEN_10DE&DEV_28E0&SUBSYS_17301025", 0, 0, 0, 100, 0, 0, 0, 200), new("PCI\\VEN_10DE&DEV_28E1&SUBSYS_17301025", 0, 0, 0, 100, 0, 0, 0, 200)], SupportsEcLogo: true, Is2024PlusChassis: true),
        ["PHN18-72"] = new("PHN18-72", "PredatorSense-5.2.109", 0, 4, false, 1, 1, 0, [], SupportsEcLogo: true, Is2024PlusChassis: true),
        ["PT14-51"] = new("PT14-51", "PredatorSense-5.2.109", 0, 4, false, 1, 1, 0, [new("PCI\\VEN_10DE&DEV_2860&SUBSYS_166D1025", 0, 0, 0, 100, 0, 0, 0, 0), new("PCI\\VEN_10DE&DEV_28E0&SUBSYS_166D1025", 0, 0, 0, 100, 0, 0, 0, 0), new("PCI\\VEN_10DE&DEV_28E1&SUBSYS_166D1025", 0, 0, 0, 100, 0, 0, 0, 0)]),
        ["PT14-52"] = new("PT14-52", "PredatorSense-5.2.109", 0, 4, false, 1, 1, 0, [], SupportsEcLogo: true, Is2024PlusChassis: true),
        ["PT14-52T"] = new("PT14-52T", "PredatorSense-5.2.109", 0, 4, false, 1, 1, 0, [], SupportsEcLogo: true, Is2024PlusChassis: true),
        ["PT16-51"] = new("PT16-51", "PredatorSense-5.2.109", 0, 4, false, 1, 1, 0, [new("PCI\\VEN_10DE&DEV_2860&SUBSYS_166F1025", 0, 0, 0, 100, 0, 0, 0, 0), new("PCI\\VEN_10DE&DEV_2860&SUBSYS_16751025", 0, 0, 0, 100, 0, 0, 0, 0), new("PCI\\VEN_10DE&DEV_28E0&SUBSYS_166F1025", 0, 0, 0, 100, 0, 0, 0, 0), new("PCI\\VEN_10DE&DEV_28E1&SUBSYS_166F1025", 0, 0, 0, 100, 0, 0, 0, 0)]),
        ["PT16-52"] = new("PT16-52", "PredatorSense-5.2.109", 0, 4, false, 1, 1, 0, [], SupportsEcLogo: true, Is2024PlusChassis: true),
        ["PTN16-51"] = new("PTN16-51", "PredatorSense-5.2.109", 0, 4, false, 1, 1, 0, [new("PCI\\VEN_10DE&DEV_2860&SUBSYS_17491025", 0, 0, 0, 100, 0, 0, 0, 0), new("PCI\\VEN_10DE&DEV_28E0&SUBSYS_17491025", 0, 0, 0, 100, 0, 0, 0, 0), new("PCI\\VEN_10DE&DEV_28E1&SUBSYS_17491025", 0, 0, 0, 100, 0, 0, 0, 0)], SupportsEcLogo: true, Is2024PlusChassis: true),
        ["PTX17-71"] = new("PTX17-71", "PredatorSense-5.2.109", 0, 4, false, 1, 2, 0, [new("PCI\\VEN_10DE&DEV_2757&SUBSYS_167B1025", 0, 0, 0, 100, 0, 0, 0, 0)]),
        ["AN16-52"] = new("AN16-52", "PredatorSense-5.2.109", 2, 1, false, 1, 1, 0, [], Is2024PlusChassis: true),
        ["AN515-45S"] = new("AN515-45S", "NitroSense-3.01.3056", 1, 1, false, 1, 1, 0, []),
        ["AN515-51"] = new("AN515-51", "NitroSense-3.01.3056", 0, 0, false, 1, 1, 0, []),
        ["AN515-57S"] = new("AN515-57S", "NitroSense-3.01.3056", 1, 1, false, 1, 1, 0, []),
        ["ANV16-51"] = new("ANV16-51", "PredatorSense-5.2.109", 2, 1, false, 1, 1, 0, [], Is2024PlusChassis: true),
        ["ANV16-72"] = new("ANV16-72", "PredatorSense-5.2.109", 2, 1, false, 1, 1, 0, [], Is2024PlusChassis: true),
        ["N50-650"] = new("N50-650", "PredatorSense-5.2.109", 0, 0, false, 1, 1, 1, []),
        ["PO3-650"] = new("PO3-650", "PredatorSense-5.2.109", 0, 0, false, 1, 1, 1, []),
        ["PO5-650"] = new("PO5-650", "PredatorSense-5.2.109", 0, 0, false, 1, 1, 1, []),
    });

    public static OemModelCatalogEntry? TryGetModel(string? normalizedModel) =>
        !string.IsNullOrWhiteSpace(normalizedModel) && Entries.TryGetValue(normalizedModel.Trim(), out var entry) ? entry : null;

    public static (int CoreMhz, int RamMhz) GetSafeGpuOffsets(string? normalizedModel, string? pciHardwareId, byte powerMode)
    {
        var entry = TryGetModel(normalizedModel);
        if (entry == null || entry.GpuProfiles.Count == 0) return (0, 0);
        if (!string.IsNullOrWhiteSpace(pciHardwareId))
        {
            var exact = entry.GpuProfiles.FirstOrDefault(g => pciHardwareId.Contains(g.PciSubsystemId, StringComparison.OrdinalIgnoreCase));
            if (exact != null) return exact.GetSafeOffsetsForMode(powerMode);
        }
        return entry.GpuProfiles[0].GetSafeOffsetsForMode(powerMode);
    }
}
