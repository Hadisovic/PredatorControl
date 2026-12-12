using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;
using System.Text.Json;

namespace PredatorControlApp
{
    [SupportedOSPlatform("windows")]
    public class GameSyncController : IDisposable
    {
        private const uint TH32CS_SNAPPROCESS = 0x00000002;
        private const uint GW_OWNER = 4;
        private static readonly IntPtr InvalidHandleValue = new(-1);

        private static readonly HashSet<string> SystemProcessExclusions = new(StringComparer.OrdinalIgnoreCase)
        {
            "svchost", "csrss", "smss", "wininit", "winlogon", "services", "lsass",
            "fontdrvhost", "dwm", "conhost", "dllhost", "taskhostw", "sihost",
            "ctfmon", "spoolsv", "SearchIndexer", "WmiPrvSE", "RuntimeBroker",
            "ShellExperienceHost", "StartMenuExperienceHost", "TextInputHost",
            "SecurityHealthSystray", "SecurityHealthService", "MsMpEng",
            "NisSrv", "SgrmBroker", "audiodg", "PredatorControlApp",
            "PredatorControl", "NitroControl", "System", "Registry", "Idle",
            "Memory Compression"
        };

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct PROCESSENTRY32
        {
            public uint dwSize;
            public uint cntUsage;
            public uint th32ProcessID;
            public IntPtr th32DefaultHeapID;
            public uint th32ModuleID;
            public uint cntThreads;
            public uint th32ParentProcessID;
            public int pcPriClassBase;
            public uint dwFlags;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)]
            public string szExeFile;
        }

        private delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern IntPtr CreateToolhelp32Snapshot(uint dwFlags, uint th32ProcessID);

        [DllImport("kernel32.dll", EntryPoint = "Process32FirstW", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool Process32First(IntPtr hSnapshot, ref PROCESSENTRY32 lppe);

        [DllImport("kernel32.dll", EntryPoint = "Process32NextW", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool Process32Next(IntPtr hSnapshot, ref PROCESSENTRY32 lppe);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool CloseHandle(IntPtr hObject);

        [DllImport("user32.dll")]
        private static extern bool EnumWindows(EnumWindowsProc lpEnumFunc, IntPtr lParam);

        [DllImport("user32.dll")]
        private static extern bool IsWindowVisible(IntPtr hWnd);

        [DllImport("user32.dll", EntryPoint = "GetWindowTextLengthW", CharSet = CharSet.Unicode)]
        private static extern int GetWindowTextLength(IntPtr hWnd);

        [DllImport("user32.dll", EntryPoint = "GetWindowTextW", CharSet = CharSet.Unicode)]
        private static extern int GetWindowText(IntPtr hWnd, StringBuilder lpString, int nMaxCount);

        [DllImport("user32.dll")]
        private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);

        [DllImport("user32.dll")]
        private static extern IntPtr GetWindow(IntPtr hWnd, uint uCmd);

        private readonly System.Threading.Timer? _pollTimer;
        private readonly SynchronizationContext? _uiContext;
        private object? _stateLock = new();
        private object SyncLock
        {
            get
            {
                var lockObj = _stateLock;
                if (lockObj != null) return lockObj;
                var created = new object();
                return Interlocked.CompareExchange(ref _stateLock, created, null) ?? created;
            }
        }
        private readonly List<GameProfile> _profiles = new();
        private readonly string _savePath;

        private bool _enabled;
        private string? _activeExe;
        private DashboardSnapshot? _savedSnapshot;
        private int _polling;
        private int _disposed;
        private int _timerArmed;

        public event Action<GameProfile>? GameDetected;

        public event Action<DashboardSnapshot>? GameExited;

        public event Action<bool>? EnabledChanged;

        public event Action? ProfilesChanged;

        internal bool IsPollingActive => Volatile.Read(ref _timerArmed) != 0;

        public bool IsEnabled
        {
            get => _enabled;
            set
            {
                if (_enabled != value)
                {
                    _enabled = value;
                    if (_enabled)
                    {
                        UpdatePollTimer();
                    }
                    else
                    {
                        UpdatePollTimer();
                        DashboardSnapshot? snapshot;
                        lock (SyncLock)
                        {
                            snapshot = _activeExe != null ? _savedSnapshot : null;
                            _activeExe = null;
                            _savedSnapshot = null;
                        }
                        if (snapshot != null)
                            GameExited?.Invoke(snapshot);
                    }
                    EnabledChanged?.Invoke(_enabled);
                    Save();
                }
            }
        }

        public IReadOnlyList<GameProfile> Profiles
        {
            get { lock (SyncLock) return _profiles.ToList().AsReadOnly(); }
        }
        public string? ActiveGameExe { get { lock (SyncLock) return _activeExe; } }
        public DashboardSnapshot? PreGameSnapshot { get { lock (SyncLock) return _savedSnapshot; } }

        public GameSyncController() : this(ResolveDefaultSavePath())
        {
        }

        internal GameSyncController(string savePath)
        {
            _uiContext = SynchronizationContext.Current;
            _savePath = savePath ?? "";
            _pollTimer = new System.Threading.Timer(PollProcessesCallback, null, Timeout.Infinite, Timeout.Infinite);

            Load();

            UpdatePollTimer(forceArm: true);
        }

        private static string ResolveDefaultSavePath()
        {
            try
            {
                var appData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
                if (!string.IsNullOrWhiteSpace(appData))
                {
                    var dir = Path.Combine(appData, "PredatorControl");
                    return Path.Combine(dir, "game_sync.json");
                }
            }
            catch { }
            return "";
        }

        private void UpdatePollTimer(bool forceArm = false)
        {
            if (Volatile.Read(ref _disposed) != 0) return;

            bool shouldPoll;
            lock (SyncLock)
                shouldPoll = _enabled && _profiles.Count > 0;

            if (shouldPoll)
            {
                if (forceArm || Interlocked.CompareExchange(ref _timerArmed, 1, 0) == 0)
                {
                    _pollTimer?.Change(3000, 3000);
                    Volatile.Write(ref _timerArmed, 1);
                }
            }
            else
            {
                if (Interlocked.Exchange(ref _timerArmed, 0) != 0 || forceArm)
                    _pollTimer?.Change(Timeout.Infinite, Timeout.Infinite);
            }
        }

        private static bool IsValidProfile(GameProfile? profile) =>
            profile != null && !string.IsNullOrWhiteSpace(profile.ExecutableName) &&
            profile.ExecutableName.Length <= 260 &&
            profile.ExecutableName.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) &&
            profile.ExecutableName.IndexOfAny(Path.GetInvalidFileNameChars()) < 0;

        private static GameProfile NormalizeProfile(GameProfile profile)
        {
            profile.DisplayName ??= "";
            profile.RgbProfileName ??= "";
            if (profile.PowerMode is not (0x00 or 0x01 or 0x02 or 0x04 or 0x05 or 0x06 or GameProfile.DontChangeMode))
                profile.PowerMode = 0x01;
            if (profile.FanMode is not (0x01 or 0x02 or 0x03 or GameProfile.DontChangeMode))
                profile.FanMode = 0x01;
            return profile;
        }

        public void AddProfile(GameProfile profile)
        {
            if (!IsValidProfile(profile)) throw new ArgumentException("Choose a valid game executable.", nameof(profile));
            NormalizeProfile(profile);
            lock (SyncLock)
            {
                _profiles.RemoveAll(p => string.Equals(p?.ExecutableName, profile.ExecutableName, StringComparison.OrdinalIgnoreCase));
                _profiles.Add(profile);
            }
            UpdatePollTimer();
            Save();
            ProfilesChanged?.Invoke();
        }

        public void RemoveProfile(string exeName)
        {
            DashboardSnapshot? snapshot = null;
            int removed;
            lock (SyncLock)
            {
                removed = _profiles.RemoveAll(p => string.Equals(p?.ExecutableName, exeName, StringComparison.OrdinalIgnoreCase));

                if (_activeExe != null && _activeExe.Equals(exeName, StringComparison.OrdinalIgnoreCase))
                {
                    snapshot = _savedSnapshot;
                    _activeExe = null;
                    _savedSnapshot = null;
                }
            }
            UpdatePollTimer();
            if (snapshot != null)
                GameExited?.Invoke(snapshot);
            if (removed > 0)
            {
                Save();
                ProfilesChanged?.Invoke();
            }
        }

        public void UpdateProfile(GameProfile profile)
        {
            if (!IsValidProfile(profile)) throw new ArgumentException("Choose a valid game executable.", nameof(profile));
            NormalizeProfile(profile);
            lock (SyncLock)
            {
                var idx = _profiles.FindIndex(p => string.Equals(p?.ExecutableName, profile.ExecutableName, StringComparison.OrdinalIgnoreCase));
                if (idx >= 0)
                    _profiles[idx] = profile;
                else
                    _profiles.Add(profile);
            }
            UpdatePollTimer();
            Save();
            ProfilesChanged?.Invoke();
        }

        public void SetPreGameSnapshot(DashboardSnapshot snapshot)
        {
            lock (SyncLock) _savedSnapshot = snapshot;
        }

        private static bool IsBrowser(string name) =>
            name.Equals("chrome", StringComparison.OrdinalIgnoreCase) ||
            name.Equals("brave", StringComparison.OrdinalIgnoreCase) ||
            name.Equals("msedge", StringComparison.OrdinalIgnoreCase);

        /// <summary>
        /// Enumerates processes ONCE via Toolhelp32 (zero kernel process handles) and returns
        /// the names that count as "active". Browsers only count when they are configured in
        /// profiles, present in the Toolhelp32 snapshot, and own a visible main window.
        /// </summary>
        internal static HashSet<string> SnapshotActiveProcessNames(HashSet<string>? configuredBrowsers = null)
        {
            var active = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            HashSet<string>? runningConfiguredBrowsers = null;

            IntPtr snapshot = CreateToolhelp32Snapshot(TH32CS_SNAPPROCESS, 0);
            if (snapshot == InvalidHandleValue || snapshot == IntPtr.Zero)
                return active;

            try
            {
                var entry = new PROCESSENTRY32 { dwSize = (uint)Marshal.SizeOf<PROCESSENTRY32>() };
                if (Process32First(snapshot, ref entry))
                {
                    do
                    {
                        string rawExe = entry.szExeFile;
                        if (string.IsNullOrWhiteSpace(rawExe)) continue;
                        string name = Path.GetFileNameWithoutExtension(rawExe);
                        if (string.IsNullOrWhiteSpace(name)) continue;

                        if (IsBrowser(name))
                        {
                            if (configuredBrowsers != null && configuredBrowsers.Contains(name))
                            {
                                runningConfiguredBrowsers ??= new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                                runningConfiguredBrowsers.Add(name);
                            }
                        }
                        else
                        {
                            active.Add(name);
                        }
                    }
                    while (Process32Next(snapshot, ref entry));
                }
            }
            catch
            {
                // Ignore enumeration error; return what was collected so far.
            }
            finally
            {
                CloseHandle(snapshot);
            }

            if (runningConfiguredBrowsers != null)
            {
                foreach (var browserName in runningConfiguredBrowsers)
                {
                    Process[] procs;
                    try { procs = Process.GetProcessesByName(browserName); }
                    catch { continue; }

                    try
                    {
                        foreach (var p in procs)
                        {
                            try
                            {
                                if (p.MainWindowHandle != IntPtr.Zero)
                                {
                                    active.Add(browserName);
                                    break;
                                }
                            }
                            catch { }
                        }
                    }
                    finally
                    {
                        foreach (var p in procs)
                        {
                            try { p.Dispose(); } catch { }
                        }
                    }
                }
            }

            return active;
        }

        public static IReadOnlyList<RunningAppInfo> ListRunningApps()
        {
            var pidTitles = new Dictionary<uint, (string Title, bool Unowned)>();
            try
            {
                EnumWindows((hWnd, _) =>
                {
                    if (!IsWindowVisible(hWnd)) return true;
                    int len = GetWindowTextLength(hWnd);
                    if (len <= 0) return true;

                    GetWindowThreadProcessId(hWnd, out uint pid);
                    if (pid == 0) return true;

                    bool isUnowned = GetWindow(hWnd, GW_OWNER) == IntPtr.Zero;
                    if (pidTitles.TryGetValue(pid, out var existing) && (existing.Unowned || !isUnowned))
                        return true;

                    var sb = new StringBuilder(Math.Min(len + 1, 512));
                    int copied = GetWindowText(hWnd, sb, sb.Capacity);
                    if (copied <= 0) return true;

                    string title = sb.ToString().Trim();
                    if (!string.IsNullOrEmpty(title))
                        pidTitles[pid] = (title, isUnowned);

                    return true;
                }, IntPtr.Zero);
            }
            catch { }

            var appsByExe = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            IntPtr snapshot = CreateToolhelp32Snapshot(TH32CS_SNAPPROCESS, 0);
            if (snapshot != InvalidHandleValue && snapshot != IntPtr.Zero)
            {
                try
                {
                    var entry = new PROCESSENTRY32 { dwSize = (uint)Marshal.SizeOf<PROCESSENTRY32>() };
                    if (Process32First(snapshot, ref entry))
                    {
                        do
                        {
                            if (entry.th32ProcessID == 0) continue;
                            string rawExe = entry.szExeFile?.Trim() ?? "";
                            if (string.IsNullOrEmpty(rawExe) || !rawExe.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                                continue;

                            string baseName = Path.GetFileNameWithoutExtension(rawExe);
                            if (string.IsNullOrWhiteSpace(baseName) || SystemProcessExclusions.Contains(baseName))
                                continue;

                            string title = pidTitles.TryGetValue(entry.th32ProcessID, out var info) ? info.Title : "";
                            if (!appsByExe.TryGetValue(rawExe, out var existingTitle) ||
                                (string.IsNullOrEmpty(existingTitle) && !string.IsNullOrEmpty(title)))
                            {
                                appsByExe[rawExe] = title;
                            }
                        }
                        while (Process32Next(snapshot, ref entry));
                    }
                }
                catch { }
                finally
                {
                    CloseHandle(snapshot);
                }
            }

            return appsByExe
                .Select(kvp => new RunningAppInfo(kvp.Key, kvp.Value))
                .OrderBy(app => string.IsNullOrEmpty(app.Title))
                .ThenBy(app => app.ExeName, StringComparer.OrdinalIgnoreCase)
                .ToList()
                .AsReadOnly();
        }

        private void PollProcesses(object? sender, EventArgs e) => PollProcessesCore();

        private void PollProcessesCallback(object? state)
        {
            if (Volatile.Read(ref _disposed) != 0) return;
            if (Interlocked.CompareExchange(ref _polling, 1, 0) != 0) return;
            try
            {
                PollProcessesCore();
            }
            finally
            {
                Interlocked.Exchange(ref _polling, 0);
            }
        }

        internal void PollProcessesCore(Func<HashSet<string>?, HashSet<string>>? snapshotProvider = null)
        {
            if (Volatile.Read(ref _disposed) != 0) return;

            List<GameProfile> profilesSnapshot;
            HashSet<string>? configuredBrowsers = null;

            lock (SyncLock)
            {
                if (!_enabled || _profiles.Count == 0) return;
                profilesSnapshot = new List<GameProfile>(_profiles);
                foreach (var prof in profilesSnapshot)
                {
                    if (!IsValidProfile(prof)) continue;
                    string procName = Path.GetFileNameWithoutExtension(prof.ExecutableName);
                    if (IsBrowser(procName))
                    {
                        configuredBrowsers ??= new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                        configuredBrowsers.Add(procName);
                    }
                }
            }

            var running = (snapshotProvider ?? SnapshotActiveProcessNames)(configuredBrowsers);

            DashboardSnapshot? exitedSnapshot = null;
            GameProfile? detectedProfile = null;

            lock (SyncLock)
            {
                if (!_enabled) return;

                if (_activeExe != null)
                {
                    string activeName = Path.GetFileNameWithoutExtension(_activeExe);
                    if (!running.Contains(activeName))
                    {
                        // Active game exited: switch to another still-running configured game if present
                        GameProfile? nextProfile = null;
                        foreach (var profile in _profiles)
                        {
                            if (!IsValidProfile(profile)) continue;
                            if (string.Equals(profile.ExecutableName, _activeExe, StringComparison.OrdinalIgnoreCase)) continue;
                            string nameWithoutExe = Path.GetFileNameWithoutExtension(profile.ExecutableName);
                            if (running.Contains(nameWithoutExe))
                            {
                                nextProfile = profile;
                                break;
                            }
                        }

                        if (nextProfile != null)
                        {
                            _activeExe = nextProfile.ExecutableName;
                            detectedProfile = nextProfile;
                        }
                        else
                        {
                            exitedSnapshot = _savedSnapshot;
                            _activeExe = null;
                            _savedSnapshot = null;
                        }
                    }
                }
                else
                {
                    foreach (var profile in profilesSnapshot)
                    {
                        if (!IsValidProfile(profile)) continue;
                        string nameWithoutExe = Path.GetFileNameWithoutExtension(profile.ExecutableName);
                        if (running.Contains(nameWithoutExe))
                        {
                            _activeExe = profile.ExecutableName;
                            detectedProfile = profile;
                            break;
                        }
                    }
                }
            }

            if (exitedSnapshot != null)
            {
                if (_uiContext != null) _uiContext.Post(_ => GameExited?.Invoke(exitedSnapshot), null);
                else GameExited?.Invoke(exitedSnapshot);
            }
            else if (detectedProfile != null)
            {
                if (_uiContext != null) _uiContext.Post(_ => GameDetected?.Invoke(detectedProfile), null);
                else GameDetected?.Invoke(detectedProfile);
            }
        }
        #region Persistence

        private void Save()
        {
            if (string.IsNullOrEmpty(_savePath)) return;
            try
            {
                GameSyncData data;
                lock (SyncLock)
                {
                    data = new GameSyncData
                    {
                        Enabled = _enabled,
                        Profiles = new List<GameProfile>(_profiles)
                    };
                }
                var json = JsonSerializer.Serialize(data, new JsonSerializerOptions { WriteIndented = true });
                SafeFile.WriteText(_savePath, json);
            }
            catch { }
        }

        private void Load()
        {
            if (string.IsNullOrEmpty(_savePath)) return;
            try
            {
                if (!File.Exists(_savePath)) return;
                var json = SafeFile.ReadText(_savePath);
                var data = JsonSerializer.Deserialize<GameSyncData>(json);
                if (data != null)
                {
                    lock (SyncLock)
                    {
                        _enabled = data.Enabled;
                        _profiles.Clear();
                        if (data.Profiles != null)
                        {
                            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                            foreach (var profile in data.Profiles)
                            {
                                if (IsValidProfile(profile) && seen.Add(profile.ExecutableName))
                                    _profiles.Add(NormalizeProfile(profile));
                            }
                        }
                    }
                }
            }
            catch { }
        }

        private class GameSyncData
        {
            public bool Enabled { get; set; }
            public List<GameProfile>? Profiles { get; set; }
        }

        #endregion

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
            Volatile.Write(ref _timerArmed, 0);
            _pollTimer?.Dispose();
        }
    }
}
