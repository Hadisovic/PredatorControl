// ====================================================================================================
// PREDATOR CONTROL Â· HARDWARE EC & ACPI WMI DRIVER BRIDGE
// File: src/WmiController.cs
//
// ðŸ“– C++ / SYSTEMS DEVELOPER ROSETTA STONE:
// - C++ Equivalent : A native Windows Kernel/Driver bridge (similar to a Win32 COM WMI client / IOCTL).
// - Subsystem Role : Communicates directly with the Acer Embedded Controller (EC) and BIOS firmware.
// - Hardware Bus   : ACPI WMI (`root\wmi` -> `AcerGamingFunction`) and low-level Named Pipes.
//
// ðŸ”„ C# -> C++ TYPE TRANSLATION REFERENCE:
// - IntPtr                           => void* or Win32 HANDLE / HWND
// - byte[]                           => uint8_t[] (flat memory buffer)
// - Span<T> / ReadOnlySpan<T>        => std::span<T> (pointer + size, zero-copy stack/heap view)
// - fixed (byte* p = ...)            => Taking a raw C-style pointer: uint8_t* p = ...
// - [Flags] enum AcerFeature : uint  => enum class AcerFeature : uint32_t (32-bit bitmask flags)
// - using (var obj = ...)            => RAII deterministic scope cleanup (calls ~Destructor on exit)
// - lock (_lock) { ... }             => std::lock_guard<std::mutex> lock(_mutex);
// ====================================================================================================

using System.IO;
using System.IO.Pipes;
using System.Management;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.ServiceProcess;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Win32;

namespace PredatorControlApp
{
    // ================================================================================================
    // SECTION 1: HARDWARE IDENTIFICATION, PROBING & 4-BYTE BITMASK CAPABILITIES
    // ================================================================================================



    [SupportedOSPlatform("windows")]
    public partial class WmiController : IDisposable
    {
        private ManagementObject? _cachedObj;
        private readonly object _lock = new();
        private bool _disposed;

        // Consecutive failure tracking — only evict cache after 2+ failures in a row
        private int _consecutiveFailures = 0;
        private const int MaxFailuresBeforeEviction = 2;

        [DllImport("powrprof.dll")]
        private static extern uint PowerSetActiveOverlayScheme(Guid scheme);

        [DllImport("powrprof.dll")]
        private static extern uint PowerGetActualOverlayScheme(out Guid scheme);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool WritePrivateProfileString(string lpAppName, string? lpKeyName, string? lpString, string lpFileName);

        private static readonly Guid OVERLAY_EFFICIENCY = new("961cc777-2547-4f9d-8174-7d86181b8a7a");
        private static readonly Guid OVERLAY_BALANCED = new("00000000-0000-0000-0000-000000000000");
        private static readonly Guid OVERLAY_PERFORMANCE = new("ded574b5-45a0-4f42-8737-46345c09c238");

        private byte _lastR = 0, _lastG = 230, _lastB = 180;
        private byte _brightness = 100;
        private byte _speed = 5;
        private byte _direction = 0;
        private int _lastMode = 0;

        // 4-zone (or 3-zone mapped) keyboard colors
        private Color[] _zoneColors = new Color[4]
        {
            Color.FromArgb(0, 230, 180),
            Color.FromArgb(0, 230, 180),
            Color.FromArgb(0, 230, 180),
            Color.FromArgb(0, 230, 180)
        };

        private byte _customCpuFanSpeed = 50;
        private byte _customGpuFanSpeed = 50;
        // Background worker queue for zero-latency instantaneous lighting updates
        private Action? _pendingLightingAction;
        private readonly object _lightingLock = new();
        private bool _isLightingWorkerRunning;


        public byte LastR { get { lock (_lightingLock) return _lastR; } }
        public byte LastG { get { lock (_lightingLock) return _lastG; } }
        public byte LastB { get { lock (_lightingLock) return _lastB; } }
        public byte Brightness { get { lock (_lightingLock) return _brightness; } }
        public byte Speed { get { lock (_lightingLock) return _speed; } }
        public byte Direction { get { lock (_lightingLock) return _direction; } }
        public int LastRgbMode { get { lock (_lightingLock) return _lastMode; } }
        public Color[] ZoneColors { get { lock (_lightingLock) return (Color[])_zoneColors.Clone(); } }
        public byte CustomCpuFanSpeed => _customCpuFanSpeed;
        public byte CustomGpuFanSpeed => _customGpuFanSpeed;
        public bool Backlight30s => GetBacklight30s();

        private static readonly string[] KnownWmiClasses =
        {
            "AcerGamingFunction",
            "Acer_GamingFunction",
            "AcerGamingFunctionV2",
            "Acer_GamingFunction_V2"
        };
        private string? _discoveredClassName;
        private string? _wmiDiscoveryFailure;

        public string DiscoveredWmiClass => _discoveredClassName ?? "";

        private ManagementObject? GetWmiObject(bool allowRebuild = false)
        {
            lock (_lock)
            {
                if (_disposed) return null;
                if (_cachedObj != null) return _cachedObj;

                BuildCache();
                return _cachedObj;
            }
        }

        private void BuildCache()
        {
            lock (_lock)
            {
                if (_disposed || _cachedObj != null) return;

                try
                {
                    var wmiTimeout = new System.Management.EnumerationOptions { Timeout = TimeSpan.FromSeconds(2) };
                    // Direct fast-path if class was already discovered
                    if (_discoveredClassName != null)
                    {
                        try
                        {
                            using var searcher = new ManagementObjectSearcher(@"root\WMI", $"SELECT * FROM {_discoveredClassName}", wmiTimeout);
                            using var results = searcher.Get();
                            using var enumerator = results.GetEnumerator();
                            if (enumerator.MoveNext() && enumerator.Current is ManagementObject obj)
                            {
                                _cachedObj?.Dispose();
                                _cachedObj = obj;
                                _wmiDiscoveryFailure = null;
                                _consecutiveFailures = 0;
                                return;
                            }
                        }
                        catch { }
                    }

                    // Probe known classes in order of generation
                    foreach (var className in KnownWmiClasses)
                    {
                        try
                        {
                            using var searcher = new ManagementObjectSearcher(@"root\WMI", $"SELECT * FROM {className}", wmiTimeout);
                            using var results = searcher.Get();
                            using var enumerator = results.GetEnumerator();
                            if (enumerator.MoveNext() && enumerator.Current is ManagementObject obj)
                            {
                                _cachedObj?.Dispose();
                                _cachedObj = obj;
                                _wmiDiscoveryFailure = null;
                                _discoveredClassName = className;
                                _consecutiveFailures = 0;
                                break;
                            }
                        }
                        catch (Exception ex) when (ex is UnauthorizedAccessException || ex is ManagementException { ErrorCode: ManagementStatus.AccessDenied } ||
                            ex.HResult is unchecked((int)0x80041003) or unchecked((int)0x80070005))
                        { _wmiDiscoveryFailure = "Firmware WMI access was denied. Run the installed application with its required privileges to use verified firmware controls."; }
                        catch { }
                    }
                }
                catch
                {
                    _cachedObj = null;
                }
            }
        }

        private void InvalidateCache(bool force = false)
        {
            bool evicted = false;
            lock (_lock)
            {
                if (!force)
                {
                    _consecutiveFailures++;

                    // Only evict the cache after MaxFailuresBeforeEviction consecutive failures.
                    // This prevents a single transient WMI timeout from triggering an expensive
                    // 200-400ms cache rebuild on the very next command.
                    if (_consecutiveFailures < MaxFailuresBeforeEviction)
                        return;
                }

                _consecutiveFailures = 0;
                try { _cachedObj?.Dispose(); } catch { }
                _cachedObj = null;
                evicted = true;
            }

            // Revoke writable capabilities immediately; recovery re-identifies interfaces
            // on a worker instead of trusting a dead WMI object or old service reply.
            if (evicted && !force) RequestCompatibilityRefresh();
        }

        private (bool success, ulong output) SendCommand(string method, ulong input)
        {
            if (_disposed || !AuthorizeWmi(method, input)) return (false, 0);
            if (_testIo != null) return _testIo.SendWmi(method, input);
            lock (_lock)
            {
                try
                {
                    if (_disposed) return (false, 0);
                    var obj = GetWmiObject();
                    if (obj == null) return (false, 0);

                    using var inParams = obj.GetMethodParameters(method);
                    inParams["gmInput"] = input;

                    using var outParams = obj.InvokeMethod(method, inParams, new InvokeMethodOptions { Timeout = TimeSpan.FromSeconds(2) });
                    if (outParams?["gmOutput"] == null) return (false, 0);

                    ulong result = Convert.ToUInt64(outParams["gmOutput"]);
                    bool ok = (result & 0xFF) == 0;

                    if (ok)
                    {
                        _consecutiveFailures = 0;
                        return (true, result);
                    }

                    return (false, result);
                }


                catch
                {
                    InvalidateCache();
                    return (false, 0);
                }
            }
        }

        private bool SendLedCommandRaw(byte[] payload)
        {
            if (_testIo != null) return _testIo.SendLighting(payload);
            if (_disposed || !HardwareWriteGate.InScope(HardwareFeature.Rgb, "acer-wmi-rgb")) return false;
            lock (_lock)
            {
                try
                {
                    if (_disposed) return false;
                    var obj = GetWmiObject();
                    if (obj == null) return false;

                    using var inParams = obj.GetMethodParameters("SetGamingKBBacklight");
                    inParams["gmInput"] = payload;

                    using var outParams = obj.InvokeMethod("SetGamingKBBacklight", inParams, new InvokeMethodOptions { Timeout = TimeSpan.FromSeconds(2) });
                    if (outParams?["gmOutput"] == null) return false;

                    ulong result = Convert.ToUInt64(outParams["gmOutput"]);
                    bool ok = (result & 0xFF) == 0;

                    if (ok) { _consecutiveFailures = 0; return true; }

                    return false;
                }


                catch
                {
                    InvalidateCache();
                    return false;
                }
            }
        }

        private bool SendLedCommand(byte[] payload) => Write(HardwareFeature.Rgb,
            payload.Length == 16 && payload[0] <= 7 && (payload[0] == 0 ? payload[1] <= 9 : payload[1] is >= 1 and <= 9) && payload[2] <= 100,
            () => Acknowledged(SendLedCommandRaw(payload))).Accepted;

        internal sealed record SmbiosType172Info((byte Major, byte Minor)? Version, IReadOnlyDictionary<byte, ushort> Features);

        private static readonly Lazy<SmbiosType172Info> CachedSmbiosType172 = new(ReadSmbiosType172Data);

        private static (byte Major, byte Minor)? ReadSmbiosType172Version() => CachedSmbiosType172.Value.Version;

        private static SmbiosType172Info ReadSmbiosType172Data()
        {
            var features = new Dictionary<byte, ushort>();
            try
            {
                using var searcher = new ManagementObjectSearcher(new ManagementScope(@"root\WMI"), new ObjectQuery("SELECT SMBiosData FROM MSSmBios_RawSMBiosTables"),
                    new System.Management.EnumerationOptions { Timeout = TimeSpan.FromSeconds(2) });
                using var objects = searcher.Get();
                foreach (ManagementObject obj in objects)
                {
                    using (obj)
                    {
                        if (obj["SMBiosData"] is byte[] raw && raw.Length >= 6)
                        {
                            int i = 0;
                            while (i + 4 <= raw.Length)
                            {
                                byte type = raw[i];
                                byte length = raw[i + 1];
                                if (length < 4 || i + length > raw.Length) break;
                                if (type == 172 && length >= 6)
                                {
                                    var version = (raw[i + 4], raw[i + 5]);
                                    for (int offset = 6; offset + 2 < length; offset += 3)
                                    {
                                        byte featureId = raw[i + offset];
                                        ushort value = (ushort)(raw[i + offset + 1] | (raw[i + offset + 2] << 8));
                                        features[featureId] = value;
                                    }
                                    return new(version, new System.Collections.ObjectModel.ReadOnlyDictionary<byte, ushort>(features));
                                }
                                int next = i + length;
                                while (next + 1 < raw.Length && !(raw[next] == 0 && raw[next + 1] == 0)) next++;
                                i = next + 2;
                            }
                        }
                    }
                }
            }
            catch { }
            return new(null, new System.Collections.ObjectModel.ReadOnlyDictionary<byte, ushort>(features));
        }

        internal static int ResolveSetGamingLedPayloadLength((byte Major, byte Minor)? smbios172, bool is2024PlusChassis)
        {
            if (smbios172 is var (major, minor))
            {
                if (major < 2 || (major == 2 && minor < 86)) return 8;
                if (major == 2 && minor <= 90) return 12;
                return 16;
            }
            return is2024PlusChassis ? 16 : 8;
        }

        private bool SendGamingLedRaw(byte[] payload)
        {
            if (_disposed || payload.Length is not (8 or 12 or 16) || payload[0] != 0x08) return false;
            if (!HardwareWriteGate.InScope(HardwareFeature.Rgb, "acer-wmi-rgb")) return false;
            if (_testIo != null) return _testIo.SendGamingLed(payload);
            lock (_lock)
            {
                try
                {
                    var obj = GetWmiObject();
                    if (obj == null) return false;
                    using var inParams = obj.GetMethodParameters("SetGamingLED");
                    inParams["gmInput"] = payload;
                    using var outParams = obj.InvokeMethod("SetGamingLED", inParams, new InvokeMethodOptions { Timeout = TimeSpan.FromSeconds(2) });
                    if (outParams?["gmOutput"] == null) return false;
                    ulong result = Convert.ToUInt64(outParams["gmOutput"]);
                    bool ok = (result & 0xFF) == 0;
                    if (ok) _consecutiveFailures = 0;
                    return ok;
                }
                catch
                {
                    InvalidateCache();
                    return false;
                }
            }
        }

