// ====================================================================================================
// PREDATOR CONTROL · NATIVE WIN32 LOW-LEVEL KEYBOARD HOOK (WH_KEYBOARD_LL)
// File: src/PredatorKeyHook.cs
//
// 📖 C++ / SYSTEMS DEVELOPER ROSETTA STONE:
// - C++ Equivalent : Windows Low-Level Keyboard Hook procedure (user32.dll / SetWindowsHookExW).
// - Subsystem Role : Intercepts hardware scan codes and virtual keys for the physical Predator / Nitro key
//                    (VK=0xFF, SC=0x75) and Turbo/Mode key before the OS or background bloatware swallows them.
//
// 🔄 C# -> C++ TYPE TRANSLATION REFERENCE:
// - SetWindowsHookEx                  => ::SetWindowsHookExW(WH_KEYBOARD_LL, LowLevelKeyboardProc, hMod, 0)
// - CallNextHookEx                    => ::CallNextHookEx(hHook, nCode, wParam, lParam)
// - UnhookWindowsHookEx               => ::UnhookWindowsHookEx(hHook)
// - KBDLLHOOKSTRUCT                   => tagKBDLLHOOKSTRUCT (winuser.h)
// ====================================================================================================

using System.Diagnostics;
using System.Management;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace PredatorControlApp
{
    [SupportedOSPlatform("windows")]
    public sealed class PredatorKeyHook : IDisposable
    {
        private const int WH_KEYBOARD_LL = 13;
        private const int WM_KEYDOWN = 0x0100;
        private const int WM_KEYUP = 0x0101;
        private const int WM_SYSKEYDOWN = 0x0104;
        private const int WM_SYSKEYUP = 0x0105;

        // Known Acer Predator / Nitro virtual keys
        public const uint VK_LAUNCH_APP2 = 0xB7; // 183 (Predator / Calc / OEM App 2)
        public const uint VK_LAUNCH_APP1 = 0xB6; // 182 (Nitro / OEM App 1)
        public const uint VK_F24 = 0x87;         // 135 (Frequently mapped to Turbo / Mode)
        public const uint VK_F23 = 0x86;         // 134
        // Confirmed hardware: Helios Predator key sends VK=0xFF SC=0x75 (captured via WH_KEYBOARD_LL sniffer)
        public const uint VK_OEM_PREDATOR = 0xFF; // 255 — actual VK emitted by Predator logo key on this hardware

        // Known Acer Predator / Nitro scan codes
        public const uint ACER_SCANCODE_PREDATOR = 0x71;          // 113 (Alias — older firmware)
        public const uint ACER_SCANCODE_PREDATOR_KEY = 0x71;      // 113 (Physical Predator App Key — older firmware)
        public const uint ACER_SCANCODE_PREDATOR_ACTUAL = 0x75;   // 117 — confirmed via hardware sniffer on this unit
        public const uint ACER_SCANCODE_PREDATOR_ALT = 0x6C;      // 108
        public const uint ACER_SCANCODE_MODE_KEY = 0x76;          // 118 (Physical Turbo / Mode Key)
        public const uint ACER_SCANCODE_MODE_EXT = 0x54;          // 84  (Acer extended Mode Scan Code)
        public const uint ACER_SCANCODE_NITRO_1 = 0x6E;           // 110
        public const uint ACER_SCANCODE_NITRO_2 = 0x6D;           // 109
        public const uint LLKHF_EXTENDED = 0x01;

        [StructLayout(LayoutKind.Sequential)]
        public struct KBDLLHOOKSTRUCT
        {
            public uint vkCode;
            public uint scanCode;
            public uint flags;
            public uint time;
            public UIntPtr dwExtraInfo;
        }

        private delegate IntPtr LowLevelKeyboardProc(int nCode, IntPtr wParam, IntPtr lParam);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern IntPtr SetWindowsHookEx(int idHook, LowLevelKeyboardProc lpfn, IntPtr hMod, uint dwThreadId);

        [DllImport("user32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool UnhookWindowsHookEx(IntPtr hhk);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern IntPtr CallNextHookEx(IntPtr hhk, int nCode, IntPtr wParam, IntPtr lParam);

        [DllImport("kernel32.dll", CharSet = CharSet.Auto, SetLastError = true)]
        private static extern IntPtr GetModuleHandle(string? lpModuleName);

        private static int _activeHookCount;
        internal static bool IsLowLevelHookActive => Volatile.Read(ref _activeHookCount) > 0;

        private IntPtr _hookId = IntPtr.Zero;
        private readonly LowLevelKeyboardProc _proc;
        private ManagementEventWatcher? _wmiWatcherApg;
        private ManagementEventWatcher? _wmiWatcherAcer;
        private long _lastPredatorTriggerTick = 0;
        private long _lastModeTriggerTick = 0;
        private int _disposed;
        private int _suppressedWinMask;
        private readonly AcerChassisFamily _chassisFamily;

        public event Action? PredatorKeyPressed;
        public event Action? ModeKeyPressed;

        public PredatorKeyHook(AcerChassisFamily chassisFamily = AcerChassisFamily.Predator)
        {
            _chassisFamily = chassisFamily;
            _proc = HookCallback;
            InstallHook();
            if (_chassisFamily is AcerChassisFamily.Predator or AcerChassisFamily.Nitro)
            {
                _ = Task.Run(() => StartWmiWatchers());
                // Persistent AppKey registration belongs to the explicit startup-toggle action.
            }
        }

        private void InstallHook()
        {
            try
            {
                using var curProcess = Process.GetCurrentProcess();
                using var curModule = curProcess.MainModule;
                IntPtr moduleHandle = curModule != null ? GetModuleHandle(curModule.ModuleName) : IntPtr.Zero;

                _hookId = SetWindowsHookEx(WH_KEYBOARD_LL, _proc, moduleHandle, 0);

                if (_hookId == IntPtr.Zero)
                {
                    _hookId = SetWindowsHookEx(WH_KEYBOARD_LL, _proc, GetModuleHandle(null), 0);
                }

                if (_hookId != IntPtr.Zero)
                {
                    Interlocked.Increment(ref _activeHookCount);
                }
            }
            catch (Exception ex)
            {
                Program.Report(ex, false);
            }
        }

        private void StartWmiWatchers()
        {
            if (Volatile.Read(ref _disposed) != 0) return;

            // 1. APGeEvent Watcher: Used by AcerHardwareService.exe for Turbo/Mode key notifications
            ManagementEventWatcher? apg = null;
            try
            {
                var scope = new ManagementScope(@"root\wmi");
                scope.Connect();

                var queryApg = new EventQuery("SELECT * FROM APGeEvent");
                apg = new ManagementEventWatcher(scope, queryApg);
                apg.EventArrived += (s, e) =>
                {
                    if (Volatile.Read(ref _disposed) != 0) return;
                    try
                    {
                        var detail = e.NewEvent.Properties["EventDetail"]?.Value as byte[];
                        if (detail != null && detail.Length > 1)
                        {
                            // In AcerHardwareService.exe: detail[1] == 4 || detail[1] == 5 || (detail[1] == 0x10 && detail[2] == 0x07)
                            if (detail[1] == 0x04 || detail[1] == 0x05 ||
                                (detail.Length > 2 && detail[1] == 0x10 && detail[2] == 0x07))
                            {
                                TriggerModeKey();
                                return;
                            }
                        }
                    }
                    catch { }
                };
                apg.Start();
                _wmiWatcherApg = apg;
                apg = null;
                if (Volatile.Read(ref _disposed) != 0)
                {
                    var leaked = Interlocked.Exchange(ref _wmiWatcherApg, null);
                    if (leaked != null)
                    {
                        try { leaked.Stop(); } catch { }
                        leaked.Dispose();
                    }
                }
            }
            catch
            {
                try { apg?.Dispose(); } catch { }
            }

            if (Volatile.Read(ref _disposed) != 0) return;

            // 2. AcerGenericEvent Watcher
            ManagementEventWatcher? acer = null;
            try
            {
                var scope = new ManagementScope(@"root\wmi");
                scope.Connect();

                var queryAcer = new EventQuery("SELECT * FROM AcerGenericEvent");
                acer = new ManagementEventWatcher(scope, queryAcer);
                acer.EventArrived += (s, e) =>
                {
                    if (Volatile.Read(ref _disposed) != 0) return;
                    try
                    {
                        var detail = e.NewEvent.Properties["EventDetail"]?.Value as byte[];
                        if (detail != null && detail.Length > 1)
                        {
                            if (detail[1] == 0x04 || detail[1] == 0x05 ||
                                (detail.Length > 2 && detail[1] == 0x10 && detail[2] == 0x07))
                            {
                                TriggerModeKey();
                                return;
                            }
                        }
                    }
                    catch { }
                };
                acer.Start();
                _wmiWatcherAcer = acer;
                acer = null;
                if (Volatile.Read(ref _disposed) != 0)
                {
                    var leaked = Interlocked.Exchange(ref _wmiWatcherAcer, null);
                    if (leaked != null)
                    {
                        try { leaked.Stop(); } catch { }
                        leaked.Dispose();
                    }
                }
            }
            catch
            {
                try { acer?.Dispose(); } catch { }
            }
        }

        public void TriggerPredatorKey()
        {
            if (Volatile.Read(ref _disposed) != 0) return;
            long now = Environment.TickCount64;
            long prev = Interlocked.Read(ref _lastPredatorTriggerTick);
            if (now - prev < 350) return;
            if (Interlocked.CompareExchange(ref _lastPredatorTriggerTick, now, prev) != prev) return;

            Task.Run(() =>
            {
                if (Volatile.Read(ref _disposed) != 0) return;
                try { PredatorKeyPressed?.Invoke(); } catch (Exception ex) { Program.Report(ex, false); }
            });
        }

        // Backward-compatibility alias
        public void TriggerKey() => TriggerPredatorKey();

        public void TriggerModeKey()
        {
            if (Volatile.Read(ref _disposed) != 0) return;
            long now = Environment.TickCount64;
            long prev = Interlocked.Read(ref _lastModeTriggerTick);
            if (now - prev < 350) return;
            if (Interlocked.CompareExchange(ref _lastModeTriggerTick, now, prev) != prev) return;

            Task.Run(() =>
            {
                if (Volatile.Read(ref _disposed) != 0) return;
                try { ModeKeyPressed?.Invoke(); } catch (Exception ex) { Program.Report(ex, false); }
            });
        }

        public static bool IsModeKey(uint vkCode, uint scanCode, uint flags) =>
            IsModeKey(vkCode, scanCode, flags, AcerChassisFamily.Predator);

        public static bool IsModeKey(uint vkCode, uint scanCode, uint flags, AcerChassisFamily chassisFamily)
        {
            if (chassisFamily is not (AcerChassisFamily.Predator or AcerChassisFamily.Nitro))
                return false;

            // Match confirmed virtual key code AND scan code together
            if (vkCode == VK_OEM_PREDATOR && scanCode == ACER_SCANCODE_MODE_KEY) // 0x76
                return true;

            return false;
        }

        public static bool IsPredatorKey(uint vkCode, uint scanCode, uint flags) =>
            IsPredatorKey(vkCode, scanCode, flags, AcerChassisFamily.Predator);

        public static bool IsPredatorKey(uint vkCode, uint scanCode, uint flags, AcerChassisFamily chassisFamily)
        {
            if (chassisFamily is not (AcerChassisFamily.Predator or AcerChassisFamily.Nitro))
                return false;

            // Match confirmed virtual key code AND scan code together
            // Confirmed hardware: VK=0xFF + SC=0x75 — actual Predator logo key on this unit (captured via sniffer)
            if (vkCode == VK_OEM_PREDATOR && scanCode == ACER_SCANCODE_PREDATOR_ACTUAL) // 0x75
                return true;

            // Physical Predator key scan codes (older firmware / other Acer models)
            if (vkCode == VK_OEM_PREDATOR && scanCode == ACER_SCANCODE_PREDATOR_KEY) // 0x71
                return true;

            // Nitro OEM App 1 key
            if (vkCode == VK_LAUNCH_APP1 && scanCode == ACER_SCANCODE_NITRO_1) // 0x6E
                return true;
            if (vkCode == VK_OEM_PREDATOR && scanCode == ACER_SCANCODE_NITRO_1) // 0x6E
                return true;

            return false;
        }

        /// <summary>
        /// In-Game Windows Key &amp; Menu Key Lock state.
        /// When true, suppresses VK_LWIN (0x5B), VK_RWIN (0x5C), and VK_APPS (0x5D).
        /// </summary>
        public static volatile bool IsWinKeyLocked = false;

        public static void SetWinKeyLocked(bool locked)
        {
            IsWinKeyLocked = locked;
        }

        private IntPtr HookCallback(int nCode, IntPtr wParam, IntPtr lParam)
        {
            try
            {
                if (nCode >= 0 && (wParam == (IntPtr)WM_KEYDOWN || wParam == (IntPtr)WM_SYSKEYDOWN || wParam == (IntPtr)WM_KEYUP || wParam == (IntPtr)WM_SYSKEYUP))
                {
                    var kb = Marshal.PtrToStructure<KBDLLHOOKSTRUCT>(lParam);

                    // Ignore injected/synthetic events (LLKHF_INJECTED = 0x10) to prevent feedback loops
                    if ((kb.flags & 0x10) != 0)
                        return CallNextHookEx(_hookId, nCode, wParam, lParam);

                    // IN-GAME WINDOWS KEY & MENU KEY LOCK:
                    // Suppress Left/Right Windows keys (0x5B, 0x5C) and Application/Menu key (0x5D).
                    // Track suppressed keydowns so a matching keyup is never swallowed if lock turns on mid-press (or stuck if turned off).
                    if (kb.vkCode is 0x5B or 0x5C or 0x5D)
                    {
                        int bit = 1 << (int)(kb.vkCode - 0x5B);
                        bool isKeyUp = wParam == (IntPtr)WM_KEYUP || wParam == (IntPtr)WM_SYSKEYUP;
                        if (isKeyUp)
                        {
                            if ((_suppressedWinMask & bit) != 0)
                            {
                                _suppressedWinMask &= ~bit;
                                return (IntPtr)1;
                            }
                            return CallNextHookEx(_hookId, nCode, wParam, lParam);
                        }
                        if (IsWinKeyLocked)
                        {
                            _suppressedWinMask |= bit;
                            return (IntPtr)1;
                        }
                    }

                    // CRITICAL SAFETY FILTER:
                    // NEVER intercept Windows keys, modifier keys, or normal typing keys!
                    if (kb.vkCode == 0x5B || kb.vkCode == 0x5C || // VK_LWIN, VK_RWIN
                        kb.vkCode == 0x10 || kb.vkCode == 0x11 || kb.vkCode == 0x12 || // Shift, Ctrl, Alt
                        kb.vkCode == 0x14 || kb.vkCode == 0x1B || kb.vkCode == 0x09 || // Caps, Esc, Tab
                        kb.vkCode == 0x0D || kb.vkCode == 0x20)                         // Enter, Space
                    {
                        return CallNextHookEx(_hookId, nCode, wParam, lParam);
                    }

                    // 1. Check Mode Button
                    if (IsModeKey(kb.vkCode, kb.scanCode, kb.flags, _chassisFamily))
                    {
                        if (wParam == (IntPtr)WM_KEYDOWN || wParam == (IntPtr)WM_SYSKEYDOWN)
                        {
                            TriggerModeKey();
                        }
                        return (IntPtr)1; // Suppress OEM key from Windows default handler
                    }

                    // 2. Check Predator App Key
                    if (IsPredatorKey(kb.vkCode, kb.scanCode, kb.flags, _chassisFamily))
                    {
                        if (wParam == (IntPtr)WM_KEYDOWN || wParam == (IntPtr)WM_SYSKEYDOWN)
                        {
                            TriggerPredatorKey();
                        }
                        return (IntPtr)1; // Suppress OEM key
                    }
                }
            }
            catch { }

            return CallNextHookEx(_hookId, nCode, wParam, lParam);
        }

        private static readonly string[] AppKeyIds = { "18", "17" };
        private const string AppKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Explorer\AppKey\";

        /// <summary>
        /// Registers PredatorControlApp (quoted path) as the ShellExecute target for Windows AppKey 18 / 17 in HKCU.
        /// </summary>
        public static void RegisterAppKeyInRegistry(string? installedExecutable = null)
        {
            try
            {
                string exePath = installedExecutable ?? Environment.ProcessPath ?? Application.ExecutablePath;
                string quoted = "\"" + exePath + "\"";

                foreach (var k in AppKeyIds)
                {
                    try
                    {
                        using var key = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(AppKeyPath + k);
                        key?.SetValue("ShellExecute", quoted);
                    }
                    catch { }
                }
            }
            catch { }
        }

        /// <summary>Removes the per-user AppKey registrations created by RegisterAppKeyInRegistry.</summary>
        public static void UnregisterAppKeyInRegistry()
        {
            foreach (var k in AppKeyIds)
            {
                try { Microsoft.Win32.Registry.CurrentUser.DeleteSubKeyTree(AppKeyPath + k, false); } catch { }
            }
        }
        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0) return;

            IntPtr hook = Interlocked.Exchange(ref _hookId, IntPtr.Zero);
            if (hook != IntPtr.Zero)
            {
                Interlocked.Decrement(ref _activeHookCount);
                UnhookWindowsHookEx(hook);
            }

            var apg = Interlocked.Exchange(ref _wmiWatcherApg, null);
            var acer = Interlocked.Exchange(ref _wmiWatcherAcer, null);
            if (apg != null || acer != null)
            {
                _ = Task.Run(() =>
                {
                    try { apg?.Stop(); apg?.Dispose(); } catch { }
                    try { acer?.Stop(); acer?.Dispose(); } catch { }
                });
            }
        }
    }
}
