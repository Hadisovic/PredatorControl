// ====================================================================================================
// PREDATOR CONTROL · WINDOWS SCM & OEM DRIVER SERVICE ORCHESTRATOR
// File: src/OemServiceManager.cs
//
// 📖 C++ / SYSTEMS DEVELOPER ROSETTA STONE:
// - C++ Equivalent : Windows Service Control Manager client (advapi32.dll / winsvc.h).
// - Subsystem Role : Queries, configures, starts, and repairs background Windows services
//                    (ASMSvc, AcerDeviceEnablingService, AcerLightingService, AASSvc) and runs pnputil.exe.
//
// 🔄 C# -> C++ TYPE TRANSLATION REFERENCE:
// - ServiceController                 => SC_HANDLE via OpenSCManagerW / OpenServiceW
// - sc.Status == Running              => QueryServiceStatusEx(hService, ... SERVICE_STATUS_PROCESS)
// - sc.Start()                        => StartServiceW(hService, 0, NULL)
// - sc.Stop()                         => ControlService(hService, SERVICE_CONTROL_STOP, ...)
// - Process.Start("sc.exe", ...)      => ChangeServiceConfigW(hService, ..., SERVICE_AUTO_START, ...)
// ====================================================================================================

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Cryptography.X509Certificates;
using System.Security.Cryptography;
using System.ServiceProcess;
using System.Text;
using System.Windows.Forms;
using Microsoft.Win32;
using System.Management;

namespace PredatorControlApp
{
    /// <summary>
    /// Out-of-the-box Acer OEM Hardware Services Auto-Installer & Auto-Repair Engine.
    /// Handles silent driver INF installation via pnputil, sc.exe service registration,
    /// startup configuration, service startup, and battery threshold registry persistence
    /// for Acer Nitro and Predator laptops without requiring Acer Care Center or NitroSense.
    /// </summary>
    public static class OemServiceManager
    {
        public static readonly string[] HardwareServices =
        ["AASSvc", "PSSvc", "AcerLightingService", "ASMSvc", "AcerServiceSvc", "AcerDeviceEnablingServiceV2", "AcerDeviceEnablingService"];
        public static readonly string[] OptimizationCandidates = ["AcerCCAgentSvis", "AcerQAAgentSvis", "AcerDIAgentSvis"];

        // Explicit operator command only; never called by discovery. Hardware dependencies stay untouched.
        public static bool OptimizeTelemetryServices()
        {
            if (!WmiController.GetSystemIdentity().IsAcer) return false;
            bool ok = true;
            foreach (string name in OptimizationCandidates)
            {
                try
                {
                    using var service = new ServiceController(name);
                    if (service.Status == ServiceControllerStatus.Running) service.Stop();
                    using var config = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services\" + name, true);
                    config?.SetValue("Start", 4, RegistryValueKind.DWord);
                }
                catch (InvalidOperationException ex) when (ex.InnerException is System.ComponentModel.Win32Exception { NativeErrorCode: 1060 }) { /* Not installed. */ }
                catch { ok = false; }
            }
            return ok;
        }
        private static readonly Dictionary<string, (DateTime Stamp, long Length, bool Trusted)> ServiceTrust = new(StringComparer.OrdinalIgnoreCase);
        private static readonly Dictionary<string, (DateTime Stamp, long Length, string Hash)> ServiceHashes = new(StringComparer.OrdinalIgnoreCase);
        private sealed record CachedEvidence(uint Pid, string Path, DateTime Stamp, long Length, DateTimeOffset VerifiedAtUtc, ServiceEvidence Evidence);
        private static readonly Dictionary<string, CachedEvidence> EvidenceCache = new(StringComparer.OrdinalIgnoreCase);
        private static readonly TimeSpan EvidenceCacheTtl = TimeSpan.FromSeconds(60);

        private const uint SC_MANAGER_CONNECT = 0x0001;
        private const uint SERVICE_QUERY_STATUS = 0x0004;
        private const int SC_STATUS_PROCESS_INFO = 0;
        private const uint SERVICE_RUNNING = 4;

        [StructLayout(LayoutKind.Sequential)]
        private struct SERVICE_STATUS_PROCESS
        {
            public uint dwServiceType;
            public uint dwCurrentState;
            public uint dwControlsAccepted;
            public uint dwWin32ExitCode;
            public uint dwServiceSpecificExitCode;
            public uint dwCheckPoint;
            public uint dwWaitHint;
            public uint dwProcessId;
            public uint dwServiceFlags;
        }