        private bool SendGamingLedZoneMask(Color[] zones)
        {
            if (_discovery != null && !_discovery.Methods.Contains("SetGamingLED"))
                return true; // Older chassis without SetGamingLED WMI method
            if (_testIo == null && _discovery == null)
                return true;
            var smbios172 = _testIo != null ? _discovery?.SmbiosType172Version : (_discovery?.SmbiosType172Version ?? CachedSmbiosType172.Value.Version);
            var catalogEntry = DynamicDeviceProfileCatalog.TryGetModel(Capabilities.Identity.NormalizedModel);
            bool is2024Plus = catalogEntry?.Is2024PlusChassis == true || Capabilities.SupportsEcLogo;
            int len = ResolveSetGamingLedPayloadLength(smbios172, is2024Plus);
            byte[] payload = new byte[len];
            payload[0] = 0x08;
            byte mask = 0;
            int count = Math.Min(zones.Length, Math.Min(Keyboard.ZoneCount, 4));
            for (int z = 0; z < count; z++)
            {
                if (zones[z].R != 0 || zones[z].G != 0 || zones[z].B != 0)
                    mask |= (byte)(1 << z);
            }
            payload[5] = mask;
            bool ok = Write(HardwareFeature.Rgb, true, () => Acknowledged(SendGamingLedRaw(payload))).Accepted;
            bool strictSetGamingLed = is2024Plus || (smbios172 is var (maj, min) && (maj > 2 || (maj == 2 && min >= 86)));
            // On legacy pre-2.86 BIOSes where SetGamingLED is present in MOF but unsupported for KB masking,
            // do not abort Steps 2 & 3 if Step 1 fails.
            return ok || !strictSetGamingLed;
        }


        private int? GetSensorReading(ulong sensorId)
        {
            if (_testIo != null) return _testIo.ReadSensor(sensorId);
            ulong? raw = ReadGamingSystemInfo((uint)(0x0001 | (sensorId << 8)));
            return raw.HasValue ? (int)((raw.Value >> 8) & 0xFFFF) : null;
        }

        private ulong? ReadGamingSystemInfo(uint command)
        {
            lock (_lock)
            {
                try
                {
                    var obj = GetWmiObject();
                    if (obj == null) return null;

                    using var inParams = obj.GetMethodParameters("GetGamingSysInfo");
                    inParams["gmInput"] = command;

                    using var outParams = obj.InvokeMethod("GetGamingSysInfo", inParams, new InvokeMethodOptions { Timeout = TimeSpan.FromSeconds(2) });
                    if (outParams?["gmOutput"] == null) return null;

                    ulong raw = Convert.ToUInt64(outParams["gmOutput"]);
                    if ((raw & 0xFF) == 0)
                    {
                        return raw;
                    }
                }
                catch (ManagementException) { InvalidateCache(); }
                catch (COMException) { InvalidateCache(); }
                catch { }

                return null;
            }
        }

        public (int? cpuTemp, int? gpuTemp, int? cpuFanRpm, int? gpuFanRpm, int? auxFanRpm, int? gpuPowerW) GetAllSensors(bool isPluggedIn, bool includeGpu = true)
        {
            int? cpuTemp = CpuTemp;
            int? cpuRpm = CpuFanRpm;
            int? auxRpm = HasAuxFan ? AuxFanRpm : null;
            int? gpuTemp = (isPluggedIn && includeGpu) ? GpuTemp : null;
            int? gpuRpm = (isPluggedIn && includeGpu) ? GpuFanRpm : null;
            int? gpuPower = (isPluggedIn && includeGpu) ? GpuPowerW : null;

            return (cpuTemp, gpuTemp, cpuRpm, gpuRpm, auxRpm, gpuPower);
        }

        public int? CpuTemp => ReadChannel("cpuTemp");
        public int? GpuTemp => ReadChannel("gpuTemp");
        public int? CpuFanRpm => ReadChannel("cpuFanRpm");
        public int? GpuFanRpm => ReadChannel("gpuFanRpm");
        public int? AuxFanRpm => ReadChannel("auxFanRpm");
        public int? GpuPowerW => ReadChannel("gpuPowerW");
        public bool HasAuxFan => Capabilities.HasAuxFan;
        public static AcerChassisFamily DetectChassisFamily() => GetSystemIdentity().ChassisFamily;
        public AcerChassisFamily ChassisFamily => Capabilities.ChassisFamily;
        public AcerFeature SupportedFeatures => Capabilities.Features;
        public bool Supports(AcerFeature feature) => (SupportedFeatures & feature) == feature;
        private HardwareCapabilities? _cachedCapabilities;
        private readonly object _probeLock = new();
        private readonly object _coldProbeLock = new();
        public HardwareCapabilities Capabilities
        {
            get
            {
                lock (_probeLock)
                {
                    if (_cachedCapabilities != null) return Volatile.Read(ref _compatibilityStale) == 0 ? _cachedCapabilities : _cachedCapabilities with { IsCurrent = false };
                    if (Volatile.Read(ref _compatibilityStale) != 0) return HardwareCapabilities.None with { IsCurrent = false };
                }
                lock (_coldProbeLock)
                {
                    lock (_probeLock)
                    {
                        if (_cachedCapabilities != null) return Volatile.Read(ref _compatibilityStale) == 0 ? _cachedCapabilities : _cachedCapabilities with { IsCurrent = false };
                        if (Volatile.Read(ref _compatibilityStale) != 0) return HardwareCapabilities.None with { IsCurrent = false };
                    }
                    HardwareCapabilities probed;
                    try { probed = ProbeCapabilities() with { Revision = Interlocked.Increment(ref _compatibilityRevision) }; }
                    catch { return HardwareCapabilities.None; }
                    lock (_probeLock)
                    {
                        _cachedCapabilities ??= probed;
                        return Volatile.Read(ref _compatibilityStale) == 0 ? _cachedCapabilities : _cachedCapabilities with { IsCurrent = false };
                    }
                }
            }
        }


        private bool _coolBoost;
        public bool CoolBoost => _coolBoost;

        public bool SetCoolBoost(bool enable)
        {
            var result = Write(HardwareFeature.CoolBoost, true, () =>
            {
                string backend = Capabilities.Results[HardwareFeature.CoolBoost].Backend;
                if (backend == VerifiedAcerProtocol.CoolBoostBackend)
                {
                    if (_manualFanSession)
                        return new("failed", "CoolBoost is restricted to Auto fan mode.", "auto-fan-required", HardwareFeature.CoolBoost);
                    if (_testIo != null)
                        return Acknowledged(_testIo.SendWmi("COOL_BOOST", enable ? 1UL : 0UL).success);
                    bool coolOk = AcerAgentClient.SetCoolBoostAsync(enable).GetAwaiter().GetResult();
                    if (!coolOk) return new("failed", "PredatorSense AASSvc COOL_BOOST command failed.");
                    bool? actualCool = AcerAgentClient.GetCoolBoostAsync().GetAwaiter().GetResult();
                    return actualCool == enable
                        ? new("confirmed", "CoolBoost confirmed by PredatorSense AASSvc readback.")
                        : actualCool.HasValue
                            ? new("failed", "CoolBoost readback differs from the requested state.", "readback-mismatch", HardwareFeature.CoolBoost)
                            : new("unverified", "CoolBoost acknowledged; AASSvc readback is unavailable.", "readback-unavailable", HardwareFeature.CoolBoost);
                }
                if (backend is not (NitroSense3Protocol.Backend or "nitrosense3-apge"))
                    return new("failed", "No verified CoolBoost implementation.");
                ulong? Exchange(ushort cmd, ulong input, bool wide) => _testIo != null
                    ? _testIo.SendNitroSense(cmd, input, wide) : backend == "nitrosense3-apge" ? NitroSense3Protocol.ExchangeDirect(cmd, input, wide)
                    : NitroSense3Protocol.Exchange(cmd, input, wide).GetAwaiter().GetResult();
                ulong? reply = Exchange(17, 7UL | (enable ? 1UL << 16 : 0), true);
                if (!reply.HasValue || (reply.Value & 255) != 0) return new("failed", "NitroSense CoolBoost command failed.");
                bool? actual = NitroSense3Protocol.CoolBoostState(Exchange(20, 519, false));
                return actual == enable ? new("confirmed", "CoolBoost confirmed by NitroSense readback.")
                    : actual.HasValue ? new("failed", "CoolBoost readback differs from the requested state.")
                    : new("unverified", "CoolBoost acknowledged; readback unavailable. Preference was not saved.");
            });
            if (result.Confirmed) _coolBoost = enable;
            return result.Confirmed;
        }

        public bool PrepareForSuspend()
        {
            bool wasManual = _manualFanSession;
            if (wasManual && Capabilities.CanWrite(HardwareFeature.FanAuto))
            {
                SetFanBehavior(1);
            }
            InvalidateCache(force: true);
            return wasManual;
        }

        public void RecoverAfterResume()
        {
            InvalidateCache(force: true);
            if (_testIo == null) RequestCompatibilityRefresh();
        }


        public bool SetMonochromeBacklight(byte brightness)
        {
            if (brightness is not (0 or 100)) return false;
            return KeyboardControl.Apply(brightness > 0, null).Confirmed;
        }

        // ============================================================================================
        // SECTION 2: POWER MODES & PROFILES (EC DIRECT DISPATCH)
        // ============================================================================================

        /// <summary>
        /// [TRIGGER]     : User selects a mode advertised by the current verified capabilities
        /// [HARDWARE I/O]: Sends once through the selected backend; unsupported modes are denied first
        /// [EFFECT]      : Firmware applies the mode, with readback required when the backend supports it
        /// </summary>
        public HardwareOperationResult SetPowerMode(byte mode)
        {
            string backend = "none";
            Guid? scheme = null;
            var result = Write(HardwareFeature.Power, true, () =>
            {
                var caps = Capabilities;
                if (!caps.AllowsPower(mode, IsOnAc))
                    return new("failed", $"Power mode {mode} is not supported in the current state.", "invalid-parameter", HardwareFeature.Power);
                backend = caps.Results.GetValueOrDefault(HardwareFeature.Power)?.Backend ?? "none";
                scheme = caps.PowerModes.FirstOrDefault(m => m.Value == mode)?.WindowsScheme;
                return backend switch
                {
                    VerifiedAcerProtocol.PowerBackend => _testIo?.SetReviewedAgentPowerMode(mode) ?? AcerAgentClient.SetReviewedOperatingModeAsync(mode).GetAwaiter().GetResult(),
                    "windows-power-overlay" => _testIo?.SetWindowsPowerMode(mode) ?? ApplyWindowsPowerOverlay(mode),
                    "windows-power-plan" => scheme.HasValue ? _testIo?.SetWindowsPowerPlan(scheme.Value) ?? WindowsPowerPlans.Set(scheme.Value)
                        : new("failed", "No installed Windows power plan is mapped to this selection."),
                    NitroSense3Protocol.OperationModePipeBackend => ApplyNitroOperationModePipe(mode),
                    NitroSense3Protocol.OperationModeWmiBackend => ApplyNitroOperationModeWmi(mode),
                    DeviceProfileResolver.PredatorWmiOperationModeBackend => ApplyPredatorOperationModeWmi(mode),
                    "acer-wmi-profile" => ApplyPredatorPowerProfile(mode),
                    _ => new("failed", "No compatible power implementation.")
                };
            });
            if (result.Accepted && _testIo == null && backend is "acer-wmi-profile" or DeviceProfileResolver.PredatorWmiOperationModeBackend) SyncWindowsPowerMode(mode);
            if (result.Confirmed && backend == "windows-power-plan")
                lock (_probeLock)
                {
                    if (_cachedCapabilities != null) _cachedCapabilities = _cachedCapabilities with { ActiveWindowsPowerPlan = scheme, ActivePowerMode = mode };
                    if (_discovery != null) _discovery = _discovery with { WindowsPowerPlans = _discovery.WindowsPowerPlans with { ActiveScheme = scheme } };
                }
            else if (result.Confirmed && backend is NitroSense3Protocol.OperationModePipeBackend or NitroSense3Protocol.OperationModeWmiBackend)
                lock (_probeLock)
                {
                    if (_cachedCapabilities != null) _cachedCapabilities = _cachedCapabilities with { ActivePowerMode = mode };
                    if (_discovery != null) _discovery = _discovery with { NitroOperationMode = mode };
                }
            else if (result.Confirmed && backend == VerifiedAcerProtocol.PowerBackend)
                lock (_probeLock)
                {
                    if (_cachedCapabilities != null) _cachedCapabilities = _cachedCapabilities with { ActivePowerMode = mode };
                }
            else if (result.Confirmed && backend == DeviceProfileResolver.PredatorWmiOperationModeBackend)
                lock (_probeLock)
                {
                    if (_cachedCapabilities != null) _cachedCapabilities = _cachedCapabilities with { ActivePowerMode = mode };
                    if (_discovery != null) _discovery = _discovery with { PredatorOperationMode = mode };
                }
            else if (result.Accepted && backend == "acer-wmi-profile")
                lock (_probeLock)
                {
                    if (_cachedCapabilities != null) _cachedCapabilities = _cachedCapabilities with { ActivePowerMode = mode };
                }
            return result;
        }

