using System.Diagnostics;
using System.Runtime.Versioning;
using System.Text.Json;

namespace PredatorControlApp
{
    [SupportedOSPlatform("windows")]
    public class GameSyncController : IDisposable
    {
        private readonly System.Threading.Timer _pollTimer;
        private readonly SynchronizationContext? _uiContext;
        private object? _stateLock = new();
        private object SyncLock => _stateLock ?? Interlocked.CompareExchange(ref _stateLock, new object(), null) ?? _stateLock;
        private readonly List<GameProfile> _profiles = new();
        private readonly string _savePath;

        private bool _enabled;
        private string? _activeExe;                   
        private DashboardSnapshot? _savedSnapshot;
        private int _polling;
        private int _disposed;

        public event Action<GameProfile>? GameDetected;

        public event Action<DashboardSnapshot>? GameExited;

        public event Action<bool>? EnabledChanged;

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
                        if (Volatile.Read(ref _disposed) == 0)
                            _pollTimer.Change(3000, 3000);
                    }
                    else
                    {
                        if (Volatile.Read(ref _disposed) == 0)
                            _pollTimer.Change(Timeout.Infinite, Timeout.Infinite);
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

        public GameSyncController()
        {
            _uiContext = SynchronizationContext.Current;
            _savePath = "";
            try
            {
                var appData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
                if (!string.IsNullOrWhiteSpace(appData))
                {
                    var dir = Path.Combine(appData, "PredatorControl");
                    _savePath = Path.Combine(dir, "game_sync.json");
                }
            }
            catch { _savePath = ""; }

            _pollTimer = new System.Threading.Timer(PollProcessesCallback, null, Timeout.Infinite, Timeout.Infinite);

            Load();

            if (_enabled)
                _pollTimer.Change(3000, 3000);
        }

        private static bool IsValidProfile(GameProfile? profile) =>
            profile != null && !string.IsNullOrWhiteSpace(profile.ExecutableName) &&
            profile.ExecutableName.Length <= 260 &&
            profile.ExecutableName.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) &&
            profile.ExecutableName.IndexOfAny(Path.GetInvalidFileNameChars()) < 0;

        public void AddProfile(GameProfile profile)
        {
            if (!IsValidProfile(profile)) throw new ArgumentException("Choose a valid game executable.", nameof(profile));
            lock (SyncLock)
            {
                _profiles.RemoveAll(p => string.Equals(p?.ExecutableName, profile.ExecutableName, StringComparison.OrdinalIgnoreCase));
                _profiles.Add(profile);
            }
            Save();
        }

        public void RemoveProfile(string exeName)
        {
            DashboardSnapshot? snapshot = null;
            lock (SyncLock)
            {
                _profiles.RemoveAll(p => string.Equals(p?.ExecutableName, exeName, StringComparison.OrdinalIgnoreCase));

                if (_activeExe != null && _activeExe.Equals(exeName, StringComparison.OrdinalIgnoreCase))
                {
                    snapshot = _savedSnapshot;
                    _activeExe = null;
                    _savedSnapshot = null;
                }
            }
            if (snapshot != null)
                GameExited?.Invoke(snapshot);
            Save();
        }

        public void UpdateProfile(GameProfile profile)
        {
            if (!IsValidProfile(profile)) throw new ArgumentException("Choose a valid game executable.", nameof(profile));
            lock (SyncLock)
            {
                var idx = _profiles.FindIndex(p => string.Equals(p?.ExecutableName, profile.ExecutableName, StringComparison.OrdinalIgnoreCase));
                if (idx >= 0)
                    _profiles[idx] = profile;
                else
                    _profiles.Add(profile);
            }
            Save();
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
        /// Enumerates processes ONCE and returns the names that count as "active".
        /// Browsers only count when they are configured in profiles and own a visible main window.
        /// </summary>
        private static HashSet<string> SnapshotActiveProcessNames(HashSet<string>? configuredBrowsers = null)
        {
            var active = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            Process[] all;
            try { all = Process.GetProcesses(); }
            catch { return active; }

            try
            {
                foreach (var p in all)
                {
                    try
                    {
                        string name = p.ProcessName;
                        if (active.Contains(name)) continue;

                        if (IsBrowser(name))
                        {
                            if (configuredBrowsers != null && configuredBrowsers.Contains(name) && p.MainWindowHandle != IntPtr.Zero)
                                active.Add(name);
                        }
                        else
                        {
                            active.Add(name);
                        }
                    }
                    catch
                    {
                        // Process exited or access denied mid-enumeration; skip it.
                    }
                }
            }
            finally
            {
                foreach (var p in all)
                {
                    try { p.Dispose(); } catch { }
                }
            }
            return active;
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

        private void PollProcessesCore()
        {
            List<GameProfile> profilesSnapshot;
            string? activeExe;
            HashSet<string>? configuredBrowsers = null;

            lock (SyncLock)
            {
                if (!_enabled || _profiles.Count == 0) return;
                profilesSnapshot = new List<GameProfile>(_profiles);
                activeExe = _activeExe;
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

            var running = SnapshotActiveProcessNames(configuredBrowsers);

            DashboardSnapshot? exitedSnapshot = null;
            GameProfile? detectedProfile = null;

            lock (SyncLock)
            {
                if (!_enabled) return;

                if (_activeExe != null)
                {
                    string nameWithoutExe = Path.GetFileNameWithoutExtension(_activeExe);
                    if (!running.Contains(nameWithoutExe))
                    {
                        exitedSnapshot = _savedSnapshot;
                        _activeExe = null;
                        _savedSnapshot = null;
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
                            _profiles.AddRange(data.Profiles.Where(IsValidProfile));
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
            _pollTimer.Dispose();
        }
    }
}
