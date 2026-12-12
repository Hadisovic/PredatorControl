using System.Diagnostics;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace PredatorControlApp
{
    [SupportedOSPlatform("windows")]
    internal static class Program
    {
        [DllImport("psapi.dll", SetLastError = true)]
        private static extern bool EmptyWorkingSet(IntPtr hProcess);

        private static long _lastTrimTick;

        /// <summary>
        /// Compacts the managed heap and asks the Windows Memory Manager to trim unused working-set pages.
        /// Rate-limited to at most once every 3 seconds.
        /// </summary>
        internal static void TrimWorkingSet(bool forceGc = false)
        {
            long now = Environment.TickCount64;
            if (!forceGc && now - Interlocked.Read(ref _lastTrimTick) < 3000) return;
            Interlocked.Exchange(ref _lastTrimTick, now);

            _ = Task.Run(() =>
            {
                try
                {
                    System.Runtime.GCSettings.LargeObjectHeapCompactionMode =
                        System.Runtime.GCLargeObjectHeapCompactionMode.CompactOnce;
                    GC.Collect(2,
                        forceGc ? GCCollectionMode.Aggressive : GCCollectionMode.Optimized,
                        blocking: forceGc,
                        compacting: true);
                    if (forceGc)
                        GC.WaitForPendingFinalizers();

                    if (!PredatorKeyHook.IsLowLevelHookActive)
                    {
                        using var proc = Process.GetCurrentProcess();
                        EmptyWorkingSet(proc.Handle);
                    }
                }
                catch { }
            });
        }
        private static readonly HashSet<string> _reported = new();
        private static bool _dialogOpen;
        private static readonly object LogLock = new();
        private static Form1? form;

        private static string LogPath
        {
            get
            {
                using var identity = System.Security.Principal.WindowsIdentity.GetCurrent();
                return Path.Combine(SecureLaunch.ProtectedDataDir, "logs",
                    identity.User!.Value, "crash.log");
            }
        }

        internal static void Report(Exception ex, bool fatal)
        {
            string key = $"{ex.GetType().FullName}|{ex.StackTrace}";
            string? writtenLog = null, loggingFailure = null;

            try
            {
                var path = LogPath;
                lock (LogLock)
                {
                    SecureLaunch.CreateAdminOnlyDirectory(SecureLaunch.ProtectedDataDir);
                    SecureLaunch.CreateAdminOnlyDirectory(Path.GetDirectoryName(Path.GetDirectoryName(path)!)!);
                    SecureLaunch.CreateAdminOnlyDirectory(Path.GetDirectoryName(path)!);
                    if (File.Exists(path))
                    {
                        if (!SecureLaunch.IsAdminOnly(path)) throw new UnauthorizedAccessException("The log file is not protected.");
                        if (new FileInfo(path).Length > 1024 * 1024) File.Delete(path);
                    }
                    File.AppendAllText(path, $"[{DateTime.Now:u}] {(fatal ? "FATAL" : "ERROR")} {ex}\n\n");
                    writtenLog = path;
                }
            }
            catch (Exception logError)
            {
                loggingFailure = logError.Message;
                try
                {
                    string fallback = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                        "PredatorControl", "last-error.txt");
                    SafeFile.WriteText(fallback, $"[{DateTime.Now:u}] {ex}\nProtected log unavailable: {loggingFailure}");
                    writtenLog = fallback;
                }
                catch { }
            }

            // Never display a modal dialog if Windows is shutting down / logging off
            if (Form1.IsShuttingDown || Environment.HasShutdownStarted) return;

            lock (LogLock)
            {
                if (_dialogOpen || _reported.Contains(key)) return;
                if (_reported.Count >= 128) _reported.Clear();
                _reported.Add(key);
                _dialogOpen = true;
            }
            try
            {
                MessageBox.Show(
                    $"{(fatal ? "Fatal" : "Error")}: {ex.Message}\n\n" +
                    (writtenLog != null ? $"Logged to:\n{writtenLog}" : $"Could not write crash log:\n{loggingFailure}"),
                    "Predator Control", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
            catch { }
            finally { lock (LogLock) _dialogOpen = false; }
        }

        /// <summary>
        /// Applies persisted hardware preferences (battery limit, RGB, boot sound, USB charging).
        /// batteryOnly = true performs only the headless battery charge enforcement (--boot-limit).
        /// Registry reads use RegistryConfig (HKCU first, then HKLM fallback).
        /// </summary>
        private static void ApplyHardwarePreferences(bool batteryOnly = false)
        {
            try
            {
                int? preference = RegistryConfig.ReadInt("BatteryLimit");
                if (!preference.HasValue) return;
                bool enableLimit = preference == 1;
                using var wmiEarly = new WmiController();
                wmiEarly.SetBatteryChargeLimit(enableLimit);

                if (batteryOnly) return;

                // Keyboard restoration runs once in Form1 after capability detection.
                // Never send generic RGB defaults before the keyboard has been identified.

                // Boot Sound and USB Power-off Charging enforcement
                try
                {
                    int? bs = RegistryConfig.ReadInt("BootSound");
                    if (bs.HasValue) wmiEarly.SetBootSound(bs.Value == 1);
                    int? uc = RegistryConfig.ReadInt("UsbCharging");
                    if (uc.HasValue) wmiEarly.SetUsbCharging(uc.Value == 1);
                }
                catch { }
            }
            catch { }
        }

        internal static bool IsDiagnosticPathAllowed(string path)
        {
            try
            {
                string full = Path.GetFullPath(path);
                if (!full.EndsWith(".json", StringComparison.OrdinalIgnoreCase)) return false;
                foreach (var folder in new[] { Environment.SpecialFolder.Windows, Environment.SpecialFolder.ProgramFiles,
                    Environment.SpecialFolder.ProgramFilesX86, Environment.SpecialFolder.CommonApplicationData })
                {
                    string root = Environment.GetFolderPath(folder);
                    if (root.Length > 0 && full.StartsWith(root.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase)) return false;
                }
                return true;
            }
            catch { return false; }
        }

        [STAThread]
        static void Main(string[] args)
        {
            if (args.Length > 0 && args[0] == "--package-check-uninstaller")
            {
                try
                {
                    if (args.Length != 2) throw new ArgumentException("Expected an uninstaller path.");
                    StartupInstallation.ValidateUninstaller(args[1]);
                    Environment.ExitCode = Form1.IsStartupEnabled() ? 10 : 0;
                }
                catch { Environment.ExitCode = 1; }
                return;
            }
            // Installer maintenance exits before UI hooks, telemetry or hardware preferences.
            if (args.Length == 1 && args[0].StartsWith("--package-", StringComparison.Ordinal))
            {
                try
                {
                    switch (args[0])
                    {
                        case "--package-preflight":
                            StartupInstallation.PrepareDestination();
                            break;
                        case "--package-data-preflight":
                            SecureLaunch.PrepareProtectedDataDirectory();
                            break;
                        case "--package-product":
                            Environment.ExitCode = StartupInstallation.ProductName == "NitroControl" ? 10 : 0;
                            break;
                        case "--package-install-startup":
                        case "--package-install-manual":
                            StartupInstallation.InstallRunningImage();
                            if (!Form1.SetStartupEnabled(args[0] == "--package-install-startup", createShortcut: false))
                                Environment.ExitCode = 21;
                            break;
                        case "--package-stop":
                            using (var gate = StartupInstallation.StopRunningInstance())
                            {
                                try { gate.ReleaseMutex(); } catch { }
                            }
                            break;
                        case "--package-prune":
                            Environment.ExitCode = InstallationCleanup.Run(uninstall: false) ? 0 : 23;
                            break;
                        case "--package-clean-legacy-uninstall":
                            Environment.ExitCode = InstallationCleanup.Run(uninstall: true) ? 0 : 23;
                            break;
                        case "--package-uninstall-check":
                        case "--package-uninstall-full":
                            if (!SecureLaunch.IsAdminOnly(Environment.ProcessPath!))
                                throw new IOException("The installed executable is not protected.");
                            using (var gate = StartupInstallation.StopRunningInstance())
                            {
                                try
                                {
                                    if (!Form1.CleanUninstall())
                                        throw new IOException("Startup cleanup could not be verified.");
                                    if (args[0] == "--package-uninstall-full")
                                        Environment.ExitCode = InstallationCleanup.Run(uninstall: true) ? 0 : 23;
                                }
                                finally { try { gate.ReleaseMutex(); } catch { } }
                            }
                            break;
                        default: throw new ArgumentException("Unknown package command.");
                    }
                }
                catch (Exception ex)
                {
                    Environment.ExitCode = 1;
                    try
                    {
                        string path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                            "PredatorControl", "last-setup-error.txt");
                        SafeFile.WriteText(path, args[0] + Environment.NewLine + ex.Message);
                    }
                    catch { }
                }
                return;
            }
            if (args.Length == 1 && args[0].Equals("--clean-uninstall", StringComparison.OrdinalIgnoreCase))
            {
                Environment.ExitCode = Form1.CleanUninstall() ? 0 : 1;
                return;
            }
            if (args.Length == 2 && args[0] == "--diagnostics")
            {
                // Read-only compatibility mode: bypass startup preferences, service optimization and UI hooks.
                try
                {
                    if (!IsDiagnosticPathAllowed(args[1])) throw new ArgumentException("Diagnostics must be written to a .json file outside system folders.");
                    using var controller = new WmiController(readOnly: true);
                    SafeFile.WriteText(Path.GetFullPath(args[1]), controller.ExportDiagnosticReport());
                }
                catch { Environment.ExitCode = 1; }
                return;
            }
            if (args.Length == 1 && args[0] is "--repair-services" or "--optimize-services")
            {
                ApplicationConfiguration.Initialize();
                bool success;
                if (args[0] == "--repair-services")
                    success = OemServiceManager.AutoRepairForChassis(WmiController.DetectChassisFamily(), forcePrompt: true).success;
                else
                    success = OemServiceManager.OptimizeTelemetryServices();
                Environment.ExitCode = success ? 0 : 1;
                return;
            }
            // Use Normal process priority so background polling never starves foreground or input threads
            try
            {
                using var currentProc = System.Diagnostics.Process.GetCurrentProcess();
                currentProc.PriorityClass = System.Diagnostics.ProcessPriorityClass.Normal;
            }
            catch { }

            if (args.Length > 0 && args[0].Equals("--boot-limit", StringComparison.OrdinalIgnoreCase))
            {
                using var bootLock = SingleInstanceIpc.TryAcquireHardwareLock(SingleInstanceIpc.BootLimitMutexName);
                if (bootLock == null) return; // Another boot-limit instance is already running.
                try { ApplyHardwarePreferences(batteryOnly: true); }
                finally { bootLock.ReleaseMutex(); }
                return;
            }

            if (args.Length > 0 && args[0].Equals("--self-check", StringComparison.OrdinalIgnoreCase))
            {
#if DEBUG
                SelfCheck.Run();
#endif
                return;
            }

            ApplicationConfiguration.Initialize();
            Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);

#if DEBUG
            SelfCheck.Run();
#endif

            Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
            Application.ThreadException += (s, e) => Report(e.Exception, false);

            AppDomain.CurrentDomain.UnhandledException += (s, e) =>
            {
                if (e.ExceptionObject is Exception ex) Report(ex, true);
            };

            SynchronizationContext? syncContext = null;
            var ipcLock = new object();
            var pendingIpcCommands = new Queue<string>();
            bool uiReady = false;
            bool exitRequested = false;

            // Single-Instance Named Pipe IPC:
            // If another instance is running, signal it to toggle/show and terminate immediately.
            bool isPrimary = SingleInstanceIpc.TryAcquireOrSignal("TOGGLE", cmd =>
            {
                lock (ipcLock)
                {
                    if (!uiReady)
                    {
                        if (cmd is "EXIT" or "QUIT") exitRequested = true;
                        else pendingIpcCommands.Enqueue(cmd);
                        return;
                    }
                }

                syncContext?.Post(_ =>
                {
                    try { if (form != null && !form.IsDisposed) form.HandleIpcCommand(cmd); } catch { }
                }, null);
            }, out var ipc);

            if (!isPrimary)
            {
                return;
            }

            // Only the primary instance writes hardware state (secondary IPC launches exit above).
            // Preferences are restored by Form1 after capability resolution.

            WmiController? hardware = null;
            try
            {
                hardware = new WmiController();
                // Read-only discovery runs on a worker before a UI is constructed; telemetry reuses its snapshot.
                Task.Run(() => hardware.Capabilities).GetAwaiter().GetResult();
                form = new Form1(ipc, hardware);
                _ = form.Handle;
                syncContext = SynchronizationContext.Current ?? new WindowsFormsSynchronizationContext();

                List<string>? toReplay = null;
                bool shouldExit;
                lock (ipcLock)
                {
                    shouldExit = exitRequested;
                    if (!shouldExit)
                    {
                        uiReady = true;
                        if (pendingIpcCommands.Count > 0)
                        {
                            toReplay = new List<string>(pendingIpcCommands);
                            pendingIpcCommands.Clear();
                        }
                    }
                }

                if (shouldExit)
                {
                    form.Dispose();
                    hardware.Dispose();
                    ipc?.Dispose();
                    return;
                }

                if (toReplay != null)
                {
                    syncContext.Post(_ =>
                    {
                        foreach (var c in toReplay)
                        {
                            try { if (form != null && !form.IsDisposed) form.HandleIpcCommand(c); } catch { }
                        }
                    }, null);
                }
            }
            catch (Exception ex)
            {
                Report(ex, true);
                hardware?.Dispose();
                ipc?.Dispose();
                return;
            }

            try
            {
                Application.Run(form);
            }
            finally
            {
                DebounceHelper.FlushAll();
                ipc?.Dispose();
            }
        }
    }
}
