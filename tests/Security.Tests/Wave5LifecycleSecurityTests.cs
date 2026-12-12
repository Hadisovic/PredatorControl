using System.Diagnostics;
using System.Drawing;
using System.IO.Pipes;
using System.Reflection;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using PredatorControlApp;

internal static class Wave5LifecycleSecurityTests
{
    private const BindingFlags Static = BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.Static;

    internal static async Task Run(Assembly assembly, Func<string, Func<Task<bool>>, Task> check)
    {
        await check("boot-limit mutex is distinct from primary GUI single-instance mutex", () =>
        {
            var tryAcquire = typeof(SingleInstanceIpc).GetMethod("TryAcquireHardwareLock", Static)!;
            string bootName = (string)typeof(SingleInstanceIpc).GetField("BootLimitMutexName", Static)!.GetRawConstantValue()!;
            string primaryName = (string)typeof(SingleInstanceIpc).GetField("MutexName", Static)!.GetRawConstantValue()!;
            if (bootName == primaryName) return Task.FromResult(false);

            string uniqueBoot = bootName + "_Test_" + Guid.NewGuid().ToString("N");
            using var bootLock = (Mutex?)tryAcquire.Invoke(null, [uniqueBoot]);
            if (bootLock == null) return Task.FromResult(false);
            try
            {
                string uniquePrimary = primaryName + "_Test_" + Guid.NewGuid().ToString("N");
                using var primaryLock = (Mutex?)tryAcquire.Invoke(null, [uniquePrimary]);
                if (primaryLock == null) return Task.FromResult(false);
                try { return Task.FromResult(true); }
                finally { try { primaryLock.ReleaseMutex(); } catch { } }
            }
            finally
            {
                try { bootLock.ReleaseMutex(); } catch { }
            }
        });

        await check("IPC pipe name is scoped to current user and session", () =>
        {
            var getPipeName = typeof(SingleInstanceIpc).GetMethod("GetPipeName", Static)!;
            string pipeName = (string)getPipeName.Invoke(null, null)!;
            using var identity = WindowsIdentity.GetCurrent();
            using var proc = Process.GetCurrentProcess();
            bool hasSession = pipeName.Contains($"_S{proc.SessionId}_", StringComparison.Ordinal);
            bool hasSid = identity.User != null && pipeName.Contains(identity.User.Value, StringComparison.Ordinal);
            return Task.FromResult(hasSession && hasSid);
        });

        await check("IsTrustedPipeServer and AuthorizeClient succeed on real pipe with ReadPermissions", async () =>
        {
            var isTrusted = typeof(SingleInstanceIpc).GetMethod("IsTrustedPipeServer", Static)!;
            var authorize = typeof(SingleInstanceIpc).GetMethod("AuthorizeClient", Static)!;
            string testPipe = "PredatorControl_Wave5_IpcTest_" + Guid.NewGuid().ToString("N");
            var pipeSecurity = new PipeSecurity();
            pipeSecurity.SetAccessRuleProtection(true, false);
            using (var id = WindowsIdentity.GetCurrent())
            {
                pipeSecurity.AddAccessRule(new PipeAccessRule(
                    id.User!,
                    PipeAccessRights.ReadData | PipeAccessRights.WriteData | PipeAccessRights.ReadAttributes | PipeAccessRights.ReadPermissions | PipeAccessRights.Synchronize,
                    AccessControlType.Allow));
            }

            using var server = NamedPipeServerStreamAcl.Create(
                testPipe, PipeDirection.In, 4, PipeTransmissionMode.Byte,
                PipeOptions.Asynchronous, 0, 0, pipeSecurity);

            using var cts = new CancellationTokenSource(5000);
            var readCmd = typeof(SingleInstanceIpc).GetMethod("ReadCommandAsync", Static)!;
            var serverTask = Task.Run(async () =>
            {
                await server.WaitForConnectionAsync(cts.Token);
                string? line = await (Task<string?>)readCmd.Invoke(null, [server, cts.Token])!;
                bool clientAuthorized = (bool)authorize.Invoke(null, [server, "TOGGLE"])!;
                return (line, clientAuthorized);
            });

            bool serverTrusted;
            using (var client = new NamedPipeClientStream(".", testPipe,
                PipeAccessRights.WriteData | PipeAccessRights.ReadAttributes | PipeAccessRights.ReadPermissions | PipeAccessRights.Synchronize,
                PipeOptions.Asynchronous, TokenImpersonationLevel.Identification, HandleInheritability.None))
            {
                await client.ConnectAsync(cts.Token);
                serverTrusted = (bool)isTrusted.Invoke(null, [client.SafePipeHandle])!;
                await client.WriteAsync(Encoding.UTF8.GetBytes("TOGGLE\n"), cts.Token);
            }

            var (line, clientAuthorized) = await serverTask;
            return serverTrusted && line == "TOGGLE" && clientAuthorized;
        });

        await check("DebounceHelper rejects negative delay and FlushAll waits for in-flight actions", () =>
        {
            bool threw = false;
            try { DebounceHelper.Debounce("neg-test", () => { }, -1); }
            catch (ArgumentOutOfRangeException) { threw = true; }
            if (!threw) return Task.FromResult(false);

            bool finished = false;
            DebounceHelper.Debounce("inflight-test", () =>
            {
                Thread.Sleep(150);
                finished = true;
            }, 10);
            Thread.Sleep(60); // let Task.Delay fire so action is in-flight
            DebounceHelper.FlushAll();
            return Task.FromResult(finished);
        });

        await check("SafeFile.DeleteTree removes read-only files and unlinks junctions without deleting target", () =>
        {
            string root = Path.Combine(Path.GetTempPath(), "PredatorControl_Wave5_SafeFile_" + Guid.NewGuid().ToString("N"));
            string targetDir = Path.Combine(Path.GetTempPath(), "PredatorControl_Wave5_Target_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(root);
            Directory.CreateDirectory(targetDir);
            string targetFile = Path.Combine(targetDir, "keep.txt");
            File.WriteAllText(targetFile, "preserve");
            try
            {
                string roFile = Path.Combine(root, "readonly.txt");
                File.WriteAllText(roFile, "ro");
                File.SetAttributes(roFile, FileAttributes.ReadOnly);

                string junction = Path.Combine(root, "link");
                using (var mklink = Process.Start(new ProcessStartInfo("cmd.exe", $"/c mklink /J \"{junction}\" \"{targetDir}\"")
                {
                    CreateNoWindow = true,
                    UseShellExecute = false
                })!)
                {
                    mklink.WaitForExit(5000);
                    if (mklink.ExitCode != 0) return Task.FromResult(false);
                }

                var safeFile = assembly.GetType("PredatorControlApp.SafeFile")!;
                var deleteTree = safeFile.GetMethod("DeleteTree", Static)!;
                deleteTree.Invoke(null, [root, true]);
                return Task.FromResult(!Directory.Exists(root) && File.Exists(targetFile));
            }
            finally
            {
                try { if (Directory.Exists(root)) Directory.Delete(root, true); } catch { }
                try { if (Directory.Exists(targetDir)) Directory.Delete(targetDir, true); } catch { }
            }
        });

        await check("SecureLaunch AncestorWrite includes GenericAll and IsTrusted rejects CreatorOwner", () =>
        {
            var secure = assembly.GetType("PredatorControlApp.SecureLaunch")!;
            var ancestorWrite = (FileSystemRights)secure.GetField("AncestorWrite", Static)!.GetValue(null)!;
            var isTrusted = secure.GetMethod("IsTrusted", Static)!;
            var creatorOwner = new SecurityIdentifier(WellKnownSidType.CreatorOwnerSid, null);
            bool hasGenericAll = (ancestorWrite & (FileSystemRights)0x10000000) != 0;
            bool rejectsCreatorOwner = !(bool)isTrusted.Invoke(null, [creatorOwner])!;
            return Task.FromResult(hasGenericAll && rejectsCreatorOwner);
        });

        await check("Updater.IsTrustedUpdateUri restricts GitHub repo path and CDN hosts", () =>
        {
            var updater = assembly.GetType("PredatorControlApp.Updater")!;
            var isTrusted = updater.GetMethod("IsTrustedUpdateUri", Static)!;
            bool allowRepo = (bool)isTrusted.Invoke(null, [new Uri("https://github.com/Hadisovic/PredatorControl/releases/download/v1.4.5/app.exe")])!;
            bool allowCdn = (bool)isTrusted.Invoke(null, [new Uri("https://objects.githubusercontent.com/github-production-release-asset/123")])!;
            bool rejectOtherRepo = !(bool)isTrusted.Invoke(null, [new Uri("https://github.com/attacker/evil/releases/download/v1/app.exe")])!;
            bool rejectRandomSub = !(bool)isTrusted.Invoke(null, [new Uri("https://evil.githubusercontent.com/payload.exe")])!;
            return Task.FromResult(allowRepo && allowCdn && rejectOtherRepo && rejectRandomSub);
        });

        await check("Updater.BuildUpdateScript uses ping waiter and copy replacement without timeout.exe or move", () =>
        {
            var updater = assembly.GetType("PredatorControlApp.Updater")!;
            var build = updater.GetMethod("BuildUpdateScript", Static)!;
            string script = (string)build.Invoke(null, [123, @"C:\fixture\staged.exe", @"C:\fixture\app.exe", @"C:\fixture\backup.exe", @"C:\fixture\stage", new string('a', 64)])!;
            bool usesPing = script.Contains("ping.exe", StringComparison.OrdinalIgnoreCase) && !script.Contains("timeout.exe", StringComparison.OrdinalIgnoreCase);
            bool usesCopy = script.Contains("copy /y \"%STAGED%\" \"%TARGET%\"", StringComparison.OrdinalIgnoreCase) && !script.Contains("move /y \"%STAGED%\"", StringComparison.OrdinalIgnoreCase);
            return Task.FromResult(usesPing && usesCopy);
        });

        await check("ThemeManager.ApplyChassisDefault applies NitroCrimson without WMI in cctor", () =>
        {
            var apply = typeof(ThemeManager).GetMethod("ApplyChassisDefault", Static)!;
            apply.Invoke(null, [AcerChassisFamily.Nitro]);
            bool isNitro = ThemeManager.Current.Mode == ThemeMode.NitroCrimson;
            apply.Invoke(null, [AcerChassisFamily.Predator]);
            return Task.FromResult(isNitro);
        });
    }
}
