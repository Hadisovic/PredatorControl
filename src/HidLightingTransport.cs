using System.Runtime.InteropServices;
using System.Security.Principal;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;

namespace PredatorControlApp;

public enum HidLightingKind { UsbHid, EcHid }

public sealed record HidLightingEndpoint(
    string DevicePath,
    ushort VendorId,
    ushort ProductId,
    ushort UsagePage,
    HidLightingKind Kind,
    string ControllerName);

public interface IHidDeviceTransport
{
    IReadOnlyList<HidLightingEndpoint> EnumerateLightingDevices();
    bool SetFeature(string devicePath, byte[] report);
    bool GetFeature(string devicePath, byte[] report);
    bool WriteOutputReport(string devicePath, byte[] report);
}

public static class WindowsDynamicLightingDetector
{
    private const string ProvidersSubKey = @"Software\Microsoft\Lighting\Providers";

    public static bool IsEnabled()
    {
        try
        {
            using var currentIdentity = WindowsIdentity.GetCurrent();
            string? sid = currentIdentity?.User?.Value;
            if (!string.IsNullOrWhiteSpace(sid))
            {
                using var userProviders = Registry.Users.OpenSubKey($@"{sid}\{ProvidersSubKey}", writable: false);
                if (HasAmbientLightingEnabled(userProviders)) return true;
            }
            using var hkcuProviders = Registry.CurrentUser.OpenSubKey(ProvidersSubKey, writable: false);
            return HasAmbientLightingEnabled(hkcuProviders);
        }
        catch
        {
            return false;
        }
    }

    private static bool HasAmbientLightingEnabled(RegistryKey? key)
    {
        if (key == null) return false;
        if (key.GetValue("AmbientLightingEnabled") is int rootVal && rootVal == 1) return true;
        foreach (string sub in key.GetSubKeyNames())
        {
            try
            {
                using var child = key.OpenSubKey(sub, writable: false);
                if (child?.GetValue("AmbientLightingEnabled") is int childVal && childVal == 1)
                    return true;
            }
            catch { }
        }
        return false;
    }
}

internal sealed class WindowsHidDeviceTransport : IHidDeviceTransport
{
    private const uint DIGCF_PRESENT = 0x00000002;
    private const uint DIGCF_DEVICEINTERFACE = 0x00000010;
    private const uint GENERIC_READ = 0x80000000;
    private const uint GENERIC_WRITE = 0x40000000;
    private const uint FILE_SHARE_READ = 0x00000001;
    private const uint FILE_SHARE_WRITE = 0x00000002;
    private const uint OPEN_EXISTING = 3;

    [StructLayout(LayoutKind.Sequential)]
    private struct SP_DEVICE_INTERFACE_DATA
    {
        public int cbSize;
        public Guid InterfaceClassGuid;
        public int Flags;
        public IntPtr Reserved;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct HIDD_ATTRIBUTES
    {
        public int Size;
        public ushort VendorID;
        public ushort ProductID;
        public ushort VersionNumber;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct HIDP_CAPS
    {
        public ushort Usage;
        public ushort UsagePage;
        public ushort InputReportByteLength;
        public ushort OutputReportByteLength;
        public ushort FeatureReportByteLength;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 17)]
        public ushort[] Reserved;
        public ushort NumberLinkCollectionNodes;
        public ushort NumberInputButtonCaps;
        public ushort NumberInputValueCaps;
        public ushort NumberInputDataIndices;
        public ushort NumberOutputButtonCaps;
        public ushort NumberOutputValueCaps;
        public ushort NumberOutputDataIndices;
        public ushort NumberFeatureButtonCaps;
        public ushort NumberFeatureValueCaps;
        public ushort NumberFeatureDataIndices;
    }

    [DllImport("hid.dll", SetLastError = true)]
    private static extern void HidD_GetHidGuid(out Guid hidGuid);

    [DllImport("hid.dll", SetLastError = true)]
    private static extern bool HidD_GetAttributes(SafeFileHandle hidDeviceObject, ref HIDD_ATTRIBUTES attributes);

    [DllImport("hid.dll", SetLastError = true)]
    private static extern bool HidD_GetPreparsedData(SafeFileHandle hidDeviceObject, out IntPtr preparsedData);

