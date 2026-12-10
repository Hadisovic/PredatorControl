using System.Management;
using Microsoft.Win32;

namespace PredatorControlApp;

internal static class DeviceDetector
{
    private const string BiosRegistryPath = @"HARDWARE\DESCRIPTION\System\BIOS";

    // Each optional SMBIOS class fails independently. No identity defaults to Acer.
    internal static DeviceIdentity Read()
    {
        var cs = ReadClass("Win32_ComputerSystem", "Manufacturer, Model, SystemFamily, SystemSKUNumber");
        var product = ReadClass("Win32_ComputerSystemProduct", "Name, Version, Vendor, SKUNumber, IdentifyingNumber");
        var bios = ReadClass("Win32_BIOS", "SerialNumber, SMBIOSBIOSVersion, ReleaseDate");
        var board = ReadClass("Win32_BaseBoard", "Manufacturer, Product, Version");
        var chassis = ReadClass("Win32_SystemEnclosure", "ChassisTypes");
        var cpu = ReadClass("Win32_Processor", "Name");
        string Get(Dictionary<string, object?> row, string field) => DeviceIdentity.Clean(row.GetValueOrDefault(field));

        string manufacturer = Get(cs, "Manufacturer");
        string model = Get(cs, "Model");
        string systemFamily = Get(cs, "SystemFamily");
        string biosVersion = Get(bios, "SMBIOSBIOSVersion");
        string boardManufacturer = Get(board, "Manufacturer");
        string boardProduct = Get(board, "Product");

        if (manufacturer.Length == 0 || model.Length == 0 || systemFamily.Length == 0 ||
            biosVersion.Length == 0 || boardManufacturer.Length == 0 || boardProduct.Length == 0)
        {
            using var regKey = OpenBiosRegistryKey();
            if (regKey != null)
            {
                if (manufacturer.Length == 0) manufacturer = ReadRegistryBiosValue(regKey, "SystemManufacturer");
                if (model.Length == 0) model = ReadRegistryBiosValue(regKey, "SystemProductName");
                if (systemFamily.Length == 0) systemFamily = ReadRegistryBiosValue(regKey, "SystemFamily");
                if (boardManufacturer.Length == 0) boardManufacturer = ReadRegistryBiosValue(regKey, "BaseBoardManufacturer");
                if (boardProduct.Length == 0) boardProduct = ReadRegistryBiosValue(regKey, "BaseBoardProduct");
                if (biosVersion.Length == 0) biosVersion = ReadRegistryBiosValue(regKey, "BIOSVersion");
            }
        }

        return new()
        {
            Manufacturer = manufacturer, Model = model,
            ProductName = Get(product, "Name"), ProductVersion = Get(product, "Version"),
            ProductVendor = Get(product, "Vendor"), SystemFamily = systemFamily,
            Sku = Get(cs, "SystemSKUNumber") is { Length: > 0 } sku ? sku : Get(product, "SKUNumber"),
            SerialNumber = Get(bios, "SerialNumber") is { Length: > 0 } s ? s : Get(product, "IdentifyingNumber"),
            BiosVersion = biosVersion, BiosReleaseDate = Get(bios, "ReleaseDate"),
            BoardManufacturer = boardManufacturer, BoardProduct = boardProduct, BoardVersion = Get(board, "Version"),
            CpuName = Get(cpu, "Name"), GpuNames = ReadGpuNames(),
            ChassisTypes = chassis.GetValueOrDefault("ChassisTypes") is ushort[] types ? Array.AsReadOnly(types) : Array.Empty<ushort>()
        };
    }

    private static RegistryKey? OpenBiosRegistryKey()
    {
        try { return Registry.LocalMachine.OpenSubKey(BiosRegistryPath, writable: false); }
        catch { return null; }
    }

    private static string ReadRegistryBiosValue(RegistryKey key, string name)
    {
        try
        {
            object? value = key.GetValue(name);
            return value is string[] arr
                ? DeviceIdentity.Clean(string.Join(" ", arr))
                : DeviceIdentity.Clean(value);
        }
        catch { return ""; }
    }

    private static IReadOnlyList<string> ReadGpuNames()
    {
        try
        {
            using var searcher = new ManagementObjectSearcher(new ManagementScope(@"root\CIMV2"),
                new ObjectQuery("SELECT Name FROM Win32_VideoController"),
                new System.Management.EnumerationOptions { Timeout = TimeSpan.FromSeconds(5) });
            using var rows = searcher.Get();
            var names = new List<string>();
            foreach (ManagementBaseObject row in rows)
                using (row)
                    if (DeviceIdentity.Clean(row["Name"]) is { Length: > 0 } name) names.Add(name);
            return Array.AsReadOnly(names.Distinct(StringComparer.OrdinalIgnoreCase).ToArray());
        }
        catch { return Array.Empty<string>(); }
    }

    private static Dictionary<string, object?> ReadClass(string name, string columns)
    {
        var row = new Dictionary<string, object?>();
        try
        {
            using var searcher = new ManagementObjectSearcher(new ManagementScope(@"root\CIMV2"), new ObjectQuery($"SELECT {columns} FROM {name}"),
                new System.Management.EnumerationOptions { Timeout = TimeSpan.FromSeconds(5) });
            using var results = searcher.Get();
            using var iterator = results.GetEnumerator();
            if (iterator.MoveNext())
            using (var item = iterator.Current)
                foreach (PropertyData property in item.Properties) row[property.Name] = property.Value;
        }
        catch { /* Partial identity is expected on malformed/missing SMBIOS. */ }
        return row;
    }
}
