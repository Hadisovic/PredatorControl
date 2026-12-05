using System.Management;
using System.Security.Cryptography;
using System.ServiceProcess;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace PredatorControl.Diagnostics;

internal static partial class ReadOnlyCollector
{
    private static readonly string[] TargetServices =
    [
        "AASSvc", "PSSvc", "AcerAgentService", "AcerCentralService",
        "AcerHardwareService", "AcerLightingService", "AcerQAAgent",
        "AcerCCAgent", "AcerDIAgent", "AcerSysMonitorService",
        "AcerEZService", "PredatorService", "NitroService"
    ];

    private static readonly string[] TargetWmiClasses =
    [
        "AcerGamingFunction", "APGeAction", "AcerGenericMethod",
        "BatteryControl", "AcerGenericEvent", "APGeEvent"
    ];

    private static readonly string[] TargetVids = ["VID_04F2", "VID_05AF", "VID_0D62"];

    [GeneratedRegex(@"(?:PHN|PH3D|PH|PTN|PTX|PT|ANV|AN)[0-9]{2,3}S?-(?:[0-9]{2,3}S?T?|I[0-9]{2})|[TN][0-9]{4}(?:-[A-Z])?", RegexOptions.IgnoreCase)]
    private static partial Regex ModelTokenRegex();

    public static DiagnosticReport Collect()
    {
        var report = new DiagnosticReport { Mode = "read-only" };
        report.Logs.Add($"[{DateTime.UtcNow:O}] Starting read-only diagnostic collection (v1.4.5-dev).");

        CollectSystemIdentity(report);
        CollectSmbiosType172(report);
        CollectWindowsDynamicLighting(report);
        CollectAcerServices(report);
        CollectWmiSchema(report);
        CollectHidEndpoints(report);
        CollectReadOnlyHardwareState(report);
        ResolveCapabilities(report);
        CollectFeatureRegistrySnapshot(report);

        report.Logs.Add($"[{DateTime.UtcNow:O}] Read-only collection completed.");
        return report;
    }

    private static void CollectSystemIdentity(DiagnosticReport report)
    {
        try
        {
            using var cs = new ManagementObjectSearcher(@"root\CIMV2", "SELECT Manufacturer, Model FROM Win32_ComputerSystem");
            foreach (ManagementObject obj in cs.Get())
            {
                report.System.Manufacturer = Redactor.Sanitize(obj["Manufacturer"]?.ToString());
                report.System.Model = Redactor.Sanitize(obj["Model"]?.ToString());
            }

            using var csp = new ManagementObjectSearcher(@"root\CIMV2", "SELECT Name, IdentifyingNumber FROM Win32_ComputerSystemProduct");
            foreach (ManagementObject obj in csp.Get())
            {
                report.System.ProductName = Redactor.Sanitize(obj["Name"]?.ToString());
                report.System.SerialStatus = Redactor.RedactSerial(obj["IdentifyingNumber"]?.ToString());
            }

            using var bb = new ManagementObjectSearcher(@"root\CIMV2", "SELECT Product FROM Win32_BaseBoard");
            foreach (ManagementObject obj in bb.Get())
                report.System.BaseBoardProduct = Redactor.Sanitize(obj["Product"]?.ToString());

            using var bios = new ManagementObjectSearcher(@"root\CIMV2", "SELECT SMBIOSBIOSVersion, EmbeddedControllerMajorVersion, EmbeddedControllerMinorVersion FROM Win32_BIOS");
            foreach (ManagementObject obj in bios.Get())
            {
                report.System.BiosVersion = Redactor.Sanitize(obj["SMBIOSBIOSVersion"]?.ToString());
                var maj = obj["EmbeddedControllerMajorVersion"];
                var min = obj["EmbeddedControllerMinorVersion"];
                if (maj != null && min != null)
                    report.System.EcVersion = $"{maj}.{min}";
            }

            using var key = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion");
            if (key != null)
            {
                string build = key.GetValue("CurrentBuildNumber")?.ToString() ?? "";
                string ubr = key.GetValue("UBR")?.ToString() ?? "";
                string disp = key.GetValue("DisplayVersion")?.ToString() ?? "";
                report.System.WindowsVersion = $"Windows {disp} (Build {build}.{ubr})";
            }

            string m1 = ModelTokenRegex().Match(report.System.Model).Value.ToUpperInvariant();
            string m2 = ModelTokenRegex().Match(report.System.ProductName).Value.ToUpperInvariant();
            if (!string.IsNullOrEmpty(m1) && !string.IsNullOrEmpty(m2) && m1 != m2)
            {
                report.System.NormalizedModel = string.Empty;
                report.Logs.Add($"Contradictory SMBIOS model tokens ({m1} vs {m2}); failing closed.");
            }
            else
            {
                report.System.NormalizedModel = !string.IsNullOrEmpty(m1) ? m1 : m2;
            }

            report.System.Family = ClassifyFamily(report.System.NormalizedModel, report.System.Model);
        }
        catch (Exception ex)
        {
            report.Logs.Add($"System identity error: {Redactor.Sanitize(ex.Message)}");
        }
    }

