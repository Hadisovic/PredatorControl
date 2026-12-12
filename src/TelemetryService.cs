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

        private const uint PDH_FMT_DOUBLE = 0x00000200;
        private const int PDH_MORE_DATA = unchecked((int)0x800007D2);

        [StructLayout(LayoutKind.Explicit, Size = 16)]
        private struct PDH_FMT_COUNTERVALUE
        {
            [FieldOffset(0)] public uint CStatus;
            [FieldOffset(8)] public double doubleValue;
        }

        [DllImport("pdh.dll", CharSet = CharSet.Unicode)]
        private static extern int PdhOpenQueryW(IntPtr szDataSource, IntPtr dwUserData, out IntPtr phQuery);

        [DllImport("pdh.dll", CharSet = CharSet.Unicode)]
        private static extern int PdhAddEnglishCounterW(IntPtr hQuery, string szFullCounterPath, IntPtr dwUserData, out IntPtr phCounter);

        [DllImport("pdh.dll")]
        private static extern int PdhCollectQueryData(IntPtr hQuery);

        [DllImport("pdh.dll", CharSet = CharSet.Unicode)]
        private static extern int PdhGetFormattedCounterValue(IntPtr hCounter, uint dwFormat, out uint lpdwType, out PDH_FMT_COUNTERVALUE pValue);

        [DllImport("pdh.dll", CharSet = CharSet.Unicode)]
        private static extern int PdhExpandWildCardPathW(IntPtr szDataSource, string szWildCardPath, IntPtr mszExpandedPathList, ref uint pcchPathListLength, uint dwFlags);

        [DllImport("pdh.dll")]
        private static extern int PdhCloseQuery(IntPtr hQuery);

        private IntPtr _pdhPowerQuery;
        private IntPtr _pdhPowerCounter;
        private bool _cpuPowerInitAttempted;
        private long _cpuPowerRetryAfter;

        private IntPtr _pdhCpuQuery;
        private IntPtr _pdhFreqCounter;
        private IntPtr _pdhPerfCounter;
        private bool _cpuFrequencyInitAttempted;
        private long _cpuFrequencyRetryAfter;

        private void CloseCpuFrequencyQuery()
        {
            IntPtr q = Interlocked.Exchange(ref _pdhCpuQuery, IntPtr.Zero);
            _pdhFreqCounter = IntPtr.Zero;
            _pdhPerfCounter = IntPtr.Zero;
            if (q != IntPtr.Zero) { try { PdhCloseQuery(q); } catch { } }
        }

        private void CloseCpuPowerQuery()
        {
            IntPtr q = Interlocked.Exchange(ref _pdhPowerQuery, IntPtr.Zero);
            _pdhPowerCounter = IntPtr.Zero;
            if (q != IntPtr.Zero) { try { PdhCloseQuery(q); } catch { } }
        }

        private static string? ExpandFirstWildcardCounter(string wildcard)
        {
            uint len = 0;
            int status = PdhExpandWildCardPathW(IntPtr.Zero, wildcard, IntPtr.Zero, ref len, 0);
            if (status != PDH_MORE_DATA && status != 0) return null;
            if (len < 2 || len > 32768) return null;

            IntPtr buf = Marshal.AllocHGlobal((int)len * sizeof(char));
            try
            {
                if (PdhExpandWildCardPathW(IntPtr.Zero, wildcard, buf, ref len, 0) != 0) return null;
                string? first = Marshal.PtrToStringUni(buf);
                return string.IsNullOrWhiteSpace(first) ? null : first;
            }
            finally
            {
                Marshal.FreeHGlobal(buf);
            }
        }

        private int? GetCpuClockMhz()
        {
            if (_pdhCpuQuery == IntPtr.Zero &&
                (!_cpuFrequencyInitAttempted || Stopwatch.GetTimestamp() >= _cpuFrequencyRetryAfter))
            {
                _cpuFrequencyInitAttempted = true;
                _cpuFrequencyRetryAfter = Stopwatch.GetTimestamp() + 30 * Stopwatch.Frequency;
                IntPtr q = IntPtr.Zero;
                try
                {
                    if (PdhOpenQueryW(IntPtr.Zero, IntPtr.Zero, out q) == 0 &&
                        PdhAddEnglishCounterW(q, @"\Processor Information(_Total)\Processor Frequency", IntPtr.Zero, out IntPtr freq) == 0)
                    {
                        if (PdhAddEnglishCounterW(q, @"\Processor Information(_Total)\% Processor Performance", IntPtr.Zero, out IntPtr perf) != 0)
                            perf = IntPtr.Zero;

                        if (PdhCollectQueryData(q) == 0)
                        {
                            _pdhCpuQuery = q;
                            _pdhFreqCounter = freq;
                            _pdhPerfCounter = perf;
                            q = IntPtr.Zero;
                        }
                    }
                }
                catch { }
                finally
                {
                    if (q != IntPtr.Zero) { try { PdhCloseQuery(q); } catch { } }
                }
                // Wait for the next tick (~500ms) so rate-based % Processor Performance has two samples.
                return null;
            }

            if (_pdhCpuQuery == IntPtr.Zero || _pdhFreqCounter == IntPtr.Zero) return null;

            try
            {
                if (PdhCollectQueryData(_pdhCpuQuery) != 0 ||
                    PdhGetFormattedCounterValue(_pdhFreqCounter, PDH_FMT_DOUBLE, out _, out var freqVal) != 0 ||
                    freqVal.CStatus is not (0 or 1))
                {
                    CloseCpuFrequencyQuery();
                    _cpuFrequencyRetryAfter = Stopwatch.GetTimestamp() + 5 * Stopwatch.Frequency;
                    return null;
                }

                double mhz = freqVal.doubleValue;
                if (_pdhPerfCounter != IntPtr.Zero &&
                    PdhGetFormattedCounterValue(_pdhPerfCounter, PDH_FMT_DOUBLE, out _, out var perfVal) == 0 &&
                    perfVal.CStatus is (0 or 1))
                {
                    double perfPct = perfVal.doubleValue;
                    if (double.IsFinite(perfPct) && perfPct is > 0 and <= 500)
                        mhz *= perfPct / 100.0;
                }

                return double.IsFinite(mhz) && mhz is >= 100 and <= 10000
                    ? (int)Math.Round(mhz)
                    : null;
            }
            catch
            {
                CloseCpuFrequencyQuery();
                _cpuFrequencyRetryAfter = Stopwatch.GetTimestamp() + 5 * Stopwatch.Frequency;
                return null;
            }
        }

        private float? GetCpuPower()
        {
            if (_pdhPowerQuery == IntPtr.Zero &&
                (!_cpuPowerInitAttempted || Stopwatch.GetTimestamp() >= _cpuPowerRetryAfter))
            {
                _cpuPowerInitAttempted = true;
                _cpuPowerRetryAfter = Stopwatch.GetTimestamp() + 30 * Stopwatch.Frequency;
                IntPtr q = IntPtr.Zero;
                try
                {
                    if (PdhOpenQueryW(IntPtr.Zero, IntPtr.Zero, out q) == 0)
                    {
                        IntPtr ctr = IntPtr.Zero;
                        if (PdhAddEnglishCounterW(q, @"\Energy Meter(rapl_package0_pkg)\Power", IntPtr.Zero, out ctr) != 0)
                        {
                            string? path = ExpandFirstWildcardCounter(@"\Energy Meter(*pkg*)\Power");
                            if (path == null || PdhAddEnglishCounterW(q, path, IntPtr.Zero, out ctr) != 0)
                                ctr = IntPtr.Zero;
                        }

                        if (ctr != IntPtr.Zero && PdhCollectQueryData(q) == 0)
                        {
                            _pdhPowerQuery = q;
                            _pdhPowerCounter = ctr;
                            q = IntPtr.Zero;
                        }
                    }
                }
                catch { }
                finally
                {
                    if (q != IntPtr.Zero) { try { PdhCloseQuery(q); } catch { } }
                }
                // Wait for the next tick so the Energy Meter differential sample is ready.
                return null;
            }

            if (_pdhPowerQuery == IntPtr.Zero || _pdhPowerCounter == IntPtr.Zero) return null;

            try
            {
                if (PdhCollectQueryData(_pdhPowerQuery) != 0 ||
                    PdhGetFormattedCounterValue(_pdhPowerCounter, PDH_FMT_DOUBLE, out _, out var val) != 0 ||
                    val.CStatus is not (0 or 1))
                {
                    CloseCpuPowerQuery();
                    _cpuPowerRetryAfter = Stopwatch.GetTimestamp() + 5 * Stopwatch.Frequency;
                    return null;
                }

                double mw = val.doubleValue;
                if (double.IsFinite(mw) && mw is > 0 and <= 1000000)
                    return (float)(mw / 1000.0);
            }
            catch
            {
                CloseCpuPowerQuery();
                _cpuPowerRetryAfter = Stopwatch.GetTimestamp() + 5 * Stopwatch.Frequency;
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
                CloseCpuPowerQuery();
                CloseCpuFrequencyQuery();
                _wakeSignal.Dispose();
                _cts.Dispose();
            }
            catch { }
        }
    }
}