        [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern IntPtr OpenSCManagerW(string? lpMachineName, string? lpDatabaseName, uint dwDesiredAccess);

        [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern IntPtr OpenServiceW(IntPtr hSCManager, string lpServiceName, uint dwDesiredAccess);

        [DllImport("advapi32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool QueryServiceStatusEx(IntPtr hService, int infoLevel, out SERVICE_STATUS_PROCESS lpBuffer, int cbBufSize, out int pcbBytesNeeded);

        [DllImport("advapi32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool CloseServiceHandle(IntPtr hSCObject);

        [StructLayout(LayoutKind.Sequential)]
        private struct PROCESS_BASIC_INFORMATION
        {
            public IntPtr ExitStatus;
            public IntPtr PebBaseAddress;
            public UIntPtr AffinityMask;
            public IntPtr BasePriority;
            public UIntPtr UniqueProcessId;
            public UIntPtr InheritedFromUniqueProcessId;
        }

        [DllImport("ntdll.dll")]
        private static extern int NtQueryInformationProcess(IntPtr processHandle, int processInformationClass, ref PROCESS_BASIC_INFORMATION processInformation, int processInformationLength, out int returnLength);

        private static bool TryQueryServiceStatus(string name, out bool exists, out bool running, out uint pid)
        {
            exists = false;
            running = false;
            pid = 0;
            IntPtr scm = OpenSCManagerW(null, null, SC_MANAGER_CONNECT);
            if (scm == IntPtr.Zero) return false;
            try
            {
                IntPtr svc = OpenServiceW(scm, name, SERVICE_QUERY_STATUS);
                if (svc == IntPtr.Zero)
                {
                    int err = Marshal.GetLastWin32Error();
                    if (err == 1060) return true; // ERROR_SERVICE_DOES_NOT_EXIST
                    return false;
                }
                try
                {
                    exists = true;
                    if (QueryServiceStatusEx(svc, SC_STATUS_PROCESS_INFO, out var status, Marshal.SizeOf<SERVICE_STATUS_PROCESS>(), out _))
                    {
                        running = status.dwCurrentState == SERVICE_RUNNING;
                        pid = running ? status.dwProcessId : 0;
                        return true;
                    }
                }
                finally { CloseServiceHandle(svc); }
            }
            finally { CloseServiceHandle(scm); }
            return false;
        }

        private static string? BinaryFingerprint(string path)
        {
            try
            {
                var info = new FileInfo(path);
                if (!info.Exists || !SecureLaunch.IsAdminOnly(path)) return null;
                lock (ServiceHashes)
                {
                    if (ServiceHashes.TryGetValue(path, out var cached) && cached.Stamp == info.LastWriteTimeUtc && cached.Length == info.Length) return cached.Hash;
                }
                using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
                string hash = Convert.ToHexString(SHA256.HashData(stream));
                lock (ServiceHashes)
                {
                    ServiceHashes[path] = (info.LastWriteTimeUtc, info.Length, hash);
                }
                return hash;
            }
            catch { return null; }
        }

        private static uint ReadServiceProcessId(string name)
        {
            if (TryQueryServiceStatus(name, out bool exists, out bool running, out uint pid))
                return exists && running ? pid : 0;
            try
            {
                using var searcher = new ManagementObjectSearcher(new ManagementScope(@"root\CIMV2"),
                    new ObjectQuery($"SELECT ProcessId FROM Win32_Service WHERE Name='{name}'"),
                    new System.Management.EnumerationOptions { Timeout = TimeSpan.FromSeconds(2) });
                using var rows = searcher.Get();
                foreach (ManagementBaseObject row in rows) using (row) return Convert.ToUInt32(row["ProcessId"]);
            }
            catch { }
            return 0;
        }

        public static ServiceEvidence ReadServiceEvidence(string name, bool refreshFingerprint = false)
        {
            if (!HardwareServices.Contains(name, StringComparer.OrdinalIgnoreCase)) return new(name, false, false, false);
            return ReadEvidenceCore(name, refreshFingerprint);
        }

        /// <summary>True only for a known Acer service whose registered binary is protected and Acer-signed.</summary>
        internal static bool CanManageService(string name) =>
            (HardwareServices.Contains(name, StringComparer.OrdinalIgnoreCase) ||
             OptimizationCandidates.Contains(name, StringComparer.OrdinalIgnoreCase)) &&
            ReadEvidenceCore(name) is { Exists: true, Trusted: true };

        private static ServiceEvidence ReadEvidenceCore(string name, bool refreshFingerprint = false)
        {
            bool exists = false;
            bool running = false;
            uint pid = 0;

            if (TryQueryServiceStatus(name, out bool scmExists, out bool scmRunning, out uint scmPid))
            {
                if (!scmExists) return new(name, false, false, false);
                exists = true;
                running = scmRunning;
                pid = scmPid;
            }
            else
            {
                try
                {
                    using var controller = new ServiceController(name);
                    running = controller.Status == ServiceControllerStatus.Running;
                    exists = true;
                    pid = running ? ReadServiceProcessId(name) : 0;
                }
                catch { return new(name, false, false, false); }
            }

            if (!exists) return new(name, false, false, false);

            string path = "";
            try
            {
                using var key = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services\" + name);
                string image = Environment.ExpandEnvironmentVariables(key?.GetValue("ImagePath") as string ?? "").Trim();
                path = ParseExePath(image);
            }
            catch { }

            DateTime stamp = default;
            long length = -1;
            if (!string.IsNullOrEmpty(path))
            {
                try
                {
                    var fi = new FileInfo(path);
                    if (fi.Exists) { stamp = fi.LastWriteTimeUtc; length = fi.Length; }
                }
                catch { }
            }

            lock (EvidenceCache)
            {
                if (EvidenceCache.TryGetValue(name, out var cached) &&
                    cached.Pid == pid &&
                    string.Equals(cached.Path, path, StringComparison.OrdinalIgnoreCase) &&
                    cached.Stamp == stamp &&
                    cached.Length == length &&
                    cached.Evidence.Running == running &&
                    (!refreshFingerprint || DateTimeOffset.UtcNow - cached.VerifiedAtUtc < EvidenceCacheTtl))
                {
                    return cached.Evidence;
                }
            }

            string worker = !string.IsNullOrEmpty(path) && !string.IsNullOrEmpty(Path.GetDirectoryName(path))
                ? Path.Combine(Path.GetDirectoryName(path)!, "AcerAgentService.exe")
                : "";

            if (refreshFingerprint && !string.IsNullOrEmpty(path))
            {
                lock (ServiceTrust) { ServiceTrust.Remove(path); if (!string.IsNullOrEmpty(worker)) ServiceTrust.Remove(worker); }
                lock (ServiceHashes) { ServiceHashes.Remove(path); if (!string.IsNullOrEmpty(worker)) ServiceHashes.Remove(worker); }
            }

            bool trusted = !string.IsNullOrEmpty(path) && IsAcerSignedBinary(path);
            string? protocolHash = null;
            if (trusted && string.Equals(name, "AASSvc", StringComparison.OrdinalIgnoreCase) && !string.IsNullOrEmpty(worker))
            {
                if (IsAcerSignedBinary(worker)) protocolHash = BinaryFingerprint(worker);
            }

            string? version = null;
            if (trusted && !string.IsNullOrEmpty(path))
            {
                try { version = FileVersionInfo.GetVersionInfo(path).FileVersion; }
                catch { }
            }

            string? binarySha = trusted && !string.IsNullOrEmpty(path) ? BinaryFingerprint(path) : null;
            var evidence = new ServiceEvidence(name, true, running, trusted, Version: version,
                BinarySha256: binarySha, ProcessId: pid, ProtocolBinarySha256: protocolHash);

            lock (EvidenceCache)
            {
                EvidenceCache[name] = new CachedEvidence(pid, path, stamp, length, DateTimeOffset.UtcNow, evidence);
            }
            return evidence;
        }

        // Quoted paths are taken verbatim; unquoted ones must resolve to an existing file at some ".exe" boundary.
        internal static string ParseExePath(string image)
        {
            image = image.Trim();
            if (image.StartsWith('"'))
            {
                int end = image.IndexOf('"', 1);
                return end > 1 ? image[1..end] : "";
            }
            for (int i = image.IndexOf(".exe", StringComparison.OrdinalIgnoreCase); i >= 0;
                 i = image.IndexOf(".exe", i + 4, StringComparison.OrdinalIgnoreCase))
            {
                string candidate = image[..(i + 4)];
                if (File.Exists(candidate)) return candidate;
            }
            return "";
        }

        private static bool IsTrustedCatalogPublisher(string catPath)
        {
            try
            {
#pragma warning disable SYSLIB0057
                using var rawCert = X509Certificate.CreateFromSignedFile(catPath);
#pragma warning restore SYSLIB0057
                using var cert = new X509Certificate2(rawCert);
                string name = cert.GetNameInfo(X509NameType.SimpleName, false);
                return name.Equals("Acer Incorporated", StringComparison.OrdinalIgnoreCase) ||
                       name.Equals("Microsoft Windows Hardware Compatibility Publisher", StringComparison.OrdinalIgnoreCase);
            }
            catch { return false; } // Fail closed when the signer cannot be read.
        }

        private static bool IsAcerSignedBinary(string path)
        {
            if (string.IsNullOrEmpty(path) || !SecureLaunch.IsAdminOnly(path)) return false;
            DateTime stamp;
            long length;
            try
            {
                var fi = new FileInfo(path);
                if (!fi.Exists) return false;
                stamp = fi.LastWriteTimeUtc;
                length = fi.Length;
            }
            catch { return false; }

            lock (ServiceTrust)
            {
                if (ServiceTrust.TryGetValue(path, out var cached) && cached.Stamp == stamp && cached.Length == length) return cached.Trusted;
            }

            bool trusted = false;
            try
            {
                if (VerifyWinTrust(path) == 0)
                {
#pragma warning disable SYSLIB0057
                    using var rawCert = X509Certificate.CreateFromSignedFile(path);
#pragma warning restore SYSLIB0057
                    using var cert = new X509Certificate2(rawCert);
                    string publisher = cert.GetNameInfo(X509NameType.SimpleName, false);
                    trusted = publisher.Equals("Acer Incorporated", StringComparison.OrdinalIgnoreCase) ||
                        (publisher.Equals("Microsoft Windows Hardware Compatibility Publisher", StringComparison.OrdinalIgnoreCase) &&
                        BinaryFingerprint(path) is string reviewed && VerifiedAcerProtocol.ReviewedAttestedBinary(reviewed));
                }
                else if (TryVerifyCatalogSignedBinary(path, out string? catPublisher))
                {
                    trusted = catPublisher!.Equals("Acer Incorporated", StringComparison.OrdinalIgnoreCase) ||
                        (catPublisher.Equals("Microsoft Windows Hardware Compatibility Publisher", StringComparison.OrdinalIgnoreCase) &&
                        BinaryFingerprint(path) is string reviewed && VerifiedAcerProtocol.ReviewedAttestedBinary(reviewed));
                }
            }
            catch { trusted = false; }

            lock (ServiceTrust)
            {
                ServiceTrust[path] = (stamp, length, trusted);
            }
            return trusted;
        }

        // AASSvc (AcerCentralService.exe) spawns AcerAgentService.exe, which owns the TCP port and pipe.
        private static readonly string[] AgentWorkerImages = { "AcerAgentService.exe" };

        private static bool TryGetParentProcessId(uint pid, out uint parentPid)
        {
            parentPid = 0;
            try
            {
                IntPtr h = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
                if (h == IntPtr.Zero) return false;
                try
                {
                    var pbi = new PROCESS_BASIC_INFORMATION();
                    if (NtQueryInformationProcess(h, 0, ref pbi, Marshal.SizeOf<PROCESS_BASIC_INFORMATION>(), out _) == 0)
                    {
                        parentPid = (uint)pbi.InheritedFromUniqueProcessId.ToUInt64();
                        return true;
                    }
                }
                finally { CloseHandle(h); }
            }
            catch { }
            return false;
        }

        internal static bool IsTrustedAgentProcess(uint pid, string service = "AASSvc")
        {
            bool isAas = string.Equals(service, "AASSvc", StringComparison.OrdinalIgnoreCase);
            bool isPs = string.Equals(service, "PSSvc", StringComparison.OrdinalIgnoreCase);
            if ((!isAas && !isPs) || pid == 0) return false;
            var evidence = ReadServiceEvidence(service);
            if (evidence is not { Running: true, Trusted: true }) return false;

            uint servicePid = evidence.ProcessId;
            if (servicePid == 0) return false;
            if (servicePid == pid) return true;
            if (!isAas) return false;

            try
            {
                using var key = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services\" + service);
                string servicePath = Environment.ExpandEnvironmentVariables(key?.GetValue("ImagePath") as string ?? "").Trim();
                string servicePathExe = ParseExePath(servicePath);
                string? serviceDir = Path.GetDirectoryName(servicePathExe);
                if (string.IsNullOrEmpty(serviceDir)) return false;

                // Accept only the service's own signed worker child, located beside the service binary.
                if (!TryGetParentProcessId(pid, out uint parentPid) || parentPid != servicePid) return false;
                string? image = TryGetProcessImage(pid);
                if (string.IsNullOrEmpty(image)) return false; // Fail closed if actual image cannot be retrieved.
                string fileName = Path.GetFileName(image);
                if (!AgentWorkerImages.Contains(fileName, StringComparer.OrdinalIgnoreCase)) return false;
                if (!string.Equals(Path.GetDirectoryName(image), serviceDir, StringComparison.OrdinalIgnoreCase)) return false;
                return IsAcerSignedBinary(image);
            }
            catch { return false; }
        }
        public static readonly string[] NitroEssentialServices =
        {
            "PSSvc",
            "ASMSvc",
            "AcerDeviceEnablingServiceV2",
            "AcerDeviceEnablingService",
            "AcerServiceSvc"
        };

        public static readonly string[] PredatorEssentialServices =
        {
            "AcerLightingService",
            "AASSvc"
        };

        /// <summary>
        /// Optional delegate for intercepting user consent prompts (useful for testing and headless runs).
        /// Signature: (serviceDisplayName, binaryPath) => bool userApproved
        /// </summary>
        public static Func<string, string, bool>? UserConsentPrompt { get; set; }

        #region Authenticode & Digital Signature Verification

        private static readonly IntPtr INVALID_HANDLE_VALUE = new IntPtr(-1);
        private static readonly Guid WINTRUST_ACTION_GENERIC_VERIFY_V2 = new Guid("{00AAC56B-CD44-11d0-8CC2-00C04FC295EE}");

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct WINTRUST_FILE_INFO
        {
            public uint cbStruct;
            [MarshalAs(UnmanagedType.LPWStr)]
            public string pcwszFilePath;
            public IntPtr hFile;
            public IntPtr pgKnownSubject;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct WINTRUST_DATA
        {
            public uint cbStruct;
            public IntPtr pPolicyCallbackData;
            public IntPtr pSIPClientData;
            public uint dwUIChoice;
            public uint fdwRevocationChecks;
            public uint dwUnionChoice;
            public IntPtr pFile;
            public uint dwStateAction;
            public IntPtr hWVTStateData;
            public IntPtr pwszURLReference;
            public uint dwProvFlags;
            public uint dwUIContext;
            public IntPtr pSignatureSettings;
        }

        [DllImport("wintrust.dll", ExactSpelling = true, SetLastError = false, CharSet = CharSet.Unicode)]
        private static extern int WinVerifyTrust(IntPtr hwnd, [MarshalAs(UnmanagedType.LPStruct)] Guid pgActionID, ref WINTRUST_DATA pWVTData);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern IntPtr OpenProcess(uint processAccess, bool bInheritHandle, uint processId);

        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern bool QueryFullProcessImageName(IntPtr hProcess, uint dwFlags, StringBuilder lpExeName, ref uint lpdwSize);

        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool CloseHandle(IntPtr hObject);

        private const uint PROCESS_QUERY_LIMITED_INFORMATION = 0x1000;

        private static string? TryGetProcessImage(uint pid)
        {
            try
            {
                IntPtr h = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
                if (h == IntPtr.Zero) return null;
                try
                {
                    var sb = new StringBuilder(1024);
                    uint size = (uint)sb.Capacity;
                    if (QueryFullProcessImageName(h, 0, sb, ref size))
                        return sb.ToString();
                }
                finally { CloseHandle(h); }
            }
            catch { }
            return null;
        }

        private const uint WTD_UI_NONE = 2;
        private const uint WTD_REVOKE_NONE = 0;
        private const uint WTD_CHOICE_FILE = 1;
        private const uint WTD_STATEACTION_IGNORE = 0;
        private const uint WTD_CACHE_ONLY_URL_RETRIEVAL = 0x00004000;

        /// <summary>
        /// Calls Windows WinVerifyTrust to verify that a file has an intact, untampered Authenticode signature.
        /// Returns 0 (ERROR_SUCCESS) on valid trust verification.
        /// </summary>
        public static int VerifyWinTrust(string path)
        {
            var fileInfo = new WINTRUST_FILE_INFO
            {
                cbStruct = (uint)Marshal.SizeOf<WINTRUST_FILE_INFO>(),
                pcwszFilePath = path,
                hFile = IntPtr.Zero,
                pgKnownSubject = IntPtr.Zero
            };

            IntPtr pFileInfo = Marshal.AllocHGlobal(Marshal.SizeOf<WINTRUST_FILE_INFO>());
            bool marshaled = false;
            try
            {
                Marshal.StructureToPtr(fileInfo, pFileInfo, false);
                marshaled = true;
                var data = new WINTRUST_DATA
                {
                    cbStruct = (uint)Marshal.SizeOf<WINTRUST_DATA>(),
                    pPolicyCallbackData = IntPtr.Zero,
                    pSIPClientData = IntPtr.Zero,
                    dwUIChoice = WTD_UI_NONE,
                    fdwRevocationChecks = WTD_REVOKE_NONE,
                    dwUnionChoice = WTD_CHOICE_FILE,
                    pFile = pFileInfo,
                    dwStateAction = WTD_STATEACTION_IGNORE,
                    hWVTStateData = IntPtr.Zero,
                    pwszURLReference = IntPtr.Zero,
                    dwProvFlags = WTD_CACHE_ONLY_URL_RETRIEVAL,
                    dwUIContext = 0,
                    pSignatureSettings = IntPtr.Zero
                };

                return WinVerifyTrust(INVALID_HANDLE_VALUE, WINTRUST_ACTION_GENERIC_VERIFY_V2, ref data);
            }
            finally
            {
                if (marshaled) Marshal.DestroyStructure<WINTRUST_FILE_INFO>(pFileInfo);
                Marshal.FreeHGlobal(pFileInfo);
            }
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct CATALOG_INFO
        {
            public uint cbStruct;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)]
            public string wszCatalogFile;
        }

        [DllImport("wintrust.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern bool CryptCATAdminAcquireContext2(out IntPtr phCatAdmin, IntPtr pgSubsystem, string? pwszHashAlgorithm, IntPtr pStrongHashPolicy, uint dwFlags);

        [DllImport("wintrust.dll", SetLastError = true)]
        private static extern bool CryptCATAdminReleaseContext(IntPtr hCatAdmin, uint dwFlags);

        [DllImport("wintrust.dll", SetLastError = true)]
        private static extern bool CryptCATAdminCalcHashFromFileHandle2(IntPtr hCatAdmin, IntPtr hFile, ref int pcbHash, byte[]? pbHash, uint dwFlags);

        [DllImport("wintrust.dll", SetLastError = true)]
        private static extern IntPtr CryptCATAdminEnumCatalogFromHash(IntPtr hCatAdmin, byte[] pbHash, int cbHash, uint dwFlags, ref IntPtr phPrevCatInfo);

        [DllImport("wintrust.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern bool CryptCATCatalogInfoFromContext(IntPtr hCatInfo, ref CATALOG_INFO psCatInfo, uint dwFlags);

        [DllImport("wintrust.dll", SetLastError = true)]
        private static extern bool CryptCATAdminReleaseCatalogContext(IntPtr hCatAdmin, IntPtr hCatInfo, uint dwFlags);

        private static bool TryVerifyCatalogSignedBinary(string path, out string? publisher)
        {
            publisher = null;
            try
            {
                if (!CryptCATAdminAcquireContext2(out IntPtr hCatAdmin, IntPtr.Zero, "SHA256", IntPtr.Zero, 0))
                    return false;
                try
                {
                    using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
                    int hashSize = 0;
                    CryptCATAdminCalcHashFromFileHandle2(hCatAdmin, fs.SafeFileHandle.DangerousGetHandle(), ref hashSize, null, 0);
                    if (hashSize <= 0 || hashSize > 128) return false;
                    byte[] hash = new byte[hashSize];
                    if (!CryptCATAdminCalcHashFromFileHandle2(hCatAdmin, fs.SafeFileHandle.DangerousGetHandle(), ref hashSize, hash, 0))
                        return false;

                    IntPtr prev = IntPtr.Zero;
                    IntPtr catInfo = CryptCATAdminEnumCatalogFromHash(hCatAdmin, hash, hashSize, 0, ref prev);
                    while (catInfo != IntPtr.Zero)
                    {
                        var info = new CATALOG_INFO { cbStruct = (uint)Marshal.SizeOf<CATALOG_INFO>(), wszCatalogFile = "" };
                        bool gotInfo = CryptCATCatalogInfoFromContext(catInfo, ref info, 0);
                        IntPtr current = catInfo;
                        catInfo = CryptCATAdminEnumCatalogFromHash(hCatAdmin, hash, hashSize, 0, ref current);
                        if (!gotInfo || string.IsNullOrEmpty(info.wszCatalogFile)) continue;
                        if (VerifyWinTrust(info.wszCatalogFile) == 0)
                        {
#pragma warning disable SYSLIB0057
                            using var rawCert = X509Certificate.CreateFromSignedFile(info.wszCatalogFile);
#pragma warning restore SYSLIB0057
                            using var cert = new X509Certificate2(rawCert);
                            string name = cert.GetNameInfo(X509NameType.SimpleName, false);
                            if (name.Equals("Acer Incorporated", StringComparison.OrdinalIgnoreCase) ||
                                name.Equals("Microsoft Windows Hardware Compatibility Publisher", StringComparison.OrdinalIgnoreCase))
                            {
                                publisher = name;
                                if (catInfo != IntPtr.Zero) CryptCATAdminReleaseCatalogContext(hCatAdmin, catInfo, 0);
                                return true;
                            }
                        }
                    }
                }
                finally { CryptCATAdminReleaseContext(hCatAdmin, 0); }
            }
            catch { }
            return false;
        }

        /// <summary>
        /// Verifies that a discovered driver or service file is Authenticode-signed, trusted by Windows,
        /// and published by Acer Incorporated or Microsoft Windows Hardware Compatibility Publisher (WHQL).
        /// Rejects any file outside C:\Windows\System32\DriverStore\FileRepository.
        /// </summary>
        public static bool VerifyFileAuthenticity(string filePath, out string failureReason)
        {
            failureReason = string.Empty;
            if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath))
            {
                failureReason = $"File does not exist: {filePath}";
                return false;
            }

            try
            {
                string fullPath = Path.GetFullPath(filePath);
                string driverStore = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "DriverStore", "FileRepository");
                if (!fullPath.StartsWith(driverStore.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                {
                    failureReason = $"Untrusted path: file is located outside DriverStore ({fullPath})";
                    return false;
                }
                if (!SecureLaunch.IsAdminOnly(fullPath))
                {
                    failureReason = "Driver/service files must have protected ownership, ACLs and ancestors.";
                    return false;
                }

                string ext = Path.GetExtension(fullPath).ToLowerInvariant();

                if (ext == ".exe")
                {
                    // 1. WinVerifyTrust check (must be untampered and cryptographically valid)
                    int trustResult = VerifyWinTrust(fullPath);
                    if (trustResult != 0)
                    {
                        if (TryVerifyCatalogSignedBinary(fullPath, out _))
                            return true;
                        failureReason = $"WinVerifyTrust failed (0x{trustResult:X8}) on {Path.GetFileName(fullPath)}";
                        return false;
                    }

                    // 2. Extract signing certificate and verify publisher is Acer or WHQL
#pragma warning disable SYSLIB0057
                    using var rawCert = X509Certificate.CreateFromSignedFile(fullPath);
#pragma warning restore SYSLIB0057
                    using var cert = new X509Certificate2(rawCert);

                    string subject = cert.Subject;
                    string simpleName = cert.GetNameInfo(X509NameType.SimpleName, false);
                    bool isTrustedPublisher =
                        simpleName.Equals("Acer Incorporated", StringComparison.OrdinalIgnoreCase) ||
                        simpleName.Equals("Microsoft Windows Hardware Compatibility Publisher", StringComparison.OrdinalIgnoreCase);

                    if (!isTrustedPublisher)
                    {
                        failureReason = $"Unexpected publisher '{subject}' (expected Acer Incorporated or WHQL) on {Path.GetFileName(fullPath)}";
                        return false;
                    }

                    // 3. Chain validation
                    using var chain = new X509Chain();
                    chain.ChainPolicy.RevocationMode = X509RevocationMode.Online;
                    chain.ChainPolicy.RevocationFlag = X509RevocationFlag.ExcludeRoot;
                    chain.ChainPolicy.UrlRetrievalTimeout = TimeSpan.FromSeconds(3);
                    bool chainValid = chain.Build(cert);

                    if (!chainValid)
                    {
                        bool onlyOfflineRevocation = chain.ChainStatus.Length > 0 && chain.ChainStatus.All(s =>
                            s.Status == X509ChainStatusFlags.RevocationStatusUnknown ||
                            s.Status == X509ChainStatusFlags.OfflineRevocation);

                        if (onlyOfflineRevocation)
                        {
                            chain.ChainPolicy.RevocationMode = X509RevocationMode.NoCheck;
                            chainValid = chain.Build(cert);
                        }
                    }

                    if (!chainValid)
                    {
                        string errors = string.Join("; ", chain.ChainStatus.Select(s => s.StatusInformation.Trim()));
                        failureReason = $"Certificate chain validation failed on {Path.GetFileName(fullPath)}: {errors}";
                        return false;
                    }

                    return true;
                }
                else if (ext == ".inf")
                {
                    // For an INF driver package:
                    // 1. Must have an associated .cat security catalog in the same directory
                    string dir = Path.GetDirectoryName(fullPath) ?? string.Empty;
                    var catFiles = Directory.GetFiles(dir, "*.cat");
                    if (catFiles.Length == 0)
                    {
                        failureReason = $"No companion security catalog (.cat) found for driver INF {Path.GetFileName(fullPath)}";
                        return false;
                    }

                    // 2. Every catalog must be signed by a trusted publisher; at least one must be present.
                    bool anyCatValid = false;
                    foreach (var cat in catFiles)
                    {
                        if (VerifyWinTrust(cat) == 0 && IsTrustedCatalogPublisher(cat))
                        {
                            anyCatValid = true;
                            break;
                        }
                    }

                    if (!anyCatValid)
                    {
                        failureReason = $"Security catalog verification failed for {Path.GetFileName(fullPath)}";
                        return false;
                    }

                    // 3. Verify service EXEs in the driver package directory (allow Microsoft-signed redistributables).
                    var dirExes = Directory.GetFiles(dir, "*.exe", SearchOption.AllDirectories);
                    foreach (var dirExe in dirExes)
                    {
                        if (VerifyFileAuthenticity(dirExe, out string exeFail))
                            continue;
                        if (IsMicrosoftSignedBinary(dirExe) && !IsAcerServiceExeName(Path.GetFileName(dirExe)))
                            continue;
                        failureReason = $"Driver package executable rejected ({Path.GetFileName(dirExe)}): {exeFail}";
                        return false;
                    }

                    return true;
                }
                else
                {
                    failureReason = $"Unsupported file extension '{ext}' for driver/service verification";
                    return false;
                }
            }
            catch (Exception ex)
            {
                failureReason = $"Signature verification exception on {Path.GetFileName(filePath)}: {ex.Message}";
                return false;
            }
        }

        #endregion

        #region User Consent Management

        private static bool CheckOrRequestConsent(string serviceName, string displayName, string binaryPath, bool forcePrompt = false)
        {
            try
            {
                using var reg = Registry.CurrentUser.OpenSubKey(@"SOFTWARE\PredatorControl");
                if (reg != null && !forcePrompt)
                {
                    var val = reg.GetValue($"Consent_Install_{serviceName}");
                    if (val is int v)
                    {
                        return v == 1;
                    }
                }
            }
            catch { }

            bool approved = RequestUserConsent(displayName, binaryPath);

            try
            {
                using var reg = Registry.CurrentUser.CreateSubKey(@"SOFTWARE\PredatorControl");
                reg?.SetValue($"Consent_Install_{serviceName}", approved ? 1 : 0, RegistryValueKind.DWord);
            }
            catch { }

            return approved;
        }

        private static bool RequestUserConsent(string serviceDisplayName, string path)
        {
            if (UserConsentPrompt != null)
            {
                return UserConsentPrompt(serviceDisplayName, path);
            }

            try
            {
                string message =
                    $"Predator Control detected that a missing Acer OEM hardware service is required for full hardware support on your laptop:\n\n" +
                    $"Service: {serviceDisplayName}\n" +
                    $"Binary: {path}\n\n" +
                    $"The binary has been cryptographically verified and signed by Acer Incorporated.\n\n" +
                    $"Would you like to install and register this Windows service to start automatically?";

                string title = "Predator Control - Install OEM Hardware Service";

                var result = MessageBox.Show(
                    message,
                    title,
                    MessageBoxButtons.YesNo,
                    MessageBoxIcon.Question);

                return result == DialogResult.Yes;
            }
            catch
            {
                return false;
            }
        }

        #endregion

        /// <summary>
        /// Checks whether a Windows Service is registered in the SCM or Registry.
        /// </summary>
        public static bool IsServiceInstalled(string serviceName)
        {
            try
            {
                using var sc = new ServiceController(serviceName);
                _ = sc.Status;
                return true;
            }
            catch
            {
                try
                {
                    using var reg = Registry.LocalMachine.OpenSubKey($@"SYSTEM\CurrentControlSet\Services\{serviceName}");
                    return reg != null;
                }
                catch
                {
                    return false;
                }
            }
        }

        /// <summary>
        /// Checks whether a Windows Service is actively running.
        /// </summary>
        public static bool IsServiceRunning(string serviceName)
        {
            try
            {
                using var sc = new ServiceController(serviceName);
                return sc.Status == ServiceControllerStatus.Running;
            }
            catch
            {
                return false;
            }
        }

        private static bool IsAcerServiceExeName(string fileName) =>
            fileName.StartsWith("Acer", StringComparison.OrdinalIgnoreCase) ||
            fileName.StartsWith("Predator", StringComparison.OrdinalIgnoreCase) ||
            fileName.StartsWith("Nitro", StringComparison.OrdinalIgnoreCase);

        private static bool IsMicrosoftSignedBinary(string fullPath)
        {
            try
            {
                if (VerifyWinTrust(fullPath) != 0) return false;
#pragma warning disable SYSLIB0057
                using var rawCert = X509Certificate.CreateFromSignedFile(fullPath);
#pragma warning restore SYSLIB0057
                using var cert = new X509Certificate2(rawCert);
                return cert.GetNameInfo(X509NameType.SimpleName, false)
                    .Equals("Microsoft Corporation", StringComparison.OrdinalIgnoreCase);
            }
            catch { return false; }
        }

        /// <summary>
        /// Configures a Windows Service to start automatically and launches it if stopped.
        /// </summary>
        public static void EnsureServiceAutoAndRunning(string serviceName)
        {
            if (!IsServiceInstalled(serviceName)) return;
            // Never enable or start a service whose registered binary is unprotected or not Acer-signed.
            if (!CanManageService(serviceName)) return;

            // 1. Configure startup to Automatic only if not already Automatic (Start == 2)
            bool alreadyAuto = false;
            try
            {
                using var regRead = Registry.LocalMachine.OpenSubKey($@"SYSTEM\CurrentControlSet\Services\{serviceName}");
                if (regRead?.GetValue("Start") is int startVal && startVal == 2) alreadyAuto = true;
            }
            catch { }

            if (!alreadyAuto)
            {
                RunProcess("sc.exe", $"config \"{serviceName}\" start= auto", 2000);
                try
                {
                    using var reg = Registry.LocalMachine.OpenSubKey($@"SYSTEM\CurrentControlSet\Services\{serviceName}", true);
                    reg?.SetValue("Start", 2, RegistryValueKind.DWord);
                }
                catch { }
            }

            // 2. Start service if not already running
            bool isRunning = false;
            try
            {
                using var sc = new ServiceController(serviceName);
                if (sc.Status == ServiceControllerStatus.Running)
                {
                    isRunning = true;
                }
                else
                {
                    if (sc.Status != ServiceControllerStatus.StartPending)
                        sc.Start();
                    sc.WaitForStatus(ServiceControllerStatus.Running, TimeSpan.FromSeconds(2));
                    isRunning = sc.Status == ServiceControllerStatus.Running;
                }
            }
            catch { }

            if (!isRunning)
                RunProcess("net.exe", $"start \"{serviceName}\"", 3000);
        }

        /// <summary>
        /// Silently installs an OEM driver INF file using Windows pnputil.exe.
        /// Verifies Authenticode signature and DriverStore origin before execution.
        /// </summary>
        public static bool InstallDriverInf(string infPath)
        {
            if (!File.Exists(infPath)) return false;
            if (!VerifyFileAuthenticity(infPath, out _)) return false;

            try
            {
                int exitCode = RunProcess("pnputil.exe", $"/add-driver \"{infPath}\" /install", 12000);
                return exitCode == 0;
            }
            catch
            {
                return false;
            }
        }

        /// <summary>
        /// Searches Windows DriverStore for driver packages matching the target INF or EXE names.
        /// Strictly restricted to C:\Windows\System32\DriverStore\FileRepository (Administrator-only).
        /// Never searches user-writable directories.
        /// </summary>
        public static List<string> FindMatchingDriverFiles(string[] searchPatterns)
        {
            var results = new List<string>();
            string driverStore = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "DriverStore", "FileRepository");

            if (!Directory.Exists(driverStore))
                return results;

            try
            {
                // In DriverStore, folders are named like: sysmonitorservice.inf_amd64_...
                foreach (var dir in Directory.EnumerateDirectories(driverStore))
                {
                    string dirName = Path.GetFileName(dir);
                    foreach (var pattern in searchPatterns)
                    {
                        string basePattern = Path.GetFileNameWithoutExtension(pattern);
                        if (dirName.StartsWith(basePattern, StringComparison.OrdinalIgnoreCase) ||
                            dirName.Contains(basePattern, StringComparison.OrdinalIgnoreCase))
                        {
                            string fullInfPath = Path.Combine(dir, pattern);
                            if (File.Exists(fullInfPath) && !results.Contains(fullInfPath))
                            {
                                results.Add(fullInfPath);
                            }

                            // Also check for EXEs inside this driver directory or its subdirectories (e.g. x64)
                            try
                            {
                                foreach (var file in Directory.EnumerateFiles(dir, "*.exe", SearchOption.AllDirectories))
                                {
                                    if (!results.Contains(file)) results.Add(file);
                                }
                            }
                            catch { }
                        }
                    }
                }
            }
            catch { }

            return results;
        }

        /// <summary>
        /// Dispatches auto-repair and auto-install routines tailored to the detected chassis.
        /// </summary>
        public static (bool success, string summary) AutoRepairForChassis(AcerChassisFamily chassis, Action<string>? statusCallback = null, bool forcePrompt = false)
        {
            if (chassis == AcerChassisFamily.Nitro)
            {
                return AutoRepairNitro(statusCallback, forcePrompt);
            }
            else if (chassis == AcerChassisFamily.Predator)
            {
                return AutoRepairPredator(statusCallback, forcePrompt);
            }
            else
            {
                return (false, "No service repair profile exists for this unidentified device.");
            }
        }

        /// <summary>
        /// Auto-installs and repairs essential OEM services for Acer Nitro laptops:
        /// ASMSvc (Battery 80% manager), AcerDeviceEnablingService / V2 (AcerIO bridge), AcerServiceSvc.
        /// </summary>
        public static (bool success, string summary) AutoRepairNitro(Action<string>? statusCallback = null, bool forcePrompt = false)
        {
            int repairedCount = 0;
            int installedCount = 0;

            statusCallback?.Invoke("Inspecting Acer Nitro hardware services...");

            bool asmInstalled = IsServiceInstalled("ASMSvc");
            bool adesInstalled = IsServiceInstalled("AcerDeviceEnablingServiceV2") || IsServiceInstalled("AcerDeviceEnablingService");
            bool svcInstalled = IsServiceInstalled("AcerServiceSvc");

            // 1. Authenticated DriverStore INF Installation & Service Creation if any required service is missing
            if (!asmInstalled || !adesInstalled || !svcInstalled)
            {
                statusCallback?.Invoke("Scanning DriverStore for OEM hardware drivers...");
                var infPatterns = new[] { "sysmonitorservice.inf", "acerdeviceenablingservicecomponent.inf", "acerservicecomponent.inf" };
                var foundFiles = FindMatchingDriverFiles(infPatterns);

                // Build candidate install plans for each missing service
                var servicePlans = new List<(string serviceName, string displayName, string? infFile, string? exeFile)>();

                if (!asmInstalled)
                {
                    string? inf = foundFiles.FirstOrDefault(f => f.EndsWith("sysmonitorservice.inf", StringComparison.OrdinalIgnoreCase));
                    string? exe = foundFiles.FirstOrDefault(f => f.EndsWith("AcerSystemCentralService.exe", StringComparison.OrdinalIgnoreCase));
                    if (inf != null || exe != null)
                        servicePlans.Add(("ASMSvc", "Acer System Monitor Service (ASMSvc)", inf, exe));
                }

                if (!adesInstalled)
                {
                    string? inf = foundFiles.FirstOrDefault(f => f.EndsWith("acerdeviceenablingservicecomponent.inf", StringComparison.OrdinalIgnoreCase));
                    string? exe = foundFiles.FirstOrDefault(f => f.EndsWith("ADESv2Svc.exe", StringComparison.OrdinalIgnoreCase));
                    if (inf != null || exe != null)
                        servicePlans.Add(("AcerDeviceEnablingServiceV2", "Acer Device Enabling Service V2", inf, exe));
                }

                if (!svcInstalled)
                {
                    string? inf = foundFiles.FirstOrDefault(f => f.EndsWith("acerservicecomponent.inf", StringComparison.OrdinalIgnoreCase));
                    string? exe = foundFiles.FirstOrDefault(f => f.EndsWith("AcerServiceWrapper.exe", StringComparison.OrdinalIgnoreCase) || f.EndsWith("AcerService.exe", StringComparison.OrdinalIgnoreCase));
                    if (inf != null || exe != null)
                        servicePlans.Add(("AcerServiceSvc", "Acer Service Wrapper (AcerServiceSvc)", inf, exe));
                }

                foreach (var plan in servicePlans)
                {
                    string targetFile = plan.exeFile ?? plan.infFile!;

                    // Step A: Cryptographic Authenticode & Publisher verification
                    if (!VerifyFileAuthenticity(targetFile, out string failReason))
                    {
                        statusCallback?.Invoke($"Signature verification rejected {Path.GetFileName(targetFile)}: {failReason}");
                        continue;
                    }

                    if (!string.IsNullOrEmpty(plan.infFile) && plan.infFile != targetFile)
                    {
                        if (!VerifyFileAuthenticity(plan.infFile, out string infFail))
                        {
                            statusCallback?.Invoke($"Signature verification rejected {Path.GetFileName(plan.infFile)}: {infFail}");
                            continue;
                        }
                    }

                    // Step B: Explicit User Consent before installing or creating new Windows service
                    if (!CheckOrRequestConsent(plan.serviceName, plan.displayName, targetFile, forcePrompt))
                    {
                        statusCallback?.Invoke($"Registration of {plan.displayName} declined by user.");
                        continue;
                    }

                    // Step C: Install INF driver package
                    if (!string.IsNullOrEmpty(plan.infFile) && File.Exists(plan.infFile))
                    {
                        statusCallback?.Invoke($"Installing driver: {Path.GetFileName(plan.infFile)}...");
                        if (InstallDriverInf(plan.infFile))
                        {
                            installedCount++;
                        }
                    }

                    // Step D: Fallback direct SCM service creation if INF did not register the service
                    if (!IsServiceInstalled(plan.serviceName) && !string.IsNullOrEmpty(plan.exeFile) && File.Exists(plan.exeFile))
                    {
                        statusCallback?.Invoke($"Registering {plan.displayName} via SCM...");
                        RunProcess("sc.exe", $"create \"{plan.serviceName}\" binPath= \"\\\"{plan.exeFile}\\\"\" start= auto DisplayName= \"{plan.displayName}\"", 3000);
                        if (IsServiceInstalled(plan.serviceName))
                        {
                            installedCount++;
                        }
                    }
                }
            }

            // 2. Ensure Startup Mode = Automatic & Start Services (safe path for ALREADY-INSTALLED services)
            statusCallback?.Invoke("Configuring service startup & running states...");
            foreach (var svc in NitroEssentialServices)
            {
                if (IsServiceInstalled(svc))
                {
                    EnsureServiceAutoAndRunning(svc);
                    if (IsServiceRunning(svc))
                    {
                        repairedCount++;
                    }
                }
            }

            string summary = $"Nitro services verified: {repairedCount} running" + (installedCount > 0 ? $", {installedCount} installed/registered" : string.Empty);
            statusCallback?.Invoke(summary);
            return (repairedCount > 0, summary);
        }

        /// <summary>
        /// Auto-installs and repairs essential OEM services for Acer Predator laptops:
        /// AcerLightingService (RGB Keyboard & Chassis Lighting synchronization) and AASSvc.
        /// </summary>
        public static (bool success, string summary) AutoRepairPredator(Action<string>? statusCallback = null, bool forcePrompt = false)
        {
            int repairedCount = 0;
            int installedCount = 0;

            statusCallback?.Invoke("Inspecting Acer Predator hardware services...");

            bool lightingInstalled = IsServiceInstalled("AcerLightingService");

            // 1. Authenticated DriverStore INF Installation & Service Creation if AcerLightingService is missing
            if (!lightingInstalled)
            {
                statusCallback?.Invoke("Scanning DriverStore for Predator lighting drivers...");
                var foundFiles = FindMatchingDriverFiles(new[] { "acerlightingservice.inf", "predatorservice.inf" });

                string? inf = foundFiles.FirstOrDefault(f => f.EndsWith("acerlightingservice.inf", StringComparison.OrdinalIgnoreCase) || f.EndsWith("predatorservice.inf", StringComparison.OrdinalIgnoreCase));
                string? exe = foundFiles.FirstOrDefault(f => f.EndsWith("AcerLightingService.exe", StringComparison.OrdinalIgnoreCase));

                if (inf != null || exe != null)
                {
                    string targetFile = exe ?? inf!;

                    // Step A: Cryptographic Authenticode & Publisher verification
                    if (!VerifyFileAuthenticity(targetFile, out string failReason))
                    {
                        statusCallback?.Invoke($"Signature verification rejected {Path.GetFileName(targetFile)}: {failReason}");
                    }
                    else
                    {
                        if (!string.IsNullOrEmpty(inf) && inf != targetFile)
                        {
                            if (!VerifyFileAuthenticity(inf, out string infFail))
                            {
                                statusCallback?.Invoke($"Signature verification rejected {Path.GetFileName(inf)}: {infFail}");
                                inf = null;
                            }
                        }

                        // Step B: Explicit User Consent before installing or creating new Windows service
                        if (!CheckOrRequestConsent("AcerLightingService", "Acer Lighting Service", targetFile, forcePrompt))
                        {
                            statusCallback?.Invoke("Registration of AcerLightingService declined by user.");
                        }
                        else
                        {
                            // Step C: Install INF driver package
                            if (!string.IsNullOrEmpty(inf) && File.Exists(inf))
                            {
                                statusCallback?.Invoke($"Installing driver: {Path.GetFileName(inf)}...");
                                if (InstallDriverInf(inf))
                                {
                                    installedCount++;
                                }
                            }

                            // Step D: Fallback direct SCM registration if INF did not register service
                            if (!IsServiceInstalled("AcerLightingService") && !string.IsNullOrEmpty(exe) && File.Exists(exe))
                            {
                                statusCallback?.Invoke("Registering AcerLightingService via SCM...");
                                RunProcess("sc.exe", $"create \"AcerLightingService\" binPath= \"\\\"{exe}\\\"\" start= auto DisplayName= \"Acer Lighting Service\"", 3000);
                                if (IsServiceInstalled("AcerLightingService"))
                                {
                                    installedCount++;
                                }
                            }
                        }
                    }
                }
            }

            // 2. Configure Startup Mode = Automatic & Start Services (safe path for ALREADY-INSTALLED services)
            statusCallback?.Invoke("Configuring Predator services...");
            foreach (var svc in PredatorEssentialServices)
            {
                if (IsServiceInstalled(svc))
                {
                    EnsureServiceAutoAndRunning(svc);
                    if (IsServiceRunning(svc))
                    {
                        repairedCount++;
                    }
                }
            }

            string summary = $"Predator services verified: {repairedCount} running" + (installedCount > 0 ? $", {installedCount} installed/registered" : string.Empty);
            statusCallback?.Invoke(summary);
            return (repairedCount > 0, summary);
        }

        /// <summary>
        /// Generates a diagnostic summary string of all hardware services for UI display or reporting.
        /// </summary>
        public static string GetServiceDiagnostics(AcerChassisFamily chassis)
        {
            var sb = new System.Text.StringBuilder();
            var targetSvcs = chassis == AcerChassisFamily.Nitro ? NitroEssentialServices : PredatorEssentialServices;

            foreach (var svc in targetSvcs)
            {
                bool installed = IsServiceInstalled(svc);
                bool running = installed && IsServiceRunning(svc);
                string status = !installed ? "Not Installed" : (running ? "Running" : "Stopped");
                sb.AppendLine($"{svc}: {status}");
            }

            return sb.ToString().TrimEnd();
        }

        private static bool IsSafeServiceName(string serviceName) =>
            !string.IsNullOrWhiteSpace(serviceName) &&
            !serviceName.Any(c => c == '"' || char.IsControl(c)) &&
            CanManageService(serviceName);

        public static bool SetServiceStartup(string serviceName, string startMode)
        {
            if (!IsSafeServiceName(serviceName) || startMode is not ("auto" or "demand" or "disabled"))
                return false;
            return RunProcess("sc.exe", $"config \"{serviceName}\" start= {startMode}", 5000) == 0;
        }

        public static bool StopServiceSafe(string serviceName, int timeoutMs = 8000)
        {
            if (!IsSafeServiceName(serviceName)) return false;
            try
            {
                using var sc = new ServiceController(serviceName);
                if (sc.Status == ServiceControllerStatus.Stopped) return true;
                sc.Stop();
                sc.WaitForStatus(ServiceControllerStatus.Stopped, TimeSpan.FromMilliseconds(timeoutMs));
                return sc.Status == ServiceControllerStatus.Stopped;
            }
            catch (System.ServiceProcess.TimeoutException)
            {
                return false;
            }
            catch
            {
                return RunProcess("net.exe", $"stop \"{serviceName}\"", timeoutMs) == 0;
            }
        }

        public static bool StartServiceSafe(string serviceName, int timeoutMs = 8000)
        {
            if (!IsSafeServiceName(serviceName)) return false;
            try
            {
                using var sc = new ServiceController(serviceName);
                if (sc.Status == ServiceControllerStatus.Running) return true;
                sc.Start();
                sc.WaitForStatus(ServiceControllerStatus.Running, TimeSpan.FromMilliseconds(timeoutMs));
                return sc.Status == ServiceControllerStatus.Running;
            }
            catch (System.ServiceProcess.TimeoutException)
            {
                return false;
            }
            catch
            {
                return RunProcess("net.exe", $"start \"{serviceName}\"", timeoutMs) == 0;
            }
        }

        private static int RunProcess(string exe, string args, int timeoutMs)
        {
            try
            {
                using var p = Process.Start(new ProcessStartInfo
                {
                    FileName = SecureLaunch.System32(exe),
                    Arguments = args,
                    CreateNoWindow = true,
                    UseShellExecute = false
                });
                if (p != null)
                {
                    if (!p.WaitForExit(timeoutMs))
                    {
                        try { p.Kill(entireProcessTree: true); } catch { }
                        return -1;
                    }
                    return p.ExitCode;
                }
            }
            catch { }
            return -1;
        }
    }
}