        private HardwareOperationResult ApplyPredatorPowerProfile(byte mode)
        {
            // This profile selects the legacy WMI encoding. Do not broadcast alternate
            // generations' encodings or race the OEM service for the same operation.
            var (success, output) = SendCommand("SetGamingProfile", mode);
            if (success) return Acknowledged(true);
            return output != 0
                ? new("failed", $"Predator WMI rejected power mode {mode} (gmOutput 0x{output:X}). The previous preference was kept.", "wmi-command-rejected", HardwareFeature.Power)
                : new("failed", "Predator WMI did not acknowledge SetGamingProfile. Check the Acer WMI interface/service, then refresh compatibility. The previous preference was kept.", "wmi-no-acknowledgement", HardwareFeature.Power);
        }

        private HardwareOperationResult ApplyPredatorOperationModeWmi(byte mode)
        {
            if (mode is not (0 or 1 or 4 or 5 or 6))
                return new("failed", "Unsupported Predator operation mode.");
            ulong gmInput = ((ulong)mode << 8) | NitroSense3Protocol.MiscSubfunctionOperationMode;
            var (success, output) = SendCommand("SetGamingMiscSetting", gmInput);
            if (!success)
                return output != 0
                    ? new("failed", $"Predator WMI rejected power mode {mode} (gmOutput 0x{output:X}). The previous preference was kept.", "wmi-command-rejected", HardwareFeature.Power)
                    : new("failed", "Predator WMI did not acknowledge SetGamingMiscSetting(0x0B). The previous preference was kept.", "wmi-no-acknowledgement", HardwareFeature.Power);
            byte? actual = ParsePredatorOperationMode(ReadGamingMiscSetting(NitroSense3Protocol.MiscSubfunctionOperationMode));
            if (actual != mode && _testIo == null)
            {
                Thread.Sleep(50);
                actual = ParsePredatorOperationMode(ReadGamingMiscSetting(NitroSense3Protocol.MiscSubfunctionOperationMode));
            }
            return actual == mode
                ? new("confirmed", "Predator operation mode confirmed by WMI.")
                : actual.HasValue
                    ? new("failed", $"Predator operation-mode WMI readback (0x{actual.Value:X}) differs from the requested mode {mode}.", "readback-mismatch", HardwareFeature.Power)
                    : new("unverified", "Predator operation mode acknowledged; WMI readback unavailable. Preference was not saved.", "readback-unavailable", HardwareFeature.Power);
        }

        private HardwareOperationResult ApplyNitroOperationModePipe(byte mode)
        {
            if (!NitroSense3Protocol.IsSupportedOperationMode(mode))
                return new("failed", "Unsupported Nitro operation mode.");
            ulong? Exchange(ushort cmd, ulong input, bool wide) => _testIo != null
                ? _testIo.SendNitroSense(cmd, input, wide)
                : NitroSense3Protocol.Exchange(cmd, input, wide).GetAwaiter().GetResult();
            ulong? reply = Exchange(NitroSense3Protocol.CmdSetOperationMode, mode, false);
            if (!reply.HasValue || (reply.Value & 255) != 0)
                return new("failed", "NitroSense operation-mode command failed.");
            byte? actual = NitroSense3Protocol.OperationModeState(
                Exchange(NitroSense3Protocol.CmdWmiGetGamingMiscSetting, NitroSense3Protocol.MiscSubfunctionOperationMode, false));
            return actual == mode ? new("confirmed", "Nitro operation mode confirmed by NitroSense readback.")
                : actual.HasValue ? new("unverified", "Nitro operation-mode readback differs from the requested mode.")
                : new("unverified", "Nitro operation mode acknowledged; readback unavailable. Preference was not saved.");
        }

        private HardwareOperationResult ApplyNitroOperationModeWmi(byte mode)
        {
            if (NitroSense3Protocol.EncodeOperationModeMiscInput(mode) is not ulong gmInput)
                return new("failed", "Unsupported Nitro operation mode.");
            if (!SendCommand("SetGamingMiscSetting", gmInput).success)
                return new("failed", "Nitro WMI operation-mode command failed.");
            byte? actual = NitroSense3Protocol.OperationModeState(
                ReadGamingMiscSetting(NitroSense3Protocol.MiscSubfunctionOperationMode));
            return actual == mode ? new("confirmed", "Nitro operation mode confirmed by WMI readback.")
                : actual.HasValue ? new("unverified", "Nitro operation-mode WMI readback differs from the requested mode.")
                : new("unverified", "Nitro operation mode acknowledged; WMI readback unavailable. Preference was not saved.");
        }

        public byte? ReadPowerMode()
        {
            var caps = Capabilities;
            if (!caps.CanWrite(HardwareFeature.Power)) return null;
            string backend = caps.Results[HardwareFeature.Power].Backend;
            byte? actual = backend switch
            {
                VerifiedAcerProtocol.PowerBackend => _testIo != null ? _testIo.ReadReviewedAgentPowerMode() :
                    VerifiedAcerProtocol.ParseCurrentMode(AcerAgentClient.GetDeviceDataAsync("OPERATING_MODE").GetAwaiter().GetResult()),
                "windows-power-plan" => (_testIo != null ? _testIo.ReadActiveWindowsPowerPlan() ?? caps.ActiveWindowsPowerPlan : WindowsPowerPlans.Read().ActiveScheme) is Guid activeGuid
                    ? caps.PowerModes.FirstOrDefault(m => m.WindowsScheme == activeGuid)?.Value
                    : null,
                NitroSense3Protocol.OperationModePipeBackend => NitroSense3Protocol.OperationModeState(
                    _testIo != null
                        ? _testIo.SendNitroSense(NitroSense3Protocol.CmdWmiGetGamingMiscSetting, NitroSense3Protocol.MiscSubfunctionOperationMode, false)
                        : NitroSense3Protocol.Exchange(NitroSense3Protocol.CmdWmiGetGamingMiscSetting, NitroSense3Protocol.MiscSubfunctionOperationMode, false).GetAwaiter().GetResult()),
                NitroSense3Protocol.OperationModeWmiBackend => NitroSense3Protocol.OperationModeState(
                    ReadGamingMiscSetting(NitroSense3Protocol.MiscSubfunctionOperationMode)),
                DeviceProfileResolver.PredatorWmiOperationModeBackend => ParsePredatorOperationMode(
                    ReadGamingMiscSetting(NitroSense3Protocol.MiscSubfunctionOperationMode)),
                _ => caps.ActivePowerMode
            };
            if (actual.HasValue && caps.PowerModes.Any(m => m.Value == actual.Value))
            {
                lock (_probeLock)
                {
                    if (_cachedCapabilities != null) _cachedCapabilities = _cachedCapabilities with { ActivePowerMode = actual };
                }
                return actual;
            }
            return null;
        }

        public HardwareOperationResult RestoreSavedPowerMode(int? savedMode, bool applyWhenAlreadyActive = false)
        {
            var caps = Capabilities;
            if (!caps.CanWrite(HardwareFeature.Power))
                return new("failed", "Power control path is not verified for this laptop.");
            byte? current = ReadPowerMode();
            if (!savedMode.HasValue)
                return new("skipped", "No saved power preference to restore.");
            if (savedMode.Value is < 0 or > 255 || !caps.PowerModes.Any(m => m.Value == (byte)savedMode.Value))
                return new("failed", "Saved power profile is not supported by this model.");
            byte target = (byte)savedMode.Value;
            if (!caps.AllowsPower(target, IsOnAc))
                return new("failed", "Saved power profile is not available on the current power source.");
            if (!applyWhenAlreadyActive && current.HasValue && current.Value == target)
                return new("confirmed", "Saved power profile is already active on hardware.");
            return SetPowerMode(target);
        }


        // ============================================================================================
        // SECTION 3: THERMAL MANAGEMENT, FAN SPEEDS & TACHOMETERS
        // ============================================================================================

        /// <summary>
        /// [TRIGGER]     : User changes fan profile (Auto, Max, Custom)
        /// [HARDWARE I/O]: Calls SetGamingFanBehavior with mode bits and uses the selected compatibility backend
        /// [EFFECT]      : Switches EC between hardware thermal curve (Auto), 100% blast (Max), or manual PWM
        /// </summary>
        public HardwareOperationResult SetFanBehavior(byte mode)
        {
            HardwareFeature feature = mode == 1 ? HardwareFeature.FanAuto : mode == 2 ? HardwareFeature.FanMax : HardwareFeature.FanManual;
            byte initialCpu = _customCpuFanSpeed, initialGpu = _customGpuFanSpeed;
            var result = Write(feature, mode is >= 1 and <= 3, () =>
            {
                var caps = Capabilities;
                bool reviewedService = caps.Results.GetValueOrDefault(feature)?.Backend == VerifiedAcerProtocol.FanBackend;
                if (mode == 3 && reviewedService && !_manualFanSession &&
                    VerifiedAcerProtocol.TryGetCpuGpuFans(caps.FanChannels, out var cpuChannel, out var gpuChannel) &&
                    VerifiedAcerProtocol.TryGetCustomSliderRange(cpuChannel, out int cpuMinimum, out int cpuMaximum) &&
                    VerifiedAcerProtocol.TryGetCustomSliderRange(gpuChannel, out int gpuMinimum, out int gpuMaximum))
                {
                    // Start at a value inside this device's live range; later user requests
                    // outside that range are rejected instead of silently clamped.
                    initialCpu = (byte)Math.Clamp(initialCpu, cpuMinimum, cpuMaximum);
                    initialGpu = (byte)Math.Clamp(initialGpu, gpuMinimum, gpuMaximum);
                }
                if (reviewedService)
                {
                    byte agentMode = (byte)(mode - 1);
                    if (mode == 3)
                    {
                        if (!TryPrepareReviewedFanSpeeds(initialCpu, initialGpu, out initialCpu, out initialGpu))
                            return new("failed", "Fresh CPU and GPU temperatures are required for custom fan control; no fan command was sent.", "thermal-readback-unavailable", feature);
                        _manualFanSession = true;
                        SetPersistedManualFanActive(true);
                        return _testIo?.SetReviewedAgentFanMode(agentMode, initialCpu, initialGpu) ??
                            AcerAgentClient.SetReviewedFanModeAsync(agentMode, caps.FanChannels, initialCpu, initialGpu).GetAwaiter().GetResult();
                    }
                    return _testIo?.SetReviewedAgentFanMode(agentMode) ??
                        AcerAgentClient.SetReviewedFanModeAsync(agentMode, caps.FanChannels).GetAwaiter().GetResult();
                }
                if (mode == 3)
                {
                    if (!TryPrepareWmiFanSpeeds(initialCpu, initialGpu, out initialCpu, out initialGpu))
                        return new("failed", "Thermal safety check failed for custom fan control; no fan command was sent.", "thermal-readback-unavailable", feature);
                    _manualFanSession = true;
                    SetPersistedManualFanActive(true);
                }
                bool accepted = SendCommand("SetGamingFanBehavior", 0x09UL | ((ulong)mode << 16) | ((ulong)mode << 22)).success;

                if (accepted && mode == 3)
                {
                    bool cpuOk = SendCommand("SetGamingFanSpeed", 1UL | ((ulong)initialCpu << 8)).success;
                    bool gpuOk = SendCommand("SetGamingFanSpeed", 4UL | ((ulong)initialGpu << 8)).success;
                    accepted = cpuOk && gpuOk;
                }
                return Acknowledged(accepted);
            });
            if (result.Accepted)
            {
                _manualFanSession = mode == 3;
                if (mode == 3) { _customCpuFanSpeed = initialCpu; _customGpuFanSpeed = initialGpu; }
                SetPersistedManualFanActive(mode == 3);
            }
            if (!result.Accepted && mode == 3) RecoverAutomaticFans();
            return result;
        }