    [DllImport("hid.dll", SetLastError = true)]
    private static extern bool HidD_FreePreparsedData(IntPtr preparsedData);

    [DllImport("hid.dll", SetLastError = true)]
    private static extern int HidP_GetCaps(IntPtr preparsedData, out HIDP_CAPS capabilities);

    [DllImport("hid.dll", SetLastError = true)]
    private static extern bool HidD_SetFeature(SafeFileHandle hidDeviceObject, byte[] reportBuffer, int reportBufferLength);

    [DllImport("hid.dll", SetLastError = true)]
    private static extern bool HidD_GetFeature(SafeFileHandle hidDeviceObject, [Out] byte[] reportBuffer, int reportBufferLength);

    [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr SetupDiGetClassDevsW(ref Guid classGuid, string? enumerator, IntPtr hwndParent, uint flags);

    [DllImport("setupapi.dll", SetLastError = true)]
    private static extern bool SetupDiEnumDeviceInterfaces(IntPtr deviceInfoSet, IntPtr deviceInfoData, ref Guid interfaceClassGuid, uint memberIndex, ref SP_DEVICE_INTERFACE_DATA deviceInterfaceData);

    [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool SetupDiGetDeviceInterfaceDetailW(IntPtr deviceInfoSet, ref SP_DEVICE_INTERFACE_DATA deviceInterfaceData, IntPtr deviceInterfaceDetailData, uint deviceInterfaceDetailDataSize, out uint requiredSize, IntPtr deviceInfoData);

    [DllImport("setupapi.dll", SetLastError = true)]
    private static extern bool SetupDiDestroyDeviceInfoList(IntPtr deviceInfoSet);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFileW(string lpFileName, uint dwDesiredAccess, uint dwShareMode, IntPtr lpSecurityAttributes, uint dwCreationDisposition, uint dwFlagsAndAttributes, IntPtr hTemplateFile);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool WriteFile(SafeFileHandle hFile, byte[] lpBuffer, uint nNumberOfBytesToWrite, out uint lpNumberOfBytesWritten, IntPtr lpOverlapped);

    public IReadOnlyList<HidLightingEndpoint> EnumerateLightingDevices()
    {
        var results = new List<HidLightingEndpoint>();
        HidD_GetHidGuid(out Guid hidGuid);
        IntPtr infoSet = SetupDiGetClassDevsW(ref hidGuid, null, IntPtr.Zero, DIGCF_PRESENT | DIGCF_DEVICEINTERFACE);
        if (infoSet == IntPtr.Zero || infoSet == new IntPtr(-1)) return results;

        try
        {
            var iface = new SP_DEVICE_INTERFACE_DATA { cbSize = Marshal.SizeOf<SP_DEVICE_INTERFACE_DATA>() };
            for (uint index = 0; SetupDiEnumDeviceInterfaces(infoSet, IntPtr.Zero, ref hidGuid, index, ref iface); index++)
            {
                SetupDiGetDeviceInterfaceDetailW(infoSet, ref iface, IntPtr.Zero, 0, out uint requiredSize, IntPtr.Zero);
                if (requiredSize < 8) continue;

                IntPtr detail = Marshal.AllocHGlobal((int)requiredSize);
                try
                {
                    Marshal.WriteInt32(detail, IntPtr.Size == 8 ? 8 : 6);
                    if (!SetupDiGetDeviceInterfaceDetailW(infoSet, ref iface, detail, requiredSize, out _, IntPtr.Zero))
                        continue;

                    string? path = Marshal.PtrToStringUni(detail + 4);
                    if (string.IsNullOrWhiteSpace(path)) continue;

                    using var handle = CreateFileW(path, 0, FILE_SHARE_READ | FILE_SHARE_WRITE, IntPtr.Zero, OPEN_EXISTING, 0, IntPtr.Zero);
                    if (handle.IsInvalid) continue;

                    var attrs = new HIDD_ATTRIBUTES { Size = Marshal.SizeOf<HIDD_ATTRIBUTES>() };
                    if (!HidD_GetAttributes(handle, ref attrs)) continue;

                    ushort usagePage = 0;
                    if (HidD_GetPreparsedData(handle, out IntPtr preparsed))
                    {
                        try
                        {
                            if (HidP_GetCaps(preparsed, out var caps) > 0)
                                usagePage = caps.UsagePage;
                        }
                        finally { HidD_FreePreparsedData(preparsed); }
                    }

                    if (HidLightingProtocol.TryIdentifyEndpoint(path, attrs.VendorID, attrs.ProductID, usagePage, out var endpoint))
                        results.Add(endpoint);
                }
                finally { Marshal.FreeHGlobal(detail); }
            }
        }
        finally { SetupDiDestroyDeviceInfoList(infoSet); }

        return results;
    }

    public bool SetFeature(string devicePath, byte[] report)
    {
        using var handle = CreateFileW(devicePath, GENERIC_READ | GENERIC_WRITE, FILE_SHARE_READ | FILE_SHARE_WRITE, IntPtr.Zero, OPEN_EXISTING, 0, IntPtr.Zero);
        return !handle.IsInvalid && HidD_SetFeature(handle, report, report.Length);
    }

    public bool GetFeature(string devicePath, byte[] report)
    {
        using var handle = CreateFileW(devicePath, GENERIC_READ | GENERIC_WRITE, FILE_SHARE_READ | FILE_SHARE_WRITE, IntPtr.Zero, OPEN_EXISTING, 0, IntPtr.Zero);
        return !handle.IsInvalid && HidD_GetFeature(handle, report, report.Length);
    }

    public bool WriteOutputReport(string devicePath, byte[] report)
    {
        using var handle = CreateFileW(devicePath, GENERIC_READ | GENERIC_WRITE, FILE_SHARE_READ | FILE_SHARE_WRITE, IntPtr.Zero, OPEN_EXISTING, 0, IntPtr.Zero);
        return !handle.IsInvalid && WriteFile(handle, report, (uint)report.Length, out uint written, IntPtr.Zero) && written == report.Length;
    }
}

public static class HidLightingProtocol
{
    public const int StandardFeatureReportSize = 9;
    public const int PerKeyOutputReportSize = 65;

    public static bool TryIdentifyEndpoint(string devicePath, ushort vid, ushort pid, ushort usagePage, out HidLightingEndpoint endpoint)
    {
        if (vid == 0x04F2 && usagePage == 0xFF02 && pid is 0x0117 or 0x0119 or 0x011A)
        {
            endpoint = new(devicePath, vid, pid, usagePage, HidLightingKind.UsbHid, "AcerUSBController");
            return true;
        }
        if (vid == 0x05AF && usagePage == 0xFF02 && IsSunrexPid(pid))
        {
            endpoint = new(devicePath, vid, pid, usagePage, HidLightingKind.UsbHid, "SunrexUSBKeyboard");
            return true;
        }
        if (vid == 0x0D62 && usagePage == 0xFF01 && pid is 0xBA51 or 0xA00A or 0xA01A or 0xA20A or 0xA21A or 0xA54A or 0xA55A or 0xA56A)
        {
            endpoint = new(devicePath, vid, pid, usagePage, HidLightingKind.UsbHid, "DarfonUSBController");
            return true;
        }
        if (vid == 0x04F2 && usagePage == 0xFF00)
        {
            endpoint = new(devicePath, vid, pid, usagePage, HidLightingKind.EcHid, "AcerECHID");
            return true;
        }
        endpoint = null!;
        return false;
    }

    private static bool IsSunrexPid(ushort pid)
    {
        ushort lowNibble = (ushort)(pid & 0x000F);
        ushort prefix = (ushort)(pid & 0xFFF0);
        return lowNibble is >= 0xA and <= 0xE && prefix is 0x7660 or 0x6660 or 0x8660 or 0x6670 or 0x8670 or 0x7670 or 0x6680 or 0x8680;
    }

    public static byte[] BuildStandardFeatureReport(byte b1, byte b2 = 0, byte b3 = 0, byte b4 = 0, byte b5 = 0, byte b6 = 0, byte b7 = 0)
    {
        var buf = new byte[StandardFeatureReportSize];
        buf[0] = 0x00;
        buf[1] = b1;
        buf[2] = b2;
        buf[3] = b3;
        buf[4] = b4;
        buf[5] = b5;
        buf[6] = b6;
        buf[7] = b7;
        int sum = b1 + b2 + b3 + b4 + b5 + b6 + b7;
        buf[8] = (byte)((~sum) & 0xFF);
        return buf;
    }

    public static byte[] BuildEcHidDiscoveryReport(byte deviceCategoryId)
    {
        var buf = new byte[64];
        buf[0] = 0xA2;
        buf[1] = deviceCategoryId;
        return buf;
    }

    public static byte[] BuildEcHidControlReport(byte deviceCategoryId, byte mode, byte brightness, byte speed, byte direction, byte r, byte g, byte b, ushort ledMask)
    {
        var buf = new byte[12];
        buf[0] = 0xA4;
        buf[1] = deviceCategoryId;
        buf[2] = mode;
        buf[3] = brightness;
        buf[4] = speed;
        buf[5] = direction;
        buf[6] = r;
        buf[7] = g;
        buf[8] = b;
        buf[9] = (byte)(ledMask & 0xFF);
        buf[10] = (byte)((ledMask >> 8) & 0xFF);
        return buf;
    }

    public static bool SendUsbHidEffect(IHidDeviceTransport transport, string devicePath, byte mode, byte r, byte g, byte b, byte brightness, byte speed, byte direction, bool skipDelays = false)
    {
        if (!HardwareWriteGate.InScope(HardwareFeature.Rgb, "usb-hid-rgb") &&
            !HardwareWriteGate.InScope(HardwareFeature.Lightbar, "usb-hid-lightbar"))
            return false;

        byte[] init = BuildStandardFeatureReport(0xB1);
        if (!transport.SetFeature(devicePath, init)) return false;
        if (!skipDelays) Thread.Sleep(15);

        byte[] color = BuildStandardFeatureReport(0x14, 0x00, r, g, b);
        if (!transport.SetFeature(devicePath, color)) return false;
        if (!skipDelays) Thread.Sleep(15);

        byte invSpeed = (byte)Math.Clamp(10 - speed, 1, 9);
        byte[] effect = mode == 0 && brightness == 0
            ? BuildStandardFeatureReport(0x08, 0x02, 0x01, 0x01, 0x00, 0x01, 0x00)
            : BuildStandardFeatureReport(0x08, 0x02, mode, invSpeed, brightness, (byte)(direction + 1), 0x01);
        if (!transport.SetFeature(devicePath, effect)) return false;
        if (!skipDelays) Thread.Sleep(15);
        return true;
    }

    public static bool SendUsbHidPerKeyFrame(IHidDeviceTransport transport, string devicePath, ReadOnlySpan<byte> rgb512, byte brightness, bool skipDelays = false)
    {
        if (rgb512.Length != 512 || !HardwareWriteGate.InScope(HardwareFeature.Rgb, "usb-hid-rgb"))
            return false;

        byte[] start = BuildStandardFeatureReport(0x12, 0x00, 0x00, 0x08, 0x00, 0x00, 0x00);
        if (!transport.SetFeature(devicePath, start)) return false;
        if (!skipDelays) Thread.Sleep(20);

        for (int chunk = 0; chunk < 8; chunk++)
        {
            var packet = new byte[PerKeyOutputReportSize];
            packet[0] = 0x00;
            rgb512.Slice(chunk * 64, 64).CopyTo(packet.AsSpan(1));
            if (!transport.WriteOutputReport(devicePath, packet)) return false;
            if (!skipDelays) Thread.Sleep(2);
        }

        if (!skipDelays) Thread.Sleep(20);
        byte[] commit = BuildStandardFeatureReport(0x08, 0x02, 0x00, 0x01, brightness, 0x01, 0x01);
        return transport.SetFeature(devicePath, commit);
    }

    public static byte? ReadUsbHidBrightness(IHidDeviceTransport transport, string devicePath, bool skipDelays = false)
    {
        byte[] query = BuildStandardFeatureReport(0x88);
        if (!transport.SetFeature(devicePath, query)) return null;
        if (!skipDelays) Thread.Sleep(20);
        var reply = new byte[8];
        if (!transport.GetFeature(devicePath, reply)) return null;
        return reply[7] <= 100 ? reply[7] : null;
    }
}
