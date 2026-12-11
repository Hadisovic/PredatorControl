using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace PredatorControlApp
{
    public readonly record struct TelemetrySnapshot(
        int? CpuTemp,
        int? GpuTemp,
        int? CpuFanRpm,
        int? GpuFanRpm,
        PowerLineStatus PowerLine,
        int? CpuUsage = null,
        int? GpuUsage = null,
        float? BatteryPercent = null,
        bool IsCharging = false,
        float? GpuPowerW = null,
        float? CpuPowerW = null,
        float? VramUsedGb = null,
        float? VramTotalGb = null,
        float? RamUsedGb = null,
        float? RamTotalGb = null,
        int? AuxFanRpm = null,
        long SampledAtTimestamp = 0,
        int? CpuClockMhz = null,
        int? GpuClockMhz = null
    );

    [SupportedOSPlatform("windows")]
    public sealed class TelemetryService : IDisposable
    {
        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool GetSystemTimes(out long idleTime, out long kernelTime, out long userTime);

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Auto)]
        private struct MEMORYSTATUSEX
        {
            public uint dwLength;
            public uint dwMemoryLoad;
            public ulong ullTotalPhys;
            public ulong ullAvailPhys;
            public ulong ullTotalPageFile;
            public ulong ullAvailPageFile;
            public ulong ullTotalVirtual;
            public ulong ullAvailVirtual;
            public ulong ullAvailExtendedVirtual;

            public static MEMORYSTATUSEX Create()
            {
                var result = new MEMORYSTATUSEX();
                result.dwLength = (uint)Marshal.SizeOf<MEMORYSTATUSEX>();
                return result;
            }
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Auto, SetLastError = true)]
        private static extern bool GlobalMemoryStatusEx(ref MEMORYSTATUSEX lpBuffer);

        private static (float? ramUsedGb, float? ramTotalGb, int? ramPercent) GetMemoryStatus()
        {
            try
            {
                var mem = MEMORYSTATUSEX.Create();
                if (GlobalMemoryStatusEx(ref mem))
                {
                    float totalGb = mem.ullTotalPhys / (1024f * 1024f * 1024f);
                    float availGb = mem.ullAvailPhys / (1024f * 1024f * 1024f);
                    float usedGb = Math.Max(0, totalGb - availGb);
                    int percent = (int)Math.Clamp(mem.dwMemoryLoad, 0, 100);
                    return (usedGb, totalGb, percent);
                }
            }
            catch { }
            return (null, null, null);
        }

        private PerformanceCounter? _cpuPowerCounter;
        private bool _cpuPowerInitAttempted;
        private long _cpuPowerRetryAfter;
        private PerformanceCounter? _cpuFrequencyCounter;
        private PerformanceCounter? _cpuPerfCounter;
        private bool _cpuFrequencyInitAttempted;
        private long _cpuFrequencyRetryAfter;

        private int? GetCpuClockMhz()
        {
            if (_cpuFrequencyCounter == null &&
                (!_cpuFrequencyInitAttempted || Stopwatch.GetTimestamp() >= _cpuFrequencyRetryAfter))
            {
                _cpuFrequencyInitAttempted = true;
                _cpuFrequencyRetryAfter = Stopwatch.GetTimestamp() + 30 * Stopwatch.Frequency;
                try
                {
                    var category = new PerformanceCounterCategory("Processor Information");
                    string? totalInstance = category.GetInstanceNames()
                        .FirstOrDefault(name => name.Equals("_Total", StringComparison.OrdinalIgnoreCase));
                    if (totalInstance != null && category.CounterExists("Processor Frequency"))
                    {
                        _cpuFrequencyCounter = new PerformanceCounter(
                            "Processor Information", "Processor Frequency", totalInstance, true);
                        _cpuFrequencyCounter.NextValue();
                        if (category.CounterExists("% Processor Performance"))
                        {
                            _cpuPerfCounter = new PerformanceCounter(
                                "Processor Information", "% Processor Performance", totalInstance, true);
                            _cpuPerfCounter.NextValue();
                        }
                    }
                }
                catch
                {
                    _cpuFrequencyCounter?.Dispose();
                    _cpuFrequencyCounter = null;
                    _cpuPerfCounter?.Dispose();
                    _cpuPerfCounter = null;
                }
            }

            try
            {
                if (_cpuFrequencyCounter == null) return null;
                float mhz = _cpuFrequencyCounter.NextValue();
                if (_cpuPerfCounter != null)
                {
                    float perfPct = _cpuPerfCounter.NextValue();
                    if (float.IsFinite(perfPct) && perfPct is > 0 and <= 500)
                        mhz *= perfPct / 100f;
                }
                return float.IsFinite(mhz) && mhz is >= 100 and <= 10000
                    ? (int)Math.Round(mhz)
                    : null;
            }
            catch
            {
                _cpuFrequencyCounter?.Dispose();
                _cpuFrequencyCounter = null;
                _cpuPerfCounter?.Dispose();
                _cpuPerfCounter = null;
                _cpuFrequencyRetryAfter = Stopwatch.GetTimestamp() + 5 * Stopwatch.Frequency;
                return null;
            }
        }

        private float? GetCpuPower()
        {
            if (_cpuPowerCounter == null &&
                (!_cpuPowerInitAttempted || Stopwatch.GetTimestamp() >= _cpuPowerRetryAfter))
            {
                _cpuPowerInitAttempted = true;
                _cpuPowerRetryAfter = Stopwatch.GetTimestamp() + 30 * Stopwatch.Frequency;
                try
                {
                    _cpuPowerCounter = new PerformanceCounter("Energy Meter", "Power", "rapl_package0_pkg", true);
                    _cpuPowerCounter.NextValue(); // Prime the initial reading
                }
                catch
                {
                    _cpuPowerCounter?.Dispose();
                    _cpuPowerCounter = null;
                    try
                    {
                        var cat = new PerformanceCounterCategory("Energy Meter");
                        var instances = cat.GetInstanceNames();
                        var pkgInst = instances.FirstOrDefault(i => i.Contains("pkg", StringComparison.OrdinalIgnoreCase));
                        if (pkgInst != null)
                        {
                            _cpuPowerCounter = new PerformanceCounter("Energy Meter", "Power", pkgInst, true);
                            _cpuPowerCounter.NextValue();
                        }
                    }
                    catch
                    {
                        _cpuPowerCounter?.Dispose();
                        _cpuPowerCounter = null;
                    }
                }
            }

            if (_cpuPowerCounter != null)
            {
                try
                {
                    float mw = _cpuPowerCounter.NextValue();
                    if (float.IsFinite(mw) && mw is > 0 and <= 1000000)
                    {
                        return mw / 1000.0f; // mW to Watts
                    }
                }
                catch
                {
                    _cpuPowerCounter?.Dispose();
                    _cpuPowerCounter = null;
                    _cpuPowerRetryAfter = Stopwatch.GetTimestamp() + 5 * Stopwatch.Frequency;
                }
            }

            return null;
        }

        private readonly WmiController _wmi;
        private readonly Action<TelemetrySnapshot> _onSnapshot;
        private readonly CancellationTokenSource _cts = new();
        private readonly SemaphoreSlim _wakeSignal = new(0, 1);
        private readonly object _pollLock = new();
        private Task _worker = Task.CompletedTask;

        private volatile int _pollIntervalMs = 1000;
        private volatile bool _isFastPolling = true;
        private volatile bool _includeGpu = true;
        private volatile bool _isOverlayActive = false;
        private volatile bool _includeCpuPower = false;
        private bool _disposed;

        private long _prevIdleTime;
        private long _prevKernelTime;
        private long _prevUserTime;

        public TelemetryService(WmiController wmi, Action<TelemetrySnapshot> onSnapshot)
        {
            _wmi = wmi;
            _onSnapshot = onSnapshot;
            StartWorkerLoop();
        }

        public void SetCpuPowerEnabled(bool enabled) => _includeCpuPower = enabled;

        public void SetPollingState(bool isFast)
        {
            lock (_pollLock)
            {
                _isFastPolling = isFast;
                UpdatePollInterval(wakeIfFaster: isFast);
            }
        }

        public void SetOverlayActive(bool active)
        {
            lock (_pollLock)
            {
                _isOverlayActive = active;
                UpdatePollInterval(wakeIfFaster: active);
            }
        }

        private void UpdatePollInterval(bool wakeIfFaster)
        {
            int previous = _pollIntervalMs;
            int next = _isOverlayActive ? 500 : _isFastPolling ? 1000 : 10000;
            _pollIntervalMs = next;
            if ((wakeIfFaster || next < previous) && !_disposed)
            {
                try
                {
                    if (_wakeSignal.CurrentCount == 0)
                        _wakeSignal.Release();
                }
                catch { }
            }
        }

        public void SetSensorMask(bool includeGpu)
        {
            _includeGpu = includeGpu;
        }

        private int? CalculateCpuUsage()
        {
            if (!GetSystemTimes(out long idleTime, out long kernelTime, out long userTime))
                return null;

            if (_prevKernelTime == 0 && _prevUserTime == 0)
            {
                _prevIdleTime = idleTime;
                _prevKernelTime = kernelTime;
                _prevUserTime = userTime;
                return null;
            }

            long usr = userTime - _prevUserTime;
            long ker = kernelTime - _prevKernelTime;
            long idl = idleTime - _prevIdleTime;

            _prevIdleTime = idleTime;
            _prevKernelTime = kernelTime;
            _prevUserTime = userTime;

            long sys = ker + usr;
            if (sys <= 0) return null;

            int usage = (int)Math.Clamp(((sys - idl) * 100.0) / sys, 0, 100);
            return usage;
        }

        private void StartWorkerLoop()
        {
            // Capture the token up front so the worker never touches _cts after Dispose().
            var token = _cts.Token;
            _worker = Task.Run(async () =>
            {
                while (!token.IsCancellationRequested)
                {
                    try
                    {
                        long sampledAt = Stopwatch.GetTimestamp();
                        bool includeGpu = _includeGpu || _isOverlayActive;
                        var power = SystemInformation.PowerStatus;
                        var powerLine = power.PowerLineStatus;
                        bool isPluggedIn = powerLine == PowerLineStatus.Online;
                        float? batPercent = power.BatteryLifePercent is >= 0 and <= 1 && power.BatteryChargeStatus is not (BatteryChargeStatus.NoSystemBattery or BatteryChargeStatus.Unknown)
                            ? (float)Math.Round(power.BatteryLifePercent * 100f) : null;
                        bool isCharging = (power.BatteryChargeStatus & BatteryChargeStatus.Charging) != 0;

                        var (cpuTemp, gpuTemp, cpuRpm, gpuRpm, auxRpm, gpuPower) = _wmi.GetAllSensors(isPluggedIn, includeGpu);

                        int? cpuUsage = CalculateCpuUsage();

                        // Query native NVIDIA NVML for real-time discrete GPU telemetry
                        float? dgpuPowerW = null;
                        int? nvmlGpuUsage = null;
                        int? nvmlGpuTemp = null;
                        float? vramUsedGb = null;
                        float? vramTotalGb = null;
                        int? nvmlGpuClockMhz = null;

                        if (includeGpu && NvmlGpuMonitor.IsAvailable)
                        {
                            var nvml = NvmlGpuMonitor.Query();
                            if (nvml.powerW.HasValue && nvml.powerW.Value > 0)
                            {
                                dgpuPowerW = nvml.powerW.Value;
                            }
                            if (nvml.usagePercent is >= 0 and <= 100)
                            {
                                nvmlGpuUsage = nvml.usagePercent.Value;
                            }
                            if (nvml.tempC is >= 1 and <= 125)
                            {
                                nvmlGpuTemp = nvml.tempC.Value;
                            }
                            vramUsedGb = nvml.vramUsedGb;
                            vramTotalGb = nvml.vramTotalGb;
                            nvmlGpuClockMhz = nvml.clockMhz;
                        }

                        float? effectiveGpuPower = dgpuPowerW ?? (gpuPower.HasValue && gpuPower.Value > 0 ? (float)gpuPower.Value : null);
                        int? effectiveGpuTemp = (gpuTemp.HasValue && gpuTemp.Value > 0) ? gpuTemp : nvmlGpuTemp;

                        // Utilization is only reported when a real measurement (NVML) exists.
                        // Power and temperature stay separate readings; they are not turned into a fake percentage.
                        int? gpuUsage = nvmlGpuUsage;

                        float? cpuPowerW = _includeCpuPower || _isOverlayActive ? GetCpuPower() : null;
                        int? cpuClockMhz = _isOverlayActive ? GetCpuClockMhz() : null;
                        var (ramUsedGb, ramTotalGb, _) = GetMemoryStatus();

                        var snapshot = new TelemetrySnapshot(
                            cpuTemp,
                            effectiveGpuTemp,
                            cpuRpm,
                            gpuRpm,
                            powerLine,
                            cpuUsage,
                            gpuUsage,
                            batPercent,
                            isCharging,
                            effectiveGpuPower,
                            cpuPowerW,
                            vramUsedGb,
                            vramTotalGb,
                            ramUsedGb,
                            ramTotalGb,
                            auxRpm,
                            sampledAt,
                            cpuClockMhz,
                            nvmlGpuClockMhz
                        );

                        _wmi.ObserveTelemetry(snapshot);

                        // Don't publish after shutdown has begun.
                        if (token.IsCancellationRequested) break;
                        try
                        {
                            _onSnapshot(snapshot);
                        }
                        catch { }

                        await _wakeSignal.WaitAsync(_pollIntervalMs, token).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException)
                    {
                        break;
                    }
                    catch (Exception ex)
                    {
                        Program.Report(ex, false);
                        // Publish missing values immediately; a failed provider cannot leave its last
                        // temperatures on screen as if they were still current.
                        var missing = new TelemetrySnapshot(null, null, null, null, PowerLineStatus.Unknown,
                            SampledAtTimestamp: Stopwatch.GetTimestamp());
                        _wmi.ObserveTelemetry(missing);
                        if (!token.IsCancellationRequested)
                            try { _onSnapshot(missing); } catch { }
                        try { await Task.Delay(2000, token); } catch { break; }
                    }
                }
            }, token);
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;

            try { _cts.Cancel(); } catch { }

            // Avoid blocking the UI thread; clean up counters and signals once the worker exits.
            if (_worker.IsCompleted)
            {
                CleanupResources();
            }
            else
            {
                _worker.ContinueWith(_ => CleanupResources(), TaskScheduler.Default);
            }
        }

        private void CleanupResources()
        {
            try
            {
                _cpuPowerCounter?.Dispose();
                _cpuFrequencyCounter?.Dispose();
                _cpuPerfCounter?.Dispose();
                _wakeSignal.Dispose();
                _cts.Dispose();
            }
            catch { }
        }
    }
}