        public bool SetFanSpeed(byte cpuSpeed, byte gpuSpeed)
        {
            byte dispatchCpu = cpuSpeed, dispatchGpu = gpuSpeed;
            var result = Write(HardwareFeature.FanManual, cpuSpeed is >= 10 and <= 100 && gpuSpeed is >= 10 and <= 100, () =>
            {
                var caps = Capabilities;
                bool agentBackend = caps.Results.GetValueOrDefault(HardwareFeature.FanManual)?.Backend == VerifiedAcerProtocol.FanBackend;
                if (agentBackend)
                {
                    if (!TryPrepareReviewedFanSpeeds(cpuSpeed, gpuSpeed, out dispatchCpu, out dispatchGpu))
                        return new("failed", "Requested fan speeds or thermal telemetry failed safety validation; no command was sent.", "invalid-parameter", HardwareFeature.FanManual);
                }
                else
                {
                    if (!TryPrepareWmiFanSpeeds(cpuSpeed, gpuSpeed, out dispatchCpu, out dispatchGpu))
                        return new("failed", "Requested fan speeds or thermal telemetry failed safety validation; no command was sent.", "invalid-parameter", HardwareFeature.FanManual);
                }
                _manualFanSession = true; // Also recover if only the first of the two writes succeeds.
                SetPersistedManualFanActive(true);
                if (agentBackend)
                    return _testIo?.SetReviewedAgentFanMode(2, dispatchCpu, dispatchGpu) ??
                        AcerAgentClient.SetReviewedFanModeAsync(2, caps.FanChannels, dispatchCpu, dispatchGpu).GetAwaiter().GetResult();
                bool cpu = SendCommand("SetGamingFanSpeed", 1UL | ((ulong)dispatchCpu << 8)).success;
                bool gpu = SendCommand("SetGamingFanSpeed", 4UL | ((ulong)dispatchGpu << 8)).success;
                return Acknowledged(cpu && gpu);
            });
            if (result.Accepted) { _customCpuFanSpeed = dispatchCpu; _customGpuFanSpeed = dispatchGpu; _manualFanSession = true; SetPersistedManualFanActive(true); }
            else if (_manualFanSession) RecoverAutomaticFans();
            return result.Accepted;
        }
        public bool SetCpuFanSpeed(byte speed) => SetFanSpeed(speed, _customGpuFanSpeed);
        public bool SetGpuFanSpeed(byte speed) => SetFanSpeed(_customCpuFanSpeed, speed);
        public bool SetAuxFanSpeed(byte speed) => Write(HardwareFeature.AuxFan, speed is >= 10 and <= 100, () =>
        {
            var caps = Capabilities;
            if (caps.Results.GetValueOrDefault(HardwareFeature.AuxFan)?.Backend == VerifiedAcerProtocol.FanBackend)
            {
                if (!VerifiedAcerProtocol.TryGetAuxOrGpu2Fan(caps.FanChannels, out var auxFan) ||
                    !TryPrepareAuxFanSpeed(speed, auxFan.Minimum, auxFan.Maximum, out byte dispatchAux))
                    return new("failed", "AUX/GPU2 fan speed or thermal telemetry failed safety validation; no command was sent.", "invalid-parameter", HardwareFeature.AuxFan);
                _manualFanSession = true;
                SetPersistedManualFanActive(true);
                if (_testIo != null)
                    return _testIo.SetReviewedAgentFanMode(2, _customCpuFanSpeed, _customGpuFanSpeed);
                var liveFans = VerifiedAcerProtocol.ParseFans(AcerAgentClient.QueryCapabilityAsync("SUPPORT_FAN_CONTROL").GetAwaiter().GetResult());
                if (!liveFans.SequenceEqual(caps.FanChannels))
                    return new("failed", "Fan interfaces changed; refresh compatibility. No command was sent.", "stale-capabilities", HardwareFeature.AuxFan);
                var current = VerifiedAcerProtocol.ParseFanState(AcerAgentClient.GetDeviceDataAsync("FAN_CONTROL").GetAwaiter().GetResult(), caps.FanChannels);
                if (!current.HasValue)
                    return new("failed", "Current fan configuration is unavailable; no command was sent.", "readback-unavailable", HardwareFeature.AuxFan);
                var records = JsonNode.Parse(current.Value.CustomData.GetRawText())?.AsArray();
                if (records == null || records.Count != caps.FanChannels.Count)
                    return new("failed", "Current fan records could not be updated safely.", "readback-failed", HardwareFeature.AuxFan);
                bool foundAux = false;
                foreach (var node in records)
                {
                    if (node is not JsonObject record || record["fan_name"] is not JsonValue nameNode || !nameNode.TryGetValue<string>(out var name) ||
                        record["fan_index"] is not JsonValue indexNode || !indexNode.TryGetValue<int>(out int index))
                        return new("failed", "The current fan records changed shape; no command was sent.", "readback-failed", HardwareFeature.AuxFan);
                    if (index == auxFan.Index && string.Equals(name, auxFan.Name, StringComparison.Ordinal))
                    {
                        record["fan_custom_speed"] = dispatchAux;
                        record["fan_custom_auto"] = 0;
                        foundAux = true;
                    }
                }
                if (!foundAux)
                    return new("failed", "The live fan list does not contain the verified AUX/GPU2 channel.", "invalid-parameter", HardwareFeature.AuxFan);
                bool sent = AcerAgentClient.SetDeviceDataAsync("FAN_CONTROL", new { mode = 2, custom_fan_data = records }).GetAwaiter().GetResult();
                if (!sent)
                    return new("failed", "AASSvc FAN_CONTROL command for AUX/GPU2 fan failed.", "command-failed", HardwareFeature.AuxFan);
                var actual = VerifiedAcerProtocol.ParseFanState(AcerAgentClient.GetDeviceDataAsync("FAN_CONTROL").GetAwaiter().GetResult(), caps.FanChannels);
                if (!actual.HasValue || actual.Value.Mode != 2)
                    return new("failed", "AUX/GPU2 fan readback is unavailable or mode differs.", actual.HasValue ? "readback-mismatch" : "readback-unavailable", HardwareFeature.AuxFan);
                bool matched = false;
                if (actual.Value.CustomData.ValueKind == JsonValueKind.Array)
                {
                    foreach (var item in actual.Value.CustomData.EnumerateArray())
                    {
                        if (item.TryGetProperty("fan_index", out var idxEl) && idxEl.TryGetInt32(out int idx) && idx == auxFan.Index &&
                            item.TryGetProperty("fan_name", out var nmEl) && nmEl.ValueKind == JsonValueKind.String && nmEl.GetString() == auxFan.Name &&
                            item.TryGetProperty("fan_custom_speed", out var spEl) && spEl.TryGetInt32(out int sp) && sp == dispatchAux &&
                            item.TryGetProperty("fan_custom_auto", out var auEl) && auEl.TryGetInt32(out int au) && au == 0)
                        {
                            matched = true;
                            break;
                        }
                    }
                }
                return matched
                    ? new("confirmed", "AUX/GPU2 fan speed confirmed by the reviewed OEM service.", null, HardwareFeature.AuxFan)
                    : new("failed", "AUX/GPU2 fan speed readback differs from the requested setting.", "readback-mismatch", HardwareFeature.AuxFan);
            }
            if (!TryPrepareAuxFanSpeed(speed, 10, 100, out byte wmiAux))
                return new("failed", "AUX fan speed or thermal telemetry failed safety validation; no command was sent.", "invalid-parameter", HardwareFeature.AuxFan);
            _manualFanSession = true;
            SetPersistedManualFanActive(true);
            return Acknowledged(SendCommand("SetGamingFanSpeed", 2UL | ((ulong)wmiAux << 8)).success);
        }).Accepted;
        public void RecoverAutomaticFans()
        {
            if ((_manualFanSession || IsPersistedManualFanActive()) && Capabilities.CanWrite(HardwareFeature.FanAuto))
            {
                var res = SetFanBehavior(1);
                if (res.Accepted) SetPersistedManualFanActive(false);
            }
        }

        // H3: If a crash or force-kill skipped Dispose while manual fan control was active, return fans to Auto first.
        public bool RecoverCrashLeftoverManualFans()
        {
            if (!IsPersistedManualFanActive()) return false;
            _manualFanSession = true;
            RecoverAutomaticFans();
            return !_manualFanSession;
        }

        private bool IsPersistedManualFanActive()
        {
            if (_testIo != null) return _testIo.ManualFanActiveFlag;
            try
            {
                using var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"SOFTWARE\PredatorControl");
                return key?.GetValue("ManualFanActive") is int v && v == 1;
            }
            catch { return false; }
        }

        private void SetPersistedManualFanActive(bool active)
        {
            if (_testIo != null) { _testIo.ManualFanActiveFlag = active; return; }
            try
            {
                using var key = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(@"SOFTWARE\PredatorControl");
                key?.SetValue("ManualFanActive", active ? 1 : 0, Microsoft.Win32.RegistryValueKind.DWord);
            }
            catch { }
        }


        #region Non-blocking Asynchronous RGB Lighting

        private void QueueLightingTask(Action action)
        {
            long revision = Capabilities.Revision;
            lock (_lightingLock)
            {
                _pendingLightingAction = () => { if (Capabilities.IsCurrent && Capabilities.Revision == revision) action(); };
                if (_isLightingWorkerRunning) return;
                _isLightingWorkerRunning = true;
            }

            Task.Run(() =>
            {
                while (true)
                {
                    Action? next;
                    lock (_lightingLock)
                    {
                        next = _pendingLightingAction;
                        _pendingLightingAction = null;
                        if (next == null)
                        {
                            _isLightingWorkerRunning = false;
                            break;
                        }
                    }

                    try
                    {
                        lock (HardwareWriteGate.CommandLock) { if (!_disposed) next(); }
                    }
                    catch { }

                    // Inter-action pacing to prevent EC firmware buffer saturation (50Hz)
                    Thread.Sleep(20);
                }
            });
        }


        private sealed record LightingSnapshot(int Mode, byte R, byte G, byte B, byte Brightness, byte Speed, byte Direction, Color[] ZoneColors);

        private LightingSnapshot CaptureLightingSnapshotLocked(int? modeOverride = null) =>
            new(modeOverride ?? _lastMode, _lastR, _lastG, _lastB, _brightness, _speed, _direction, (Color[])_zoneColors.Clone());

        public void SetRgbMode(int mode, byte r, byte g, byte b, byte brightness, byte speed, byte direction)
        {
            if (!Keyboard.SupportsRgb || Keyboard.Effects?.Contains(mode) != true || brightness > 100 || speed is < 1 or > 9 || direction > 1) return;
            LightingSnapshot snap;
            lock (_lightingLock)
            {
                _lastR = r; _lastG = g; _lastB = b;
                _brightness = brightness;
                _speed = speed;
                _direction = direction;
                _lastMode = mode;

                for (int i = 0; i < Keyboard.ZoneCount; i++)
                    _zoneColors[i] = Color.FromArgb(r, g, b);
                snap = CaptureLightingSnapshotLocked(mode);
            }

            QueueLightingTask(() =>
            {
                if (snap.Mode == 0) Apply4ZoneLightingCore(snap);
                else ApplyLightingModeCore(snap);
            });
        }

        public void SetSingleZoneColor(int zoneIndex, Color color, int mode = 0)
        {
            if (!Keyboard.SupportsRgb || Keyboard.Effects?.Contains(mode) != true) return;
            if (zoneIndex >= 0 && zoneIndex < Keyboard.ZoneCount)
            {
                LightingSnapshot snap;
                lock (_lightingLock)
                {
                    if (mode == 0)
                    {
                        _zoneColors[zoneIndex] = color;
                    }
                    else
                    {
                        for (int i = 0; i < Keyboard.ZoneCount; i++) _zoneColors[i] = color;
                    }
                    _lastMode = mode;
                    _lastR = _zoneColors[0].R;
                    _lastG = _zoneColors[0].G;
                    _lastB = _zoneColors[0].B;
                    snap = CaptureLightingSnapshotLocked(mode);
                }
                QueueLightingTask(() =>
                {
                    if (snap.Mode == 0) // Static: execute full 3-step sequence
                        Apply4ZoneLightingCore(snap);
                    else // Animated: color applies to entire keyboard
                        ApplyLightingModeCore(snap);
                });
            }
        }

        public void Set3ZoneCustomColor(int zoneIndex, Color color, int mode = 0)
        {
            if (Keyboard.ZoneCount != 4) return; // This legacy visual mapping covers four physical zones.
            if (!Keyboard.SupportsRgb || Keyboard.Effects?.Contains(mode) != true) return;
            LightingSnapshot snap;
            lock (_lightingLock)
            {
                _lastMode = mode;
                if (mode != 0)
                {
                    for (int i = 0; i < 4; i++) _zoneColors[i] = color;
                    _lastR = color.R; _lastG = color.G; _lastB = color.B;
                }
                else if (zoneIndex == 0)
                {
                    _zoneColors[0] = color;
                    _lastR = color.R; _lastG = color.G; _lastB = color.B;
                }
                else if (zoneIndex == 1)
                {
                    // Middle zone covers physical zones 2 and 3 simultaneously
                    _zoneColors[1] = color;
                    _zoneColors[2] = color;
                }
                else if (zoneIndex == 2)
                {
                    _zoneColors[3] = color;
                }
                else return;
                snap = CaptureLightingSnapshotLocked(mode);
            }
            QueueLightingTask(() => Apply4ZoneLightingCore(snap));
        }

        private void ApplyZoneLightingCore(int zoneIndex, Color color)
        {
            if (!Keyboard.SupportsRgb) return;
            // SetGamingRgbKb zone bitmask: 1 << zoneIndex (1, 2, 4, 8 for physical zones 1, 2, 3, 4)
            ulong mask = 1ul << Math.Clamp(zoneIndex, 0, 3);
            ulong zonePayload = mask
                | ((ulong)color.R << 8)
                | ((ulong)color.G << 16)
                | ((ulong)color.B << 24);
            Write(HardwareFeature.Rgb, zoneIndex >= 0 && zoneIndex < Keyboard.ZoneCount, () => Acknowledged(SendCommand("SetGamingRgbKb", zonePayload).success));
        }

        public void Set4ZoneColors(Color[] zones, int mode = 0, byte? brightness = null, byte? speed = null)
        {
            if (!Keyboard.SupportsRgb || Keyboard.Effects?.Contains(mode) != true || brightness > 100 || speed is < 1 or > 9) return;
            if (zones != null && zones.Length >= Keyboard.ZoneCount)
            {
                LightingSnapshot snap;
                lock (_lightingLock)
                {
                    for (int i = 0; i < Keyboard.ZoneCount; i++) _zoneColors[i] = zones[i];
                    _lastR = zones[0].R; _lastG = zones[0].G; _lastB = zones[0].B;
                    _lastMode = mode;
                    if (brightness.HasValue) _brightness = brightness.Value;
                    if (speed.HasValue) _speed = speed.Value;
                    snap = CaptureLightingSnapshotLocked(mode);
                }
                QueueLightingTask(() => Apply4ZoneLightingCore(snap));
            }
        }

