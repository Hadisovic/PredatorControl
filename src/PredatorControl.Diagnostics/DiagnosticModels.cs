namespace PredatorControl.Diagnostics;

internal sealed class DiagnosticReport
{
    public string BackendVersion { get; init; } = "1.4.5-dev";
    public string TimestampUtc { get; init; } = DateTime.UtcNow.ToString("O");
    public string Mode { get; init; } = "read-only";
    public SystemIdentityInfo System { get; init; } = new();
    public List<ServiceProbeInfo> AcerServices { get; init; } = [];
    public List<WmiClassSchemaInfo> WmiClasses { get; init; } = [];
    public List<HidEndpointInfo> HidLightingEndpoints { get; init; } = [];
    public string? SmbiosType172Version { get; set; }
    public Dictionary<string, string> SmbiosType172Features { get; init; } = new();
    public bool WindowsDynamicLightingEnabled { get; set; }
    public Dictionary<string, object?> ReadOnlyState { get; init; } = new();
    public List<CapabilityResolutionInfo> Capabilities { get; init; } = [];
    public List<string> FeatureRegistrySnapshot { get; init; } = [];
    public List<string> Logs { get; init; } = [];
}

internal sealed class SystemIdentityInfo
{
    public string Manufacturer { get; set; } = string.Empty;
    public string Model { get; set; } = string.Empty;
    public string ProductName { get; set; } = string.Empty;
    public string NormalizedModel { get; set; } = string.Empty;
    public string Family { get; set; } = "Unknown";
    public string BaseBoardProduct { get; set; } = string.Empty;
    public string BiosVersion { get; set; } = string.Empty;
    public string EcVersion { get; set; } = string.Empty;
    public string WindowsVersion { get; set; } = string.Empty;
    public string SerialStatus { get; set; } = "[REDACTED-SERIAL]";
}

internal sealed class ServiceProbeInfo
{
    public string ServiceName { get; set; } = string.Empty;
    public string Status { get; set; } = string.Empty;
    public string StartType { get; set; } = string.Empty;
    public string ExecutablePath { get; set; } = string.Empty;
    public string Sha256 { get; set; } = string.Empty;
}

internal sealed class WmiClassSchemaInfo
{
    public string Namespace { get; set; } = @"root\WMI";
    public string ClassName { get; set; } = string.Empty;
    public bool Present { get; set; }
    public List<string> Methods { get; set; } = [];
}

internal sealed class HidEndpointInfo
{
    public string VendorId { get; set; } = string.Empty;
    public string ProductId { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string Status { get; set; } = string.Empty;
    public string DeviceIdPrefix { get; set; } = string.Empty;
}

internal sealed class CapabilityResolutionInfo
{
    public string Feature { get; set; } = string.Empty;
    public string Status { get; set; } = "Unknown";
    public string Confidence { get; set; } = "None";
    public string Backend { get; set; } = "none";
    public string? RequiredService { get; set; }
    public bool Writable { get; set; }
    public string? Notes { get; set; }
}