    private static string ClassifyFamily(string normalized, string rawModel)
    {
        string token = string.IsNullOrEmpty(normalized) ? rawModel : normalized;
        if (token.StartsWith("PHN", StringComparison.OrdinalIgnoreCase)) return "Predator Helios Neo";
        if (token.StartsWith("PH", StringComparison.OrdinalIgnoreCase)) return "Predator Helios";
        if (token.StartsWith("PT", StringComparison.OrdinalIgnoreCase)) return "Predator Triton";
        if (token.StartsWith("AN", StringComparison.OrdinalIgnoreCase) || token.StartsWith("N", StringComparison.OrdinalIgnoreCase)) return "Nitro";
        return "Unknown";
    }

    private static void CollectAcerServices(DiagnosticReport report)
    {
        ServiceController[] all = [];
        try { all = ServiceController.GetServices(); }
        catch (Exception ex)
        {
            report.Logs.Add($"Service enumeration error: {Redactor.Sanitize(ex.Message)}");
            return;
        }

        foreach (string name in TargetServices)
        {
            var svc = all.FirstOrDefault(s => s.ServiceName.Equals(name, StringComparison.OrdinalIgnoreCase));
            if (svc == null) continue;

            var info = new ServiceProbeInfo
            {
                ServiceName = svc.ServiceName,
                Status = svc.Status.ToString(),
                StartType = svc.StartType.ToString()
            };

            try
            {
                using var reg = Registry.LocalMachine.OpenSubKey($@"SYSTEM\CurrentControlSet\Services\{svc.ServiceName}");
                string? rawPath = reg?.GetValue("ImagePath")?.ToString();
                string exePath = ExtractExePath(rawPath);
                info.ExecutablePath = Redactor.Sanitize(exePath);
                if (!string.IsNullOrEmpty(exePath) && File.Exists(exePath))
                {
                    using var stream = new FileStream(exePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                    info.Sha256 = Convert.ToHexStringLower(SHA256.HashData(stream));
                }
            }
            catch (Exception ex)
            {
                report.Logs.Add($"Service {svc.ServiceName} metadata note: {Redactor.Sanitize(ex.Message)}");
            }

            report.AcerServices.Add(info);
        }
    }

    private static string ExtractExePath(string? imagePath)
    {
        if (string.IsNullOrWhiteSpace(imagePath)) return string.Empty;
        string trimmed = imagePath.Trim();
        if (trimmed.StartsWith('"'))
        {
            int end = trimmed.IndexOf('"', 1);
            return end > 1 ? trimmed[1..end] : string.Empty;
        }
        int exeIdx = trimmed.IndexOf(".exe", StringComparison.OrdinalIgnoreCase);
        return exeIdx > 0 ? trimmed[..(exeIdx + 4)] : trimmed.Split(' ')[0];
    }

    private static void CollectWmiSchema(DiagnosticReport report)
    {
        foreach (string clsName in TargetWmiClasses)
        {
            var info = new WmiClassSchemaInfo { ClassName = clsName };
            try
            {
                using var mc = new ManagementClass(@"root\WMI", clsName, null);
                mc.Get();
                info.Present = true;
                foreach (MethodData m in mc.Methods)
                    info.Methods.Add(m.Name);
                info.Methods.Sort(StringComparer.Ordinal);
            }
            catch
            {
                info.Present = false;
            }
            report.WmiClasses.Add(info);
        }
    }

    private static void CollectHidEndpoints(DiagnosticReport report)
    {
        try
        {
            using var searcher = new ManagementObjectSearcher(@"root\CIMV2", "SELECT DeviceID, Name, Status FROM Win32_PnPEntity WHERE DeviceID LIKE 'HID%'");
            foreach (ManagementObject obj in searcher.Get())
            {
                string devId = obj["DeviceID"]?.ToString() ?? string.Empty;
                string? vid = TargetVids.FirstOrDefault(v => devId.Contains(v, StringComparison.OrdinalIgnoreCase));
                if (vid == null) continue;

                var pidMatch = Regex.Match(devId, @"PID_[0-9A-Fa-f]{4}", RegexOptions.IgnoreCase);
                string prefix = devId.Length > 32 ? devId[..32] + "..." : devId;
                report.HidLightingEndpoints.Add(new HidEndpointInfo
                {
                    VendorId = vid,
                    ProductId = pidMatch.Success ? pidMatch.Value.ToUpperInvariant() : "UNKNOWN",
                    Name = Redactor.Sanitize(obj["Name"]?.ToString()),
                    Status = obj["Status"]?.ToString() ?? "Unknown",
                    DeviceIdPrefix = Redactor.Sanitize(prefix)
                });
            }
        }
        catch (Exception ex)
        {
            report.Logs.Add($"HID enumeration error: {Redactor.Sanitize(ex.Message)}");
        }
    }

    private static void CollectReadOnlyHardwareState(DiagnosticReport report)
    {
        var gaming = report.WmiClasses.FirstOrDefault(c => c.ClassName == "AcerGamingFunction");
        if (gaming?.Present == true)
        {
            if (gaming.Methods.Contains("GetGamingKBBacklight"))
            {
                try
                {
                    using var instance = GetFirstInstance("AcerGamingFunction");
                    if (instance != null)
                    {
                        using var inParams = instance.GetMethodParameters("GetGamingKBBacklight");
                        inParams["gmInput"] = 1u;
                        using var outParams = instance.InvokeMethod("GetGamingKBBacklight", inParams, null);
                        if (outParams?["gmOutput"] is byte[] bytes)
                            report.ReadOnlyState["GetGamingKBBacklight"] = Convert.ToHexString(bytes);
                        else
                            report.ReadOnlyState["GetGamingKBBacklight"] = outParams?["gmOutput"]?.ToString();
                    }
                }
                catch (Exception ex)
                {
                    report.ReadOnlyState["GetGamingKBBacklight"] = $"error: {Redactor.Sanitize(ex.Message)}";
                }
            }

            if (gaming.Methods.Contains("GetGamingSysInfo"))
            {
                try
                {
                    using var instance = GetFirstInstance("AcerGamingFunction");
                    if (instance != null)
                    {
                        using var inParams = instance.GetMethodParameters("GetGamingSysInfo");
                        inParams["gmInput"] = 0u;
                        using var outParams = instance.InvokeMethod("GetGamingSysInfo", inParams, null);
                        report.ReadOnlyState["GetGamingSysInfo(0)"] = outParams?["gmOutput"]?.ToString();
                    }
                }
                catch (Exception ex)
                {
                    report.ReadOnlyState["GetGamingSysInfo(0)"] = $"error: {Redactor.Sanitize(ex.Message)}";
                }
            }
        }

        var bat = report.WmiClasses.FirstOrDefault(c => c.ClassName == "BatteryControl");
        if (bat?.Present == true && bat.Methods.Contains("GetBatteryHealthControlStatus"))
        {
            try
            {
                using var instance = GetFirstInstance("BatteryControl");
                if (instance != null)
                {
                    using var outParams = instance.InvokeMethod("GetBatteryHealthControlStatus", null, null);
                    report.ReadOnlyState["BatteryHealthControlStatus"] = outParams?["ReturnValue"]?.ToString() ?? "invoked";
                }
            }
            catch (Exception ex)
            {
                report.ReadOnlyState["BatteryHealthControlStatus"] = $"error: {Redactor.Sanitize(ex.Message)}";
            }
        }
    }

    private static ManagementObject? GetFirstInstance(string className)
    {
        using var searcher = new ManagementObjectSearcher(@"root\WMI", $"SELECT * FROM {className}");
        foreach (ManagementObject obj in searcher.Get())
            return obj;
        return null;
    }

    private static void ResolveCapabilities(DiagnosticReport report)
    {
        bool isAcer = report.System.Manufacturer.Contains("Acer", StringComparison.OrdinalIgnoreCase);
        var gaming = report.WmiClasses.FirstOrDefault(c => c.ClassName == "AcerGamingFunction");
        bool hasGaming = gaming?.Present == true;
        bool hasAas = report.AcerServices.Any(s => s.ServiceName == "AASSvc" && s.Status == "Running");

        void Add(string feature, string status, string confidence, string backend, string? svc, bool writable, string notes)
        {
            report.Capabilities.Add(new CapabilityResolutionInfo
            {
                Feature = feature,
                Status = status,
                Confidence = confidence,
                Backend = backend,
                RequiredService = svc,
                Writable = writable,
                Notes = notes
            });
        }

        if (!isAcer)
        {
            Add("All", "Unsupported", "High", "none", null, false, "Non-Acer manufacturer");
            return;
        }

        bool hasRgbMethods = hasGaming && gaming!.Methods.Contains("SetGamingKBBacklight") && gaming.Methods.Contains("SetGamingRgbKb");
        Add("Rgb",
            hasRgbMethods ? "Supported" : (report.HidLightingEndpoints.Count > 0 ? "Supported" : "Unknown"),
            hasRgbMethods ? "Medium" : "Low",
            hasRgbMethods ? "acer-wmi-rgb" : "usb-hid-rgb",
            null,
            hasRgbMethods,
            hasRgbMethods ? "AcerGamingFunction RGB methods present" : "WMI RGB methods absent");

        bool hasLogoMethods = hasGaming && gaming!.Methods.Contains("SetGamingLEDColor") && gaming.Methods.Contains("SetGamingLEDBehavior");
        bool modelSupportsEcLogo = report.System.NormalizedModel is "PHN18-71" or "PHN16-72" or "PT14-52T";
        Add("ChassisLogo",
            hasLogoMethods && modelSupportsEcLogo ? "Supported" : (hasLogoMethods ? "NotYetVerified" : "Unsupported"),
            modelSupportsEcLogo ? "Medium" : "Low",
            hasLogoMethods ? "acer-wmi-eclogo" : "none",
            null,
            hasLogoMethods && modelSupportsEcLogo,
            modelSupportsEcLogo ? "eclogo model + WMI methods present" : "Model not flagged for eclogo");

        bool hasFanMethods = hasGaming && gaming!.Methods.Contains("SetGamingFanBehavior") && gaming.Methods.Contains("SetGamingFanSpeed");
        Add("FanControl",
            hasFanMethods ? "Supported" : (hasAas ? "Supported" : "Unknown"),
            hasFanMethods ? "Medium" : "Low",
            hasAas ? "acer-agent-fans" : "acer-wmi-fans",
            hasAas ? "AASSvc" : null,
            hasFanMethods,
            hasFanMethods ? "WMI fan methods present" : "Check AASSvc");

        bool hasBat = report.WmiClasses.Any(c => c.ClassName == "BatteryControl" && c.Present);
        Add("BatteryLimit",
            hasBat ? "Supported" : "Unknown",
            hasBat ? "Medium" : "None",
            hasBat ? "battery-control" : "none",
            null,
            hasBat,
            hasBat ? "BatteryControl WMI class present" : "BatteryControl WMI class absent");
    }

    public static string RenderMarkdown(DiagnosticReport r)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"# PredatorControl Diagnostic Summary ({r.BackendVersion})");
        sb.AppendLine($"- **Timestamp (UTC)**: {r.TimestampUtc}");
        sb.AppendLine($"- **Mode**: {r.Mode}");
        sb.AppendLine($"- **System**: {r.System.Manufacturer} / {r.System.Model} (Normalized: `{r.System.NormalizedModel}`, Family: {r.System.Family})");
        sb.AppendLine($"- **Board / BIOS / EC**: {r.System.BaseBoardProduct} / {r.System.BiosVersion} / EC {r.System.EcVersion}");
        sb.AppendLine($"- **OS**: {r.System.WindowsVersion}");
        sb.AppendLine();
        sb.AppendLine("## Acer Services");
        foreach (var s in r.AcerServices)
            sb.AppendLine($"- `{s.ServiceName}`: {s.Status} ({s.StartType}) | `{s.ExecutablePath}` | SHA-256 `{s.Sha256}`");
        sb.AppendLine();
        sb.AppendLine("## WMI Classes (`root\\WMI`)");
        foreach (var w in r.WmiClasses)
            sb.AppendLine($"- `{w.ClassName}`: {(w.Present ? $"Present ({w.Methods.Count} methods)" : "Absent")}");
        sb.AppendLine();
        sb.AppendLine("## HID Lighting Endpoints");
        if (r.HidLightingEndpoints.Count == 0) sb.AppendLine("- None detected");
        foreach (var h in r.HidLightingEndpoints)
            sb.AppendLine($"- `{h.VendorId}&{h.ProductId}` ({h.Status}): {h.Name}");
        sb.AppendLine();
        sb.AppendLine("## Capability Resolution");
        foreach (var c in r.Capabilities)
            sb.AppendLine($"- **{c.Feature}**: `{c.Status}` (Confidence: {c.Confidence}, Backend: `{c.Backend}`, Writable: {c.Writable}) — {c.Notes}");
        sb.AppendLine();
        sb.AppendLine("## SMBIOS Type 172 & Dynamic Lighting");
        sb.AppendLine($"- **SMBIOS Type 172 Version**: {r.SmbiosType172Version ?? "Not Present"}");
        sb.AppendLine($"- **Windows Dynamic Lighting**: {(r.WindowsDynamicLightingEnabled ? "Enabled (Conflict)" : "Disabled")}");
        foreach (var kv in r.SmbiosType172Features)
            sb.AppendLine($"  - `{kv.Key}`: `{kv.Value}`");
        return Redactor.Sanitize(sb.ToString());
    }

    private static void CollectSmbiosType172(DiagnosticReport report)
    {
        try
        {
            using var searcher = new ManagementObjectSearcher(@"root\WMI", "SELECT SMBiosData FROM MSSmBios_RawSMBiosTables");
            foreach (ManagementObject obj in searcher.Get())
            {
                if (obj["SMBiosData"] is not byte[] raw || raw.Length < 6) continue;
                int i = 0;
                while (i + 4 <= raw.Length)
                {
                    byte type = raw[i];
                    byte len = raw[i + 1];
                    if (len < 4 || i + len > raw.Length) break;
                    if (type == 172 && len >= 6)
                    {
                        report.SmbiosType172Version = $"{raw[i + 4]}.{raw[i + 5]}";
                        for (int off = 6; off + 2 < len; off += 3)
                        {
                            byte fid = raw[i + off];
                            ushort val = (ushort)(raw[i + off + 1] | (raw[i + off + 2] << 8));
                            string label = fid switch
                            {
                                0x08 => "0x08 (KeyBoardArea)",
                                0x0A => "0x0A (KeyBoardColor)",
                                0x0E => "0x0E (AC_Support/PD)",
                                0x17 => "0x17 (Keyboard_Type)",
                                _ => $"0x{fid:X2}"
                            };
                            report.SmbiosType172Features[label] = $"0x{val:X4} ({val})";
                        }
                        return;
                    }
                    int next = i + len;
                    while (next + 1 < raw.Length && !(raw[next] == 0 && raw[next + 1] == 0)) next++;
                    i = next + 2;
                }
            }
        }
        catch (Exception ex) { report.Logs.Add($"SMBIOS Type 172 note: {Redactor.Sanitize(ex.Message)}"); }
    }

    private static void CollectWindowsDynamicLighting(DiagnosticReport report)
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Lighting\Providers", false);
            if (key != null)
            {
                if (key.GetValue("AmbientLightingEnabled") is int v && v == 1) { report.WindowsDynamicLightingEnabled = true; return; }
                foreach (string sub in key.GetSubKeyNames())
                {
                    using var c = key.OpenSubKey(sub, false);
                    if (c?.GetValue("AmbientLightingEnabled") is int cv && cv == 1) { report.WindowsDynamicLightingEnabled = true; return; }
                }
            }
        }
        catch { }
    }

    private static void CollectFeatureRegistrySnapshot(DiagnosticReport report)
    {
        foreach (var cap in report.Capabilities)
            report.FeatureRegistrySnapshot.Add($"{cap.Feature}: {cap.Status} ({cap.Backend}, Writable={cap.Writable})");
    }
}