        public void Set3ZoneColors(Color zone1, Color zone2, Color zone3, int mode = 0)
        {
            if (Keyboard.ZoneCount != 4) return;
            var zones4 = new Color[] { zone1, zone2, zone2, zone3 };
            Set4ZoneColors(zones4, mode);
        }

        public void SetBrightness(byte brightness)
        {
            if (!Keyboard.SupportsBrightness || brightness > 100) return;
            LightingSnapshot snap;
            lock (_lightingLock)
            {
                _brightness = brightness;
                snap = CaptureLightingSnapshotLocked();
            }

            QueueLightingTask(() =>
            {
                if (snap.Mode == 0)
                    Apply4ZoneLightingCore(snap);
                else
                    ApplyLightingModeCore(snap);
            });
        }

        public void SetSpeed(byte speed)
        {
            if (!Keyboard.SupportsEffectSpeed || speed is < 1 or > 9) return;
            LightingSnapshot snap;
            lock (_lightingLock)
            {
                _speed = Math.Clamp(speed, (byte)1, (byte)9);
                snap = CaptureLightingSnapshotLocked();
            }
            QueueLightingTask(() =>
            {
                if (snap.Mode == 0)
                    Apply4ZoneLightingCore(snap);
                else
                    ApplyLightingModeCore(snap);
            });
        }

        public void SetDirection(byte direction)
        {
            if (!Keyboard.SupportsRgb || direction > 1) return;
            LightingSnapshot snap;
            lock (_lightingLock)
            {
                _direction = direction;
                if (_lastMode == 0) return; // Direction does not apply to static mode.
                snap = CaptureLightingSnapshotLocked();
            }
            QueueLightingTask(() => ApplyLightingModeCore(snap));
        }

        public void SetKeyboardColor(Color c, int mode = 0)
        {
            if (!Keyboard.SupportsRgb || Keyboard.Effects?.Contains(mode) != true) return;
            LightingSnapshot snap;
            lock (_lightingLock)
            {
                _lastR = c.R; _lastG = c.G; _lastB = c.B;
                _lastMode = mode;
                for (int i = 0; i < Keyboard.ZoneCount; i++) _zoneColors[i] = c;
                snap = CaptureLightingSnapshotLocked(mode);
            }

            QueueLightingTask(() => Apply4ZoneLightingCore(snap));
        }

        public void SetStaticColor(byte r, byte g, byte b, byte brightness)
        {
            if (!Keyboard.SupportsRgb || Keyboard.Effects?.Contains(0) != true || brightness > 100) return;
            LightingSnapshot snap;
            lock (_lightingLock)
            {
                _brightness = brightness;
                _lastR = r; _lastG = g; _lastB = b;
                _lastMode = 0;
                var c = Color.FromArgb(r, g, b);
                for (int i = 0; i < Keyboard.ZoneCount; i++) _zoneColors[i] = c;
                snap = CaptureLightingSnapshotLocked(0);
            }
            QueueLightingTask(() => Apply4ZoneLightingCore(snap));
        }

        public void SetKeyboardOff()
        {
            if (!Keyboard.SupportsRgb || Keyboard.Effects?.Contains(8) != true) return; // Binary power uses the explicit keyboard controller.
            LightingSnapshot snap;
            lock (_lightingLock)
            {
                _brightness = 0;
                _lastMode = 8;
                snap = CaptureLightingSnapshotLocked(8);
            }
            QueueLightingTask(() => ApplyLightingModeCore(snap));
        }

        public void ApplyLightingSynchronous(Color[] zones, int mode = 0, byte brightness = 100, byte speed = 5)
        {
            if (!Keyboard.SupportsRgb || Keyboard.Effects?.Contains(mode) != true || brightness > 100 || speed is < 1 or > 9) return;
            if (zones != null && zones.Length >= Keyboard.ZoneCount)
            {
                LightingSnapshot snap;
                lock (_lightingLock)
                {
                    for (int i = 0; i < Keyboard.ZoneCount; i++) _zoneColors[i] = zones[i];
                    _lastR = zones[0].R; _lastG = zones[0].G; _lastB = zones[0].B;
                    _lastMode = mode;
                    _brightness = brightness;
                    _speed = Math.Clamp(speed, (byte)1, (byte)9);
                    _pendingLightingAction = null;
                    snap = CaptureLightingSnapshotLocked(mode);
                }
                lock (HardwareWriteGate.CommandLock) Apply4ZoneLightingCore(snap);
            }
        }

        private void ApplyLightingModeCore(LightingSnapshot snap)
        {
            int mode = snap.Mode;
            if (!Keyboard.SupportsRgb || Keyboard.Effects?.Contains(mode) != true) return;
            if (mode == 0)
            {
                Apply4ZoneLightingCore(snap);
                return;
            }
            byte[] payload = new byte[16];
            payload[0] = (byte)(mode == 8 ? 0 : mode);
            payload[1] = (byte)(mode == 8 ? 0 : snap.Speed);
            payload[2] = (byte)(mode == 8 ? 0 : snap.Brightness);
            payload[3] = 0;
            payload[4] = (byte)(snap.Direction + 1);
            payload[5] = snap.R;
            payload[6] = snap.G;
            payload[7] = snap.B;
            payload[8] = 0x03;
            payload[9] = (byte)(mode == 8 ? 0 : 1);
            if (!SendLedCommand(payload)) return;

            SyncLightingProfileIni();
        }


        private void Apply4ZoneLightingCore(LightingSnapshot snap)
        {
            int mode = snap.Mode;
            if (!Keyboard.SupportsRgb || Keyboard.Effects?.Contains(mode) != true) return;
            // Step 1 (Static mode): Arm zone enable bitmask via SetGamingLED (SMBIOS Type-172 sized)
            if (mode == 0 && !SendGamingLedZoneMask(snap.ZoneColors)) return;

            // Step 2: Send backlight mode & brightness configuration to controller
            byte[] payload = new byte[16];
            payload[0] = (byte)(mode == 8 ? 0 : mode);
            payload[1] = (byte)(mode is 0 or 8 ? 0 : snap.Speed);
            payload[2] = (byte)(mode == 8 ? 0 : snap.Brightness);
            payload[3] = 0;
            payload[4] = (byte)(mode == 0 ? 0 : snap.Direction + 1);
            payload[5] = snap.ZoneColors[0].R;
            payload[6] = snap.ZoneColors[0].G;
            payload[7] = snap.ZoneColors[0].B;
            payload[8] = 0x03;
            payload[9] = (byte)(mode == 8 ? 0 : 1);
            if (!SendLedCommand(payload)) return;

            if (mode == 0)
            {
                // Step 3: In static 4-zone mode, apply individual physical zone colors AFTER SetGamingKBBacklight
                // with OEM driver 30ms inter-zone sleep so the EC controller does NOT overwrite per-zone colors
                if (_testIo == null) Thread.Sleep(30);
                for (int z = 0; z < Keyboard.ZoneCount; z++)
                {
                    ApplyZoneLightingCore(z, snap.ZoneColors[z]);
                    if (_testIo == null) Thread.Sleep(30);
                }
            }

            SyncLightingProfileIni();
        }

        public void SyncLightingProfileIni() { /* Firmware readback is unavailable; do not overwrite OEM profiles. */ }

        #region Chassis / Rear Cover Logo Lighting (PHN18-71 eclogo)

        private readonly object _chassisLogoLock = new();
        private ChassisLogoState _lastChassisLogoState = new(false, ChassisLogoMode.Off, 0, 174, 255, 100, 1);

        public ChassisLightingCapabilities ChassisLighting => Capabilities.ChassisLighting;
        public bool SupportsChassisLogo => Capabilities.SupportsChassisLogo;

        internal static byte MapChassisLogoBehaviorCode(ChassisLogoMode mode, bool enabled) => !enabled || mode == ChassisLogoMode.Off
            ? (byte)0
            : mode switch
            {
                ChassisLogoMode.Static => (byte)1,
                ChassisLogoMode.Breathing => (byte)3,
                ChassisLogoMode.Neon => (byte)4,
                _ => (byte)0
            };

        internal static ChassisLogoMode MapBehaviorCodeToChassisLogoMode(byte realMode) => realMode switch
        {
            1 => ChassisLogoMode.Static,
            3 => ChassisLogoMode.Breathing,
            4 => ChassisLogoMode.Neon,
            _ => ChassisLogoMode.Off
        };

        public HardwareOperationResult SetChassisLogo(bool enabled, ChassisLogoMode mode, Color color, byte brightness = 100, byte speed = 1)
        {
            bool valid = brightness <= 100 && speed <= 9 && Enum.IsDefined(mode);
            return Write(HardwareFeature.ChassisLogo, valid, () =>
            {
                ChassisLogoMode effectiveMode = enabled ? mode : ChassisLogoMode.Off;
                byte effectiveBrightness = effectiveMode == ChassisLogoMode.Off ? (byte)0 : brightness;
                byte effectiveSpeed = effectiveMode is ChassisLogoMode.Static or ChassisLogoMode.Off
                    ? (byte)0
                    : Math.Clamp(speed, (byte)1, (byte)9);
                byte realMode = MapChassisLogoBehaviorCode(effectiveMode, enabled);

                ulong colorInput = 1UL
                    | ((ulong)color.R << 8)
                    | ((ulong)color.G << 16)
                    | ((ulong)color.B << 24)
                    | ((ulong)effectiveBrightness << 32)
                    | ((ulong)effectiveSpeed << 40);

                if (!SendCommand("SetGamingLEDColor", colorInput).success)
                    return new("failed", "EC Logo color command (SetGamingLEDColor) failed.", "wmi-command-rejected", HardwareFeature.ChassisLogo);

                ulong behaviorInput = ((ulong)realMode << 16) | 1UL;
                if (!SendCommand("SetGamingLEDBehavior", behaviorInput).success)
                    return new("failed", "EC Logo behavior command (SetGamingLEDBehavior) failed.", "wmi-command-rejected", HardwareFeature.ChassisLogo);

                if (_testIo == null) Thread.Sleep(30);

                lock (_chassisLogoLock)
                    _lastChassisLogoState = new(enabled && effectiveMode != ChassisLogoMode.Off, effectiveMode, color.R, color.G, color.B, effectiveBrightness, effectiveSpeed);

                if (Capabilities.ChassisLighting.CanVerify)
                {
                    var readback = GetChassisLogoState();
                    if (readback != null)
                    {
                        bool expectedEnabled = enabled && effectiveMode != ChassisLogoMode.Off;
                        bool matches = readback.Enabled == expectedEnabled &&
                                       readback.Mode == effectiveMode &&
                                       readback.Red == color.R &&
                                       readback.Green == color.G &&
                                       readback.Blue == color.B &&
                                       readback.Brightness == effectiveBrightness &&
                                       (effectiveMode is ChassisLogoMode.Static or ChassisLogoMode.Off || readback.Speed == effectiveSpeed);
                        return matches
                            ? new("confirmed", "Chassis logo lighting state confirmed by hardware.", "confirmed", HardwareFeature.ChassisLogo)
                            : new("failed", "Chassis logo readback differs from requested state.", "readback-mismatch", HardwareFeature.ChassisLogo);
                    }
                }

                return new("unverified", "Chassis logo lighting command acknowledged; firmware readback is unavailable.", "readback-unavailable", HardwareFeature.ChassisLogo);
            });
        }

        private ChassisLogoState GetLastChassisLogoState() { lock (_chassisLogoLock) return _lastChassisLogoState; }

        public bool SetChassisLogoOn(Color color, byte brightness = 100)
        {
            var last = GetLastChassisLogoState();
            return SetChassisLogo(true, last.Mode == ChassisLogoMode.Off ? ChassisLogoMode.Static : last.Mode, color, brightness, last.Speed).Accepted;
        }

        public bool SetChassisLogoOff()
        {
            var last = GetLastChassisLogoState();
            return SetChassisLogo(false, ChassisLogoMode.Off, Color.FromArgb(last.Red, last.Green, last.Blue), 0, 0).Accepted;
        }

        public bool SetChassisLogoColor(Color color, byte brightness = 100)
        {
            var last = GetLastChassisLogoState();
            return SetChassisLogo(true, last.Mode == ChassisLogoMode.Off ? ChassisLogoMode.Static : last.Mode, color, brightness, last.Speed).Accepted;
        }

        public bool SetChassisLogoBrightness(byte brightness)
        {
            var last = GetLastChassisLogoState();
            return SetChassisLogo(brightness > 0, brightness > 0 ? (last.Mode == ChassisLogoMode.Off ? ChassisLogoMode.Static : last.Mode) : ChassisLogoMode.Off,
                Color.FromArgb(last.Red, last.Green, last.Blue), brightness, last.Speed).Accepted;
        }

        public bool SetChassisLogoMode(ChassisLogoMode mode, Color color, byte brightness = 100, byte speed = 1) =>
            SetChassisLogo(mode != ChassisLogoMode.Off, mode, color, brightness, speed).Accepted;

