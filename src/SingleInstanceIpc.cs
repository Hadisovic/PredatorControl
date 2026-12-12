using System.IO.Pipes;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace PredatorControlApp
{
    public sealed class SingleInstanceIpc : IDisposable
    {
        private const string MutexName = @"Global\AcerPredatorControl_SingleInstance_Mutex_999";
        internal const string BootLimitMutexName = @"Global\AcerPredatorControl_BootLimit_Mutex_999";
        private const int TokenSessionIdClass = 12;
        private const int SeKernelObject = 6;
        private const uint OwnerSecurityInformation = 1;

        [DllImport("advapi32.dll", SetLastError = true)]
        private static extern bool GetTokenInformation(
            SafeAccessTokenHandle tokenHandle,
            int tokenInformationClass,
            out uint tokenInformation,
            uint tokenInformationLength,
            out uint returnLength);

        [DllImport("advapi32.dll", SetLastError = true)]
        private static extern uint GetSecurityInfo(
            SafeHandle handle,
            int objectType,
            uint securityInfo,
            out IntPtr ppsidOwner,
            out IntPtr ppsidGroup,
            out IntPtr ppDacl,
            out IntPtr ppSacl,
            out IntPtr ppSecurityDescriptor);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern IntPtr LocalFree(IntPtr hMem);

        private static string GetPipeName()
        {
            using var identity = WindowsIdentity.GetCurrent();
            string sid = identity.User?.Value ?? "unknown";
            using var proc = Process.GetCurrentProcess();
            return $"AcerPredatorControl_IPC_Pipe_S{proc.SessionId}_{sid}";
        }

        internal static bool IsCommandAllowed(string command, bool sameUser, bool sameSession, bool elevated) =>
            sameUser && sameSession && (command is "TOGGLE" or "SHOW" ||
                elevated && command is "CYCLE_MODE" or "MODE" or "EXIT" or "QUIT");

        internal static bool AuthorizeClient(NamedPipeServerStream pipe, string command)
        {
            try
            {
                using var owner = WindowsIdentity.GetCurrent();
                using var current = Process.GetCurrentProcess();
                uint currentSessionId = (uint)current.SessionId;
                bool allowed = false;
                // Use the pipe's authenticated token, never a caller-supplied PID or secret.
                // Reading TokenSessionId from the impersonation token works even if the short-lived client already exited.
                pipe.RunAsClient(() =>
                {
                    using var identity = WindowsIdentity.GetCurrent(ifImpersonating: true);
                    if (identity == null) return;
                    if (!GetTokenInformation(identity.AccessToken, TokenSessionIdClass, out uint clientSessionId, sizeof(uint), out _))
                        return;
                    bool sameSession = clientSessionId == currentSessionId;
                    allowed = IsCommandAllowed(command, identity.User == owner.User,
                        sameSession, new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator));
                });
                return allowed;
            }
            catch { return false; }
        }

        private readonly Mutex _mutex;
        private readonly CancellationTokenSource _cts = new();
        private readonly Action<string> _onCommandReceived;
        private readonly SemaphoreSlim _connectionSlots = new(4, 4);
        private Task? _serverTask;
        private int _disposed;

        private SingleInstanceIpc(Mutex mutex, Action<string> onCommandReceived)
        {
            _mutex = mutex;
            _onCommandReceived = onCommandReceived;
            StartServerLoop();
        }

        public static bool TryAcquireOrSignal(string command, Action<string> onCommandReceived, out SingleInstanceIpc? instance)
        {
            instance = null;
            var mutex = TryAcquireHardwareLock();
            if (mutex != null)
            {
                instance = new SingleInstanceIpc(mutex, onCommandReceived);
                return true;
            }

            // Another instance holds the mutex (possibly still initializing before its pipe is listening).
            // Retry signalling or re-acquiring the mutex for up to 20s.
            long deadline = Environment.TickCount64 + 20_000;
            while (true)
            {
                if (SignalRunningInstance(command))
                    return false;

                if (Environment.TickCount64 >= deadline)
                    return false;

                Thread.Sleep(250);

                mutex = TryAcquireHardwareLock();
                if (mutex != null)
                {
                    instance = new SingleInstanceIpc(mutex, onCommandReceived);
                    return true;
                }
            }
        }

        internal static Mutex? TryAcquireHardwareLock(string name = MutexName)
        {
            try
            {
                var mutex = new Mutex(true, name, out bool created);
                if (created) return mutex;
                mutex.Dispose();
                return null;
            }
            catch (UnauthorizedAccessException) { return null; }
            // Other failures propagate: never grant primary status without a lock.
        }

        private static bool IsTrustedPipeServer(SafePipeHandle handle)
        {
            IntPtr pSd = IntPtr.Zero;
            try
            {
                if (GetSecurityInfo(handle, SeKernelObject, OwnerSecurityInformation,
                    out IntPtr pOwner, out _, out _, out _, out pSd) != 0 || pOwner == IntPtr.Zero)
                    return false;

                var ownerSid = new SecurityIdentifier(pOwner);
                using var current = WindowsIdentity.GetCurrent();
                return ownerSid == current.User ||
                       ownerSid.IsWellKnown(WellKnownSidType.BuiltinAdministratorsSid) ||
                       ownerSid.IsWellKnown(WellKnownSidType.LocalSystemSid);
            }
            catch
            {
                return false;
            }
            finally
            {
                if (pSd != IntPtr.Zero) LocalFree(pSd);
            }
        }

        public static bool SignalRunningInstance(string command, int timeoutMs = 1200)
        {
            if (string.IsNullOrEmpty(command) || command.Length > 256 || command.IndexOfAny(['\r', '\n']) >= 0 || timeoutMs <= 0) return false;
            try
            {
                using var deadline = new CancellationTokenSource(timeoutMs);
                using var client = new NamedPipeClientStream(".", GetPipeName(),
                    PipeAccessRights.WriteData | PipeAccessRights.ReadAttributes | PipeAccessRights.ReadPermissions | PipeAccessRights.Synchronize,
                    PipeOptions.Asynchronous, TokenImpersonationLevel.Identification, HandleInheritability.None);
                client.ConnectAsync(deadline.Token).GetAwaiter().GetResult();
                if (!IsTrustedPipeServer(client.SafePipeHandle))
                    return false;
                // No drain/flush wait on an untrusted server; cancellation also bounds a stalled write.
                client.WriteAsync(Encoding.UTF8.GetBytes(command + "\n"), deadline.Token).AsTask().GetAwaiter().GetResult();
                return true;
            }
            catch
            {
                return false;
            }
        }

        internal static async Task<string?> ReadCommandAsync(Stream stream, CancellationToken token)
        {
            using var reader = new StreamReader(stream, Encoding.UTF8, false, 256, leaveOpen: true);
            var command = new StringBuilder(256);
            var ch = new char[1];
            while (await reader.ReadAsync(ch.AsMemory(), token) != 0)
            {
                if (ch[0] == '\n') return command.ToString().TrimEnd('\r');
                if (command.Length >= 256) return null;
                command.Append(ch[0]);
            }
            return command.Length == 0 ? null : command.ToString().TrimEnd('\r');
        }

        private async Task HandleClientAsync(NamedPipeServerStream server, CancellationToken token)
        {
            try
            {
                using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
                deadline.CancelAfter(TimeSpan.FromSeconds(1));
                string? line;
                try { line = await ReadCommandAsync(server, deadline.Token); }
                catch (OperationCanceledException) { return; }

                if (!string.IsNullOrEmpty(line) && AuthorizeClient(server, line))
                {
                    try { _onCommandReceived(line); } catch { }
                    await Task.Delay(250, token); // Bound UI dispatch from repeated local activation requests.
                }
            }
            catch { }
            finally
            {
                try { server.Dispose(); } catch { }
                try { _connectionSlots.Release(); } catch { }
            }
        }

        private void StartServerLoop()
        {
            var token = _cts.Token;
            string pipeName = GetPipeName();
            var pipeSecurity = new PipeSecurity();
            pipeSecurity.SetAccessRuleProtection(true, false);
            using (var currentIdentity = WindowsIdentity.GetCurrent())
            {
                if (currentIdentity.User != null)
                {
                    pipeSecurity.AddAccessRule(new PipeAccessRule(
                        currentIdentity.User,
                        PipeAccessRights.ReadData | PipeAccessRights.WriteData | PipeAccessRights.ReadAttributes | PipeAccessRights.ReadPermissions | PipeAccessRights.Synchronize,
                        AccessControlType.Allow));
                }
            }

            _serverTask = Task.Run(async () =>
            {
                while (!token.IsCancellationRequested)
                {
                    NamedPipeServerStream? server = null;
                    bool slotAcquired = false;
                    try
                    {
                        await _connectionSlots.WaitAsync(token);
                        slotAcquired = true;

                        server = NamedPipeServerStreamAcl.Create(
                            pipeName,
                            PipeDirection.In,
                            4,
                            PipeTransmissionMode.Byte,
                            PipeOptions.Asynchronous,
                            0, 0,
                            pipeSecurity);

                        await server.WaitForConnectionAsync(token);
                        var accepted = server;
                        server = null;
                        slotAcquired = false;
                        _ = Task.Run(() => HandleClientAsync(accepted, token), CancellationToken.None);
                    }
                    catch (OperationCanceledException)
                    {
                        break;
                    }
                    catch
                    {
                        // Delay briefly on unexpected socket/pipe error before retrying
                        try { await Task.Delay(250, token); } catch { break; }
                    }
                    finally
                    {
                        server?.Dispose();
                        if (slotAcquired)
                        {
                            try { _connectionSlots.Release(); } catch { }
                        }
                    }
                }
            });
        }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
            _cts.Cancel();
            try { _serverTask?.Wait(2000); } catch { }
            _cts.Dispose();
            _connectionSlots.Dispose();
            try
            {
                _mutex.ReleaseMutex();
            }
            catch { }
            _mutex.Dispose();
        }
    }
}