        public ChassisLogoState? GetChassisLogoState()
        {
            if (!Capabilities.ChassisLighting.Supported) return null;
            if (!Capabilities.ChassisLighting.CanVerify) return GetLastChassisLogoState();

            var (behaviorOk, behaviorOut) = ReadGamingWmi("GetGamingLEDBehavior", 1UL);
            if (!behaviorOk) return null;
            byte realMode = (byte)((behaviorOut >> 16) & 0xFF);
            var mode = MapBehaviorCodeToChassisLogoMode(realMode);

            var (colorOk, colorOut) = ReadGamingWmi("GetGamingLEDColor", 1UL);
            var last = GetLastChassisLogoState();
            if (!colorOk)
            {
                var partial = new ChassisLogoState(mode != ChassisLogoMode.Off, mode, last.Red, last.Green, last.Blue, last.Brightness, last.Speed);
                lock (_chassisLogoLock) _lastChassisLogoState = partial;
                return partial;
            }

            byte r = (byte)((colorOut >> 8) & 0xFF);
            byte g = (byte)((colorOut >> 16) & 0xFF);
            byte b = (byte)((colorOut >> 24) & 0xFF);
            byte brightness = Math.Min((byte)((colorOut >> 32) & 0xFF), (byte)100);
            byte speed = Math.Min((byte)((colorOut >> 40) & 0xFF), (byte)9);
            var state = new ChassisLogoState(mode != ChassisLogoMode.Off, mode, r, g, b, brightness, speed);
            lock (_chassisLogoLock) _lastChassisLogoState = state;
            return state;
        }

        #endregion

        #region EC Rear Lightbar (0x10) & NitroSense 3 Group Color

        public bool SupportsLightbar => Capabilities.SupportsLightbar;

        public HardwareOperationResult SetRearLightbar(byte mode, byte speed, byte brightness, byte direction, Color color, byte zoneGroup = 1, int ledCount = 4)
        {
            bool valid = mode <= 7 && speed <= 9 && brightness <= 100 && direction <= 1 && zoneGroup is 1 or 2 or 4 or 8 && ledCount is >= 1 and <= 8;
            return Write(HardwareFeature.Lightbar, valid, () =>
            {
                var smbios172 = _testIo != null ? _discovery?.SmbiosType172Version : (_discovery?.SmbiosType172Version ?? CachedSmbiosType172.Value.Version);
                bool is2024Plus = DynamicDeviceProfileCatalog.TryGetModel(Capabilities.Identity.NormalizedModel)?.Is2024PlusChassis == true || Capabilities.SupportsEcLogo;
                int len = ResolveSetGamingLedPayloadLength(smbios172, is2024Plus);
                if (len == 8)
                {
                    if (!SendCommand("SetGamingLED", 0xFFF5000000000010UL).success)
                        return new("failed", "EC Lightbar SetGamingLED scalar command failed.", "wmi-command-rejected", HardwareFeature.Lightbar);
                }
                else
                {
                    byte[] ledPayload = new byte[len];
                    ledPayload[0] = 0x10;
                    int zoneIdx = zoneGroup switch { 1 => 0, 2 => 1, 4 => 2, _ => 3 };
                    if (len == 12)
                    {
                        for (int i = 6; i <= 9; i++) ledPayload[i] = 0xFF;
                        byte mask = 0;
                        for (int i = 0; i < Math.Min(ledCount, 4); i++) mask |= (byte)(1 << (2 * i));
                        ledPayload[6 + zoneIdx] = mask;
                    }
                    else
                    {
                        for (int i = 6; i <= 13; i++) ledPayload[i] = 0xFF;
                        ushort mask = 0;
                        for (int i = 0; i < Math.Min(ledCount, 8); i++) mask |= (ushort)(1 << (2 * i));
                        ledPayload[6 + zoneIdx * 2] = (byte)(mask & 0xFF);
                        ledPayload[7 + zoneIdx * 2] = (byte)((mask >> 8) & 0xFF);
                    }
                    if (!SendLightbarLedRaw(ledPayload))
                        return new("failed", "EC Lightbar SetGamingLED(0x10) failed.", "wmi-command-rejected", HardwareFeature.Lightbar);
                }

                byte[] blPayload = new byte[16];
                blPayload[0] = mode;
                blPayload[1] = mode == 0 ? (byte)0 : Math.Clamp(speed, (byte)1, (byte)9);
                blPayload[2] = brightness;
                blPayload[4] = (byte)(mode == 0 ? 0 : direction + 1);
                blPayload[5] = color.R;
                blPayload[6] = color.G;
                blPayload[7] = color.B;
                blPayload[8] = 0x03;
                blPayload[9] = 0x02; // Lightbar target
                if (!SendLightbarBacklightRaw(blPayload))
                    return new("failed", "EC Lightbar SetGamingKBBacklight(target=2) failed.", "wmi-command-rejected", HardwareFeature.Lightbar);

                if (mode == 0)
                {
                    if (_testIo == null) Thread.Sleep(30);
                    for (int k = 1; k <= ledCount; k++)
                    {
                        ulong ledInput = (1UL << (39 + k)) | ((ulong)color.B << 8) | ((ulong)color.G << 16) | ((ulong)color.R << 24) | ((ulong)zoneGroup << 32);
                        if (!SendCommand("SetGamingRgbKb", ledInput).success)
                            return new("failed", $"EC Lightbar SetGamingRgbKb failed at LED {k}.", "wmi-command-rejected", HardwareFeature.Lightbar);
                        if (_testIo == null) Thread.Sleep(30);
                    }
                }

                return Acknowledged(true);
            });
        }

        private bool SendLightbarLedRaw(byte[] payload)
        {
            if (_disposed || payload.Length is not (12 or 16) || payload[0] != 0x10) return false;
            if (!HardwareWriteGate.InScope(HardwareFeature.Lightbar, "acer-wmi-lightbar")) return false;
            if (_testIo != null) return _testIo.SendGamingLed(payload);
            lock (_lock)
            {
                try
                {
                    var obj = GetWmiObject();
                    if (obj == null) return false;
                    using var inParams = obj.GetMethodParameters("SetGamingLED");
                    inParams["gmInput"] = payload;
                    using var outParams = obj.InvokeMethod("SetGamingLED", inParams, new InvokeMethodOptions { Timeout = TimeSpan.FromSeconds(2) });
                    return outParams?["gmOutput"] != null && (Convert.ToUInt64(outParams["gmOutput"]) & 0xFF) == 0;
                }
                catch { InvalidateCache(); return false; }
            }
        }

        private bool SendLightbarBacklightRaw(byte[] payload)
        {
            if (_disposed || payload.Length != 16 || payload[9] != 0x02) return false;
            if (!HardwareWriteGate.InScope(HardwareFeature.Lightbar, "acer-wmi-lightbar")) return false;
            if (_testIo != null) return _testIo.SendLighting(payload);
            lock (_lock)
            {
                try
                {
                    var obj = GetWmiObject();
                    if (obj == null) return false;
                    using var inParams = obj.GetMethodParameters("SetGamingKBBacklight");
                    inParams["gmInput"] = payload;
                    using var outParams = obj.InvokeMethod("SetGamingKBBacklight", inParams, new InvokeMethodOptions { Timeout = TimeSpan.FromSeconds(2) });
                    return outParams?["gmOutput"] != null && (Convert.ToUInt64(outParams["gmOutput"]) & 0xFF) == 0;
                }
                catch { InvalidateCache(); return false; }
            }
        }

        public HardwareOperationResult SetNitroGroupColor(byte groupIndex, Color color) => Write(HardwareFeature.Rgb, groupIndex <= 3, () =>
        {
            ulong packed = NitroSense3Protocol.PackGroupColor(groupIndex, color.R, color.G, color.B);
            if (_testIo != null)
            {
                ulong? testReply = _testIo.SendNitroSense(NitroSense3Protocol.CmdGamingLedGroupColorSet, packed, true);
                return Acknowledged(testReply.HasValue && (testReply.Value & 0xFF) == 0);
            }
            ulong? reply = NitroSense3Protocol.Exchange(NitroSense3Protocol.CmdGamingLedGroupColorSet, packed, true).GetAwaiter().GetResult();
            return Acknowledged(reply.HasValue && (reply.Value & 0xFF) == 0);
        });

        #endregion


        #endregion

        private void SyncWindowsPowerMode(byte acerMode)
        {
            try
            {
                Guid overlay = acerMode switch
                {
                    0x00 or 0x06 => OVERLAY_EFFICIENCY,
                    0x04 or 0x05 => OVERLAY_PERFORMANCE,
                    _ => OVERLAY_BALANCED
                };
                PowerSetActiveOverlayScheme(overlay);
            }
            catch { }
        }

        private static bool TryReadWindowsPowerOverlay(out Guid overlay)
        {
            overlay = default;
            try { return PowerGetActualOverlayScheme(out overlay) == 0; }
            catch { return false; }
        }

        private static HardwareOperationResult ApplyWindowsPowerOverlay(byte mode)
        {
            Guid wanted = mode switch { 0 => OVERLAY_EFFICIENCY, 4 => OVERLAY_PERFORMANCE, _ => OVERLAY_BALANCED };
            if (PowerSetActiveOverlayScheme(wanted) != 0) return new("failed", "Windows rejected the requested power mode.");
            return TryReadWindowsPowerOverlay(out var actual) && actual == wanted
                ? new("confirmed", "Windows power mode confirmed. No Acer thermal-profile command was sent.")
                : new("unverified", "Windows accepted the power mode, but readback did not confirm it.");
        }

        // ============================================================================================
        // SECTION 4: BATTERY HEALTH & 80% CHARGE LIMITER
        // ============================================================================================

        /// <summary>
        /// [TRIGGER]     : User clicks "80% Battery Limit" toggle in UI
        /// [HARDWARE I/O]: Invokes ACPI WMI SetBatteryHealthControl(uFunctionStatus=1) with status readback
        /// [EFFECT]      : Embedded Controller and battery charger IC cap charging circuit at 80% capacity
        /// </summary>
        public bool SetBatteryChargeLimit(bool enable, bool startServices = false)
        {
            HardwareOperationResult Finish(string status, string message)
            {
                lock (_probeLock)
                    if (_cachedCapabilities != null) _cachedCapabilities = _cachedCapabilities with { BatteryLimitEnabled = status == "confirmed" ? enable : null };
                return new(status, message);
            }
            var result = Write(HardwareFeature.BatteryLimit, true, () =>
            {
                if (_testIo != null)
                {
                    if (!_testIo.SetBatteryLimit(enable)) return new("failed", "Battery command rejected.");
                    return _testIo.ReadBatteryLimit() == enable ? Finish("confirmed", "Battery state confirmed.") : Finish("unverified", "Battery state unverified.");
                }
                using var searcher = new ManagementObjectSearcher(new ManagementScope(@"root\WMI"), new ObjectQuery("SELECT * FROM BatteryControl"),
                    new System.Management.EnumerationOptions { Timeout = TimeSpan.FromSeconds(2) });
                using var results = searcher.Get();
                using var iterator = results.GetEnumerator();
                if (!iterator.MoveNext() || iterator.Current is not ManagementObject obj) return new("failed", "Battery interface unavailable.");
                using (obj)
                using (var args = obj.GetMethodParameters("SetBatteryHealthControl"))
                {
                    args["uBatteryNo"] = (byte)1; args["uFunctionMask"] = (byte)1;
                    args["uFunctionStatus"] = (byte)(enable ? 1 : 0); args["uReservedIn"] = new byte[5];
                    using var reply = obj.InvokeMethod("SetBatteryHealthControl", args, new InvokeMethodOptions { Timeout = TimeSpan.FromSeconds(2) });
                    bool retOk = reply?["uReturn"] switch
                    {
                        byte[] bytes => bytes.Length > 0 && bytes.All(b => b == 0),
                        null => false,
                        var scalar => Convert.ToUInt16(scalar) == 0
                    };
                    if (!retOk) return new("failed", "Battery command rejected.");
                }
                return TryReadBatteryLimit(out var actual) && actual == enable
                    ? Finish("confirmed", "Charge-limit state confirmed by BatteryControl.")
                    : Finish("unverified", "Battery command acknowledged, but charge-limit state could not be confirmed.");
            });
            return result.Confirmed;
        }
        public bool IsBatteryControlSupported() => Capabilities.SupportsBatteryControl;


        // ============================================================================================
        // SECTION 5: GPU MUX SWITCH, LCD OVERDRIVE, STARTUP SOUND & USB CHARGING
        // ============================================================================================

        #region Hardware Features (GPU MUX, LCD Overdrive, Backlight Sleep, Windows Key Lock)

        /// <summary>
        /// [TRIGGER]     : Dashboard initialization / polling
        /// [HARDWARE I/O]: Queries AASSvc TCP 46933 (packet 101)
        /// [EFFECT]      : Reads active GPU MUX state: 0 = Optimus (Hybrid), 1 = Discrete GPU, 2 = Auto
        /// </summary>
        public async Task<int?> GetGpuModeAsync()
        {
            if (_testIo == null)
            {
                int? agentMode = await AcerAgentClient.GetGpuModeAsync();
                if (agentMode.HasValue) return agentMode;
            }
            if (Capabilities.Results.TryGetValue(HardwareFeature.GpuMux, out var mux) && mux.Backend == "acer-wmi-mux")
            {
                ulong? raw = ReadGamingMiscSetting(0x02);
                if (raw.HasValue && (raw.Value & 0xFF) == 0 && ((raw.Value >> 8) & 0xFF) is >= 1 and <= 3)
                    return (int)((raw.Value >> 8) & 0xFF) - 1;
                if (Capabilities.Identity.GpuNames.Any(g => g.Contains("NVIDIA", StringComparison.OrdinalIgnoreCase)))
                {
                    bool hasIgpu = Capabilities.Identity.GpuNames.Any(g =>
                        g.Contains("Intel", StringComparison.OrdinalIgnoreCase) ||
                        g.Contains("AMD", StringComparison.OrdinalIgnoreCase));
                    return hasIgpu ? AcerAgentClient.GPU_MODE_OPTIMUS : AcerAgentClient.GPU_MODE_DISCRETE;
                }
            }
            return null;
        }

        /// <summary>
        /// [TRIGGER]     : Probing GPU MUX capability at boot
        /// [HARDWARE I/O]: Queries AASSvc TCP 46933 for supported modes bitmask
        /// [EFFECT]      : Bit 0 = Optimus, Bit 1 = Discrete, Bit 2 = Auto
        /// </summary>
        public Task<int> GetGpuModeCapabilityAsync() => Task.FromResult(Capabilities.GpuModeMask);


        /// <summary>
        /// [TRIGGER]     : User selects GPU Working Mode (Optimus, Discrete, Auto)
        /// [HARDWARE I/O]: Dual-dispatches to Acer OEM Agent Service and ACPI Feature ID 0x02
        /// [EFFECT]      : Writes MUX mode into BIOS NVRAM (takes effect after system reboot)
        /// </summary>
        private int? _pendingGpuMode;

        public Task<bool> SetGpuModeAsync(int mode)
        {
            var result = Write(HardwareFeature.GpuMux, mode is >= 0 and <= 2, () =>
            {
                var caps = Capabilities;
                if ((caps.GpuModeMask & (1 << mode)) == 0)
                    return new("failed", $"GPU mode {mode} is not supported by the current MUX mask.", "invalid-parameter", HardwareFeature.GpuMux);
                if (caps.Results[HardwareFeature.GpuMux].Backend == "acer-wmi-mux")
                {
                    ulong gmInput = ((ulong)(mode + 1) << 8) | 0x02UL;
                    if (!SendCommand("SetGamingMiscSetting", gmInput).success)
                        return new("failed", "GPU mode WMI request rejected.");
                    _pendingGpuMode = mode;
                    lock (_probeLock)
                        if (_cachedCapabilities != null) _cachedCapabilities = _cachedCapabilities with { PendingGpuMode = mode, GpuMuxRebootRequired = true };
                    return new("unverified", "GPU mode written to ACPI WMI (subfunction 0x02); restart Windows to apply.", "pending-reboot", HardwareFeature.GpuMux);
                }
                if (_testIo != null)
                {
                    if (!_testIo.SetGpuMode(mode)) return new("failed", "GPU mode rejected.");
                    _pendingGpuMode = mode;
                    lock (_probeLock)
                        if (_cachedCapabilities != null) _cachedCapabilities = _cachedCapabilities with { PendingGpuMode = mode, GpuMuxRebootRequired = true };
                    return new("unverified", "GPU mode set; restart Windows to apply.", "pending-reboot", HardwareFeature.GpuMux);
                }
                bool agentOk = AcerAgentClient.SetGpuModeAsync(mode).GetAwaiter().GetResult();
                if (!agentOk) return new("failed", "GPU mode request failed. No alternate firmware command was sent.");
                _pendingGpuMode = mode;
                lock (_probeLock)
                    if (_cachedCapabilities != null) _cachedCapabilities = _cachedCapabilities with { PendingGpuMode = mode, GpuMuxRebootRequired = true };
                return new("unverified", "GPU mode request acknowledged; restart Windows to apply.", "pending-reboot", HardwareFeature.GpuMux);
            });
            return Task.FromResult(result.Accepted);
        }


        /// <summary>
        /// [TRIGGER]     : User toggles LCD Overdrive (3ms response time)
        /// [HARDWARE I/O]: Single-transport dispatch via AASSvc LCD_OVERDRIVE or SetGamingProfile(0x10)
        /// [EFFECT]      : Embedded Controller sets panel overdrive voltage to eliminate ghosting
        /// </summary>
        public bool SetLcdOverdrive(bool enable) => Write(HardwareFeature.LcdOverdrive, true, () =>
        {
            ulong payload = (enable ? (1UL << 48) : 0UL) | 0x10UL;
            if (_testIo != null)
                return Acknowledged(SendCommand("SetGamingProfile", payload).success);

            if (Capabilities.Services.TryGetValue("AASSvc", out var aas) && aas is { Exists: true, Running: true, Trusted: true, InterfaceWorking: true } &&
                VerifiedAcerProtocol.ReviewedService(aas) && ServiceStillMatches("AASSvc"))
            {
                bool agentOk = false;
                try { agentOk = AcerAgentClient.SetLcdOverdriveAsync(enable).GetAwaiter().GetResult(); } catch { }
                if (!agentOk) return new("failed", "AASSvc LCD_OVERDRIVE command failed.");
                bool? readback = ReadLcdOverdrive();
                return readback == enable
                    ? new("confirmed", "LCD Overdrive state confirmed by hardware.")
                    : new("unverified", "Command acknowledged; firmware state readback is unavailable.");
            }

            return Acknowledged(SendCommand("SetGamingProfile", payload).success);
        }).Accepted;

        public bool? ReadLcdOverdrive()
        {
            if (_testIo != null) return null;
            if (Capabilities.Services.TryGetValue("AASSvc", out var aas) && aas is { Exists: true, Running: true, Trusted: true, InterfaceWorking: true } &&
                VerifiedAcerProtocol.ReviewedService(aas))
            {
                try
                {
                    var task = AcerAgentClient.GetLcdOverdriveAsync();
                    if (task.Wait(150) && task.Result.HasValue) return task.Result.Value;
                }
                catch { }
            }
            ulong? apge = NitroSense3Protocol.ExchangeDirect(20, 0x0A, false);
            if (apge.HasValue && (apge.Value & 0xFF) == 0)
                return ((apge.Value >> 8) & 0xFF) != 0;
            ulong? reply = ReadGamingProfileRaw(0);
            return reply.HasValue && (reply.Value & 0xFF) == 0 ? ((reply.Value >> 48) & 0xFF) == 1 : null;
        }

        public bool SetBootSound(bool enable) => Write(HardwareFeature.BootSound, true, () =>
        {
            if (_testIo != null)
                return Acknowledged(SendCommand("SetGamingMiscSetting", 0x06UL | (enable ? 0x100UL : 0UL)).success);

            if (Capabilities.Services.TryGetValue("AASSvc", out var aas) && aas is { Exists: true, Running: true, Trusted: true, InterfaceWorking: true } &&
                VerifiedAcerProtocol.ReviewedService(aas) && ServiceStillMatches("AASSvc"))
            {
                bool agentOk = false;
                try { agentOk = AcerAgentClient.SetBootSoundAsync(enable).GetAwaiter().GetResult(); } catch { }
                if (!agentOk) return new("failed", "AASSvc BOOT_SOUND command failed.");
                try
                {
                    var task = AcerAgentClient.GetBootSoundAsync();
                    if (task.Wait(200) && task.Result.HasValue && task.Result.Value == enable)
                        return new("confirmed", "Startup sound state confirmed by hardware.");
                }
                catch { }
                return new("unverified", "Command acknowledged; firmware state readback is unavailable.");
            }

            // Single-selected-protocol rule: WMI subfunction 0x06 when AASSvc is unavailable.
            bool wmiOk = SendCommand("SetGamingMiscSetting", 0x06UL | (enable ? 0x100UL : 0UL)).success;
            return Acknowledged(wmiOk);
        }).Accepted;


        public bool GetBootSound()
        {
            if (_testIo != null) return false;
            try
            {
                ulong? raw = ReadGamingMiscSetting(0x06);
                if (raw.HasValue && (raw.Value & 0xFF) == 0) return ((raw.Value >> 8) & 0xFF) == 1;
            }
            catch { }
            try
            {
                var task = AcerAgentClient.GetBootSoundAsync();
                if (task.Wait(150) && task.Result.HasValue)
                {
                    return task.Result.Value;
                }
            }
            catch { }

            try
            {
                using var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"SOFTWARE\PredatorControl");
                if (key?.GetValue("BootSound") is int val) return val == 1;
            }
            catch { }
            return false;
        }

        /// <summary>
        /// [TRIGGER]     : User toggles "Power-off USB Charging" and selects safety cutoff percentage
        /// [HARDWARE I/O]: Single-transport dispatch via APGeAction.SetFunction(0x04) when readable, or SetGamingMiscSetting (0x0C/0x0D)
        /// [EFFECT]      : Embedded Controller energizes designated high-power USB port while laptop is off/sleeping
        /// </summary>
        public bool SetUsbCharging(bool enable, int cutoffPercent = 10) => Write(HardwareFeature.UsbCharging,
            cutoffPercent is 10 or 20 or 30, () =>
            {
                if (_testIo != null)
                {
                    bool testState = SendCommand("SetGamingMiscSetting", ((enable ? 1UL : 0UL) << 32) | 0x0CUL).success;
                    if (testState && enable)
                        SendCommand("SetGamingMiscSetting", ((ulong)cutoffPercent << 32) | 0x0DUL);
                    return Acknowledged(testState);
                }

                // Single-selected-protocol rule: prefer APGeAction when readable (supports readback), otherwise WMI SetGamingMiscSetting.
                if (TryGetApgeUsbCharging().HasValue)
                {
                    bool apgeOk = TrySetApgeUsbCharging(enable, cutoffPercent);
                    if (!apgeOk)
                        return new("failed", "Hardware command failed. State and saved preference were not confirmed.");
                    TrySyncQuickAccessUsbCharging(enable, cutoffPercent);
                    bool? readback = TryGetApgeUsbCharging();
                    return readback == enable
                        ? new("confirmed", "USB charging state confirmed by hardware.")
                        : new("unverified", "Command acknowledged; firmware state readback is unavailable.");
                }

                bool wmiState = SendCommand("SetGamingMiscSetting", ((enable ? 1UL : 0UL) << 32) | 0x0CUL).success;
                if (wmiState && enable)
                {
                    // Optional cutoff threshold; do not fail master state if EC does not expose 0x0D.
                    SendCommand("SetGamingMiscSetting", ((ulong)cutoffPercent << 32) | 0x0DUL);
                }
                if (wmiState)
                {
                    TrySyncQuickAccessUsbCharging(enable, cutoffPercent);
                    return new("unverified", "Command acknowledged; firmware state readback is unavailable.");
                }
                return new("failed", "Hardware command failed. State and saved preference were not confirmed.");
            }).Accepted;


        public int? GetUsbChargingCutoff()
        {
            if (_testIo != null)
            {
                ulong? testRaw = _testIo.ReadGamingMiscSetting(0x0D);
                if (testRaw.HasValue && (testRaw.Value & 0xFF) == 0)
                {
                    int pct = (int)((testRaw.Value >> 8) & 0xFF);
                    if (pct is 10 or 20 or 30) return pct;
                }
                return null;
            }
            ulong? raw = ReadGamingMiscSetting(0x0D);
            if (raw.HasValue && (raw.Value & 0xFF) == 0)
            {
                int pct = (int)((raw.Value >> 8) & 0xFF);
                if (pct is 10 or 20 or 30) return pct;
            }
            return null;
        }

        public bool SupportsStickyKey => Capabilities.SupportsStickyKey;

        public bool SetStickyKey(bool enable) => Write(HardwareFeature.StickyKey, true, () =>
        {
            if (_testIo != null) return Acknowledged(_testIo.SendWmi("STICKY_KEY", enable ? 1UL : 0UL).success);
            bool ok = AcerAgentClient.SetDeviceDataAsync("STICKY_KEY", new { status = enable ? 1 : 0 }).GetAwaiter().GetResult();
            if (!ok) return new("failed", "AASSvc STICKY_KEY command failed.");
            bool? actual = GetStickyKey();
            return actual == enable
                ? new("confirmed", "Sticky Key confirmed by AASSvc readback.")
                : actual.HasValue
                    ? new("failed", "Sticky Key readback differs from the requested state.", "readback-mismatch", HardwareFeature.StickyKey)
                    : new("unverified", "Sticky Key acknowledged; AASSvc readback is unavailable.", "readback-unavailable", HardwareFeature.StickyKey);
        }).Accepted;

        public bool? GetStickyKey()
        {
            if (_testIo != null || !Capabilities.SupportsStickyKey) return null;
            string? json = AcerAgentClient.GetDeviceDataAsync("STICKY_KEY").GetAwaiter().GetResult();
            return VerifiedAcerProtocol.ParseStatus(json, "STICKY_KEY");
        }

        public bool GetUsbCharging()
        {
            if (_testIo != null) return false;
            if (TryGetApgeUsbCharging() is bool liveState)
            {
                return liveState;
            }

            try
            {
                const string qaSettingsPath = @"C:\ProgramData\Acer\QA\settings.json";
                var fi = new FileInfo(qaSettingsPath);
                if (fi.Exists && (fi.Attributes & FileAttributes.ReparsePoint) == 0 &&
                    fi.Directory != null && (fi.Directory.Attributes & FileAttributes.ReparsePoint) == 0)
                {
                    string json = File.ReadAllText(qaSettingsPath);
                    using var doc = JsonDocument.Parse(json);
                    if (doc.RootElement.TryGetProperty("USBChargeSwitch", out var sw))
                    {
                        if (sw.ValueKind == JsonValueKind.True || sw.ValueKind == JsonValueKind.False)
                        {
                            return sw.GetBoolean();
                        }
                    }
                    if (doc.RootElement.TryGetProperty("USBChargeState", out var st))
                    {
                        int stVal = st.GetInt32();
                        bool val = stVal == 15;
                        return val;
                    }
                }
            }
            catch { }

            try
            {
                using var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"SOFTWARE\PredatorControl");
                if (key?.GetValue("UsbCharging") is int val) return val == 1;
            }
            catch { }
            return false;
        }

        private static ManagementObject? SelectActiveApgeAction(ManagementScope scope)
        {
            ManagementObject? targetObj = null;
            try
            {
                using (var searcher = new ManagementObjectSearcher(scope, new ObjectQuery("SELECT * FROM APGeAction"),
                    new System.Management.EnumerationOptions { Timeout = TimeSpan.FromSeconds(2) }))
                using (var rows = searcher.Get())
                {
                    foreach (ManagementObject row in rows)
                    {
                        if (targetObj == null)
                        {
                            targetObj = row;
                        }
                        else if (row["Active"] is bool act && act)
                        {
                            targetObj.Dispose();
                            targetObj = row;
                        }
                        else
                        {
                            row.Dispose();
                        }
                    }
                }

                if (targetObj == null)
                {
                    using var cls = new ManagementClass(scope, new ManagementPath("APGeAction"), null);
                    using var instances = cls.GetInstances();
                    foreach (ManagementObject row in instances)
                    {
                        if (targetObj == null)
                        {
                            targetObj = row;
                        }
                        else if (row["Active"] is bool act && act)
                        {
                            targetObj.Dispose();
                            targetObj = row;
                        }
                        else
                        {
                            row.Dispose();
                        }
                    }
                }

                return targetObj;
            }
            catch
            {
                targetObj?.Dispose();
                throw;
            }
        }

        private static bool TrySetApgeUsbCharging(bool enable, int cutoffPercent)
        {
            if (!HardwareWriteGate.InScope(HardwareFeature.UsbCharging, "acer-wmi-misc"))
            {
                return false;
            }

            try
            {
                var options = new ConnectionOptions
                {
                    EnablePrivileges = true,
                    Impersonation = ImpersonationLevel.Impersonate,
                    Authentication = AuthenticationLevel.PacketPrivacy,
                    Timeout = TimeSpan.FromSeconds(2)
                };
                var scope = new ManagementScope(@"\\.\root\WMI", options);
                scope.Connect();

                using var targetObj = SelectActiveApgeAction(scope);
                if (targetObj == null)
                {
                    return false;
                }

                using (var args = targetObj.GetMethodParameters("SetFunction"))
                {
                    // Verified from AcerQAAgent.exe (0x38B245: mov r15d, 1Fh; mov r13d, 0Fh; cmovnz r15d, r13d):
                    // byte 0 = 0x04 (USB Charge function), byte 1 = state (0x0F enabled, 0x1F disabled), byte 2 = cutoffPercent
                    ulong input = 0x04UL | ((enable ? 0x0FUL : 0x1FUL) << 8) | ((ulong)cutoffPercent << 16);
                    var propType = args.Properties["uiInput"]?.Type;
                    args["uiInput"] = propType == CimType.UInt32 ? (object)(uint)input : input;

                    using var reply = targetObj.InvokeMethod("SetFunction", args, new InvokeMethodOptions { Timeout = TimeSpan.FromSeconds(2) });
                    object? rawOut = null;
                    object? retVal = null;
                    if (reply != null)
                    {
                        foreach (PropertyData p in reply.Properties)
                        {
                            if (p.Name.Equals("uiOutput", StringComparison.OrdinalIgnoreCase))
                                rawOut = p.Value;
                            else if (p.Name.Equals("ReturnValue", StringComparison.OrdinalIgnoreCase))
                                retVal = p.Value;
                        }
                    }

                    bool methodOk = true;
                    if (rawOut != null)
                    {
                        ulong output = Convert.ToUInt64(rawOut);
                        methodOk = (output & 0xFF) == 0;
                    }
                    else if (retVal != null)
                    {
                        ulong ret = Convert.ToUInt64(retVal);
                        methodOk = ret == 0;
                    }
                    return methodOk;
                }
            }
            catch
            {
                return false;
            }
        }

        private static bool? TryGetApgeUsbCharging()
        {
            try
            {
                var options = new ConnectionOptions
                {
                    EnablePrivileges = true,
                    Impersonation = ImpersonationLevel.Impersonate,
                    Authentication = AuthenticationLevel.PacketPrivacy,
                    Timeout = TimeSpan.FromSeconds(2)
                };
                var scope = new ManagementScope(@"\\.\root\WMI", options);
                scope.Connect();

                using var targetObj = SelectActiveApgeAction(scope);
                if (targetObj == null) return null;

                using (var args = targetObj.GetMethodParameters("GetFunction"))
                {
                    ulong input = 0x04UL;
                    var propType = args.Properties["uiInput"]?.Type;
                    args["uiInput"] = propType == CimType.UInt32 ? (object)(uint)input : input;

                    using var reply = targetObj.InvokeMethod("GetFunction", args, new InvokeMethodOptions { Timeout = TimeSpan.FromSeconds(2) });
                    object? rawOut = null;
                    if (reply != null)
                    {
                        foreach (PropertyData p in reply.Properties)
                        {
                            if (p.Name.Equals("uiOutput", StringComparison.OrdinalIgnoreCase))
                            {
                                rawOut = p.Value;
                                break;
                            }
                        }
                    }
                    if (rawOut == null) return null;
                    ulong output = Convert.ToUInt64(rawOut);
                    if ((output & 0xFF) != 0) return null;
                    // Verified from AcerQAAgent.exe (0x38AEBC: cmp bl, 0Fh; sete r12b):
                    // state byte == 0x0F (15) means enabled; 0x1F (31) means disabled
                    return ((output >> 8) & 0xFF) == 0x0F;
                }
            }
            catch
            {
                return null;
            }
        }

        private static void TrySyncQuickAccessUsbCharging(bool enable, int cutoffPercent)
        {
            try
            {
                const string qaSettingsPath = @"C:\ProgramData\Acer\QA\settings.json";
                var fi = new FileInfo(qaSettingsPath);
                if (!fi.Exists || (fi.Attributes & FileAttributes.ReparsePoint) != 0) return;
                if (fi.Directory == null || (fi.Directory.Attributes & FileAttributes.ReparsePoint) != 0) return;

                string json = File.ReadAllText(qaSettingsPath);
                var dict = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(json);
                if (dict == null) return;
                var updated = new Dictionary<string, object>();
                foreach (var kv in dict)
                {
                    updated[kv.Key] = kv.Value;
                }
                updated["USBChargeState"] = enable ? 15 : 31;
                updated["USBChargeSwitch"] = enable;
                updated["USBChargeLimit"] = cutoffPercent;
                SafeFile.WriteText(qaSettingsPath, JsonSerializer.Serialize(updated, new JsonSerializerOptions { WriteIndented = true }));
            }
            catch
            {
            }
        }

        public bool GetBacklight30s() => KeyboardControl.State.IdleTimeout ?? true;

        public bool SetBacklight30s(bool enable) => KeyboardControl.Apply(null, enable).Confirmed;

        /// <summary>
        /// [TRIGGER]     : User toggles "Lock Windows &amp; Menu Keys" in UI, Tray, Jelli, or GameSync
        /// [HARDWARE I/O]: Single-transport dispatch via OEM Agent WIN_KEY (when AASSvc active), APGeAction.SetFunction(2), or SetGamingRgbKb
        /// [EFFECT]      : Locks/unlocks physical Windows &amp; Menu keys in keyboard controller firmware
        /// </summary>
        public bool SetWinKeyLock(bool lockKeys)
        {
            byte val = (byte)(lockKeys ? 0 : 3);
            ulong packed = 0x03UL | ((ulong)val << 8) | ((ulong)(byte)(0xFC - val) << 56);
            return Write(HardwareFeature.WinKey, true, () =>
            {
                if (_testIo != null)
                    return Acknowledged(SendCommand("SetGamingRgbKb", packed).success);

                // Single-selected-protocol rule: dispatch on one resolved transport without redundant multi-transport writes.
                if (Capabilities.Services.TryGetValue("AASSvc", out var aas) && aas is { Exists: true, Running: true, Trusted: true, InterfaceWorking: true } &&
                    VerifiedAcerProtocol.ReviewedService(aas) && ServiceStillMatches("AASSvc"))
                {
                    bool agentOk = false;
                    try { agentOk = AcerAgentClient.SetWinKeyLockAsync(lockKeys).GetAwaiter().GetResult(); }
                    catch { }
                    return Acknowledged(agentOk);
                }

                if (_discovery?.KeyboardConfigurationReadable == true)
                    return Acknowledged(TrySetApgeWinKey(lockKeys));

                return Acknowledged(SendWinKeyRgbKb(val, packed));
            }).Accepted;
        }

        private bool SendWinKeyRgbKb(byte val, ulong packed)
        {
            if (_disposed || !AuthorizeWmi("SetGamingRgbKb", packed)) return false;
            lock (_lock)
            {
                try
                {
                    var obj = GetWmiObject();
                    if (obj == null) return false;
                    using var inParams = obj.GetMethodParameters("SetGamingRgbKb");
                    if (inParams == null) return false;
                    if (inParams.Properties["gmInput"]?.IsArray == true)
                        inParams["gmInput"] = new byte[8] { 0x03, val, 0x00, 0x00, 0x00, 0x00, 0x00, (byte)(0xFC - val) };
                    else
                        inParams["gmInput"] = packed;

                    using var outParams = obj.InvokeMethod("SetGamingRgbKb", inParams, new InvokeMethodOptions { Timeout = TimeSpan.FromSeconds(2) });
                    if (outParams?["gmOutput"] == null) return false;
                    bool ok = (Convert.ToUInt64(outParams["gmOutput"]) & 0xFF) == 0;
                    if (ok) _consecutiveFailures = 0;
                    return ok;
                }
                catch
                {
                    InvalidateCache();
                    return false;
                }
            }
        }

        private static bool TrySetApgeWinKey(bool lockKeys)
        {
            if (!HardwareWriteGate.InScope(HardwareFeature.WinKey, "acer-wmi-winkey")) return false;
            try
            {
                using var searcher = new ManagementObjectSearcher(new ManagementScope(@"root\WMI"), new ObjectQuery("SELECT * FROM APGeAction"),
                    new System.Management.EnumerationOptions { Timeout = TimeSpan.FromSeconds(2) });
                using var rows = searcher.Get();
                using var iterator = rows.GetEnumerator();
                if (!iterator.MoveNext() || iterator.Current is not ManagementObject obj) return false;
                using (obj)
                using (var args = obj.GetMethodParameters("SetFunction"))
                {
                    ulong input = lockKeys ? 0x00000002UL : 0x01000002UL;
                    args["uiInput"] = args.Properties["uiInput"].Type == CimType.UInt32 ? (object)(uint)input : input;
                    using var reply = obj.InvokeMethod("SetFunction", args, new InvokeMethodOptions { Timeout = TimeSpan.FromSeconds(2) });
                    return reply?["uiOutput"] != null && (Convert.ToUInt64(reply["uiOutput"]) & 0xFF) == 0;
                }
            }
            catch { return false; }
        }


        #endregion

        #region Hardware Capability & Diagnostic Probe

        private static readonly object IdentityLock = new();
        private static DeviceIdentity? _cachedIdentity;

        public static DeviceIdentity GetSystemIdentity()
        {
            lock (IdentityLock)
            {
                return _cachedIdentity ??= DeviceDetector.Read();
            }
        }

        internal static DeviceIdentity RefreshSystemIdentity()
        {
            lock (IdentityLock)
            {
                return _cachedIdentity = DeviceDetector.Read();
            }
        }

        public string ExportDiagnosticReport()
        {
            var caps = Capabilities;
            var sample = GetAllSensors(IsOnAc);
            return CompatibilityDiagnostics.Export(caps, Updater.CurrentText,
                new { readOnlyProbe = _readOnly, wmiClass = _discovery?.WmiClass, methods = _discovery?.Methods, keyboardReadable = _discovery?.KeyboardConfigurationReadable,
                    batteryStatusReadable = _discovery?.BatteryStatusReadable, windowsPowerOverlayReadable = _discovery?.WindowsPowerOverlayReadable,
                    nitroSense3ReadStatus = _testIo == null ? NitroSense3Protocol.LastReadFailure : null,
                    acerAgentReadStatus = _testIo == null ? AcerAgentClient.LastReadFailure : null,
                    windowsPowerPlans = _discovery?.WindowsPowerPlans,
                    supportedSensorMask = _discovery?.SupportedSensorMask,
                    sensorReadings = new { sample.cpuTemp, sample.gpuTemp, sample.cpuFanRpm, sample.gpuFanRpm, sample.auxFanRpm, sample.gpuPowerW } },
                LastOperation, revision: Updater.BuildRevision);
        }

        #endregion


        public void Dispose()
        {
            lock (HardwareWriteGate.CommandLock)
            {
                if (!_readOnly) RecoverAutomaticFans();
                lock (_lock)
                {
                    if (_disposed) return;
                    _disposed = true;
                    lock (_lightingLock) _pendingLightingAction = null;
                    _cachedObj?.Dispose();
                    _cachedObj = null;
                }
            }
        }
    }
}
