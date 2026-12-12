using System.Diagnostics.CodeAnalysis;
using System.IO.MemoryMappedFiles;
using System.Runtime.InteropServices;
using System.Security.Cryptography;

namespace PredatorControlApp;

internal static class StartupInstallation
{
    internal static string ProductName => WmiController.DetectChassisFamily() == AcerChassisFamily.Nitro
        ? "NitroControl" : "PredatorControl";
    internal static string Root => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), ProductName);

    internal static Mutex StopRunningInstance()
    {
        var gate = SingleInstanceIpc.TryAcquireHardwareLock();
        if (gate != null) return gate;
        SingleInstanceIpc.SignalRunningInstance("EXIT");
        long deadline = Environment.TickCount64 + 5000;
        do
        {
            Thread.Sleep(100);
            gate = SingleInstanceIpc.TryAcquireHardwareLock();
            if (gate != null) return gate;
        } while (Environment.TickCount64 < deadline);
        throw new IOException("Close all running copies of Predator Control and try again.");
    }
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern IntPtr GetModuleHandleW(string? name);
    [DllImport("ntdll.dll", ExactSpelling = true)]
    private static extern int NtAreMappedFilesTheSame(IntPtr image, IntPtr data);

    internal static void VerifyRunningImage(FileStream source)
    {
        using var mapping = MemoryMappedFile.CreateFromFile(source, null, 0, MemoryMappedFileAccess.Read,
            HandleInheritability.None, leaveOpen: true);
        using var view = mapping.CreateViewAccessor(0, 0, MemoryMappedFileAccess.Read);
        var image = GetModuleHandleW(null);
        if (image == IntPtr.Zero || NtAreMappedFilesTheSame(image, view.SafeMemoryMappedViewHandle.DangerousGetHandle()) != 0)
            throw new IOException("The source file is not the running executable. Close this copy and reopen the original download.");
        GC.KeepAlive(view);
    }

    [UnconditionalSuppressMessage("SingleFile", "IL3000", Justification = "Installation explicitly rejects non-bundled development builds.")]
    internal static string InstallRunningImage()
    {
        if (!string.IsNullOrEmpty(typeof(StartupInstallation).Assembly.Location))
            throw new InvalidOperationException("Use the published standalone or win-x64 single-file executable to enable startup.");
        string current = Environment.ProcessPath ?? throw new IOException("Cannot identify the running executable.");
        // Native handle-relative traversal rejects reparse ancestors and hardlinks; the returned handle
        // denies write/delete sharing and stays open through image identity, hash, copy and publication.
        using var source = SafeFile.OpenRead(current);
        VerifyRunningImage(source);
        if (current.Equals(Path.Combine(Root, ProductName + ".exe"), StringComparison.OrdinalIgnoreCase) &&
            SecureLaunch.IsAdminOnly(current))
            return current;

        // Portable Start with Windows: stage a hash-verified, admin-only copy under PredatorControlData\portable
        // so SYSTEM/HighestAvailable scheduled tasks never point into user-writable folders (Downloads/Desktop).
        SecureLaunch.CreateAdminOnlyDirectory(SecureLaunch.ProtectedDataDir);
        string portableDir = SecureLaunch.CreateAdminOnlyDirectory(
            Path.Combine(SecureLaunch.ProtectedDataDir, "portable"), usersMayRead: true);
        source.Position = 0;
        string hash = Convert.ToHexString(SHA256.HashData(source)).ToLowerInvariant();
        string destination = Path.Combine(portableDir, ProductName + ".exe");
        string tempPath = Path.Combine(portableDir, ".staging-" + Guid.NewGuid().ToString("N") + ".exe");
        try
        {
            source.Position = 0;
            using (var output = new FileStream(tempPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                source.CopyTo(output);
                output.Flush(flushToDisk: true);
            }
            VerifyInstalled(tempPath, hash);
            File.Move(tempPath, destination, overwrite: true);
            VerifyInstalled(destination, hash);
            return destination;
        }
        finally
        {
            if (File.Exists(tempPath)) File.Delete(tempPath);
        }
    }

    internal static void CleanupStagedPortableIfIdle()
    {
        try
        {
            string portableDir = Path.Combine(SecureLaunch.ProtectedDataDir, "portable");
            if (!Directory.Exists(portableDir)) return;
            string current = Environment.ProcessPath ?? "";
            if (!string.IsNullOrEmpty(current) &&
                Path.GetFullPath(current).StartsWith(Path.GetFullPath(portableDir).TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase))
                return;
            if (!SecureLaunch.IsAdminOnlyDirectory(portableDir)) return;
            SafeFile.DeleteTree(portableDir, directory: true);
        }
        catch { }
    }

    internal static string PrepareDestination()
    {
        string directory = SecureLaunch.CreateAdminOnlyDirectory(Root, usersMayRead: true);
        foreach (string entry in Directory.EnumerateFileSystemEntries(directory))
        {
            string name = Path.GetFileName(entry);
            if (name.Equals("data", StringComparison.OrdinalIgnoreCase) ||
                (ProductName == "PredatorControl" && Version.TryParse(name, out _) && Directory.Exists(entry)))
            {
                if (!SecureLaunch.IsAdminOnlyDirectory(entry))
                    throw new UnauthorizedAccessException("Unprotected installation directory: " + entry);
                continue;
            }
            if (!SecureLaunch.IsAdminOnly(entry) ||
                !(name.Equals(ProductName + ".exe", StringComparison.OrdinalIgnoreCase) ||
                  name.Equals("ThirdPartyNotices.txt", StringComparison.OrdinalIgnoreCase) ||
                  name.Equals("dotnet-LICENSE.txt", StringComparison.OrdinalIgnoreCase) ||
                  name.Equals("dotnet-THIRD-PARTY-NOTICES.txt", StringComparison.OrdinalIgnoreCase) ||
                  System.Text.RegularExpressions.Regex.IsMatch(name, @"\Aunins[0-9]{3}\.(exe|dat|msg)\z", System.Text.RegularExpressions.RegexOptions.IgnoreCase)))
                throw new UnauthorizedAccessException("The installation contains an unsafe existing entry.");
            using var file = SafeFile.OpenRead(entry);
        }
        return directory;
    }

    internal static void ValidateUninstaller(string path)
    {
        string fullPath = Path.GetFullPath(path);
        if (!path.Equals(fullPath, StringComparison.OrdinalIgnoreCase))
            throw new UnauthorizedAccessException("The registered uninstaller path is not canonical.");
        string programFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        string directory = Path.GetDirectoryName(fullPath)!;
        string root = Path.Combine(programFiles, "PredatorControl");
        string relative = Path.GetRelativePath(root, fullPath);
        if (!System.Text.RegularExpressions.Regex.IsMatch(Path.GetFileName(fullPath), @"\Aunins[0-9]{3}\.exe\z",
                System.Text.RegularExpressions.RegexOptions.IgnoreCase))
            throw new UnauthorizedAccessException("Unexpected uninstaller filename.");
        if (directory.Equals(root, StringComparison.OrdinalIgnoreCase) ||
            directory.Equals(Path.Combine(programFiles, "NitroControl"), StringComparison.OrdinalIgnoreCase))
        {
            string app = Path.Combine(directory, Path.GetFileName(directory) + ".exe");
            if (!SecureLaunch.IsAdminOnly(app)) throw new UnauthorizedAccessException("The installed application is not protected.");
            using var handle = SafeFile.OpenRead(app);
        }
        else if (System.Text.RegularExpressions.Regex.IsMatch(relative, @"\A[0-9]+\.[0-9]+\.[0-9]+\\[0-9a-f]{64}\\unins[0-9]{3}\.exe\z",
                System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.CultureInvariant))
            VerifyInstalled(Path.Combine(directory, "PredatorControl.exe"), Path.GetFileName(directory));
        else
            throw new UnauthorizedAccessException("The registered uninstaller is outside the protected install layout.");
        foreach (string file in new[] { fullPath, Path.ChangeExtension(fullPath, ".dat") })
        {
            if (!SecureLaunch.IsAdminOnly(file))
                throw new UnauthorizedAccessException("The uninstaller is not protected.");
            using var handle = SafeFile.OpenRead(file);
        }
    }

    internal static string InstallPinnedImage(FileStream source, string versionRoot)
    {
        if (!SecureLaunch.IsAdminOnlyDirectory(versionRoot)) throw new UnauthorizedAccessException("Installation folder is not protected.");
        source.Position = 0;
        string hash = Convert.ToHexString(SHA256.HashData(source)).ToLowerInvariant();
        string destinationDirectory = Path.Combine(versionRoot, hash);
        string destination = Path.Combine(destinationDirectory, "PredatorControl.exe");
        if (Directory.Exists(destinationDirectory))
        {
            VerifyInstalled(destination, hash);
            return destination;
        }
        string staging = SecureLaunch.CreateAdminOnlyDirectory(Path.Combine(versionRoot, ".staging-" + Guid.NewGuid().ToString("N")), usersMayRead: true);
        string staged = Path.Combine(staging, "PredatorControl.exe");
        try
        {
            source.Position = 0;
            using (var output = new FileStream(staged, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                source.CopyTo(output);
                output.Flush(flushToDisk: true);
            }
            VerifyInstalled(staged, hash);
            try { Directory.Move(staging, destinationDirectory); }
            catch (IOException) when (Directory.Exists(destinationDirectory)) { VerifyInstalled(destination, hash); }
            VerifyInstalled(destination, hash);
            return destination;
        }
        finally
        {
            // Only our unique staging file/directory is eligible for cleanup; never recurse.
            if (File.Exists(staged)) File.Delete(staged);
            if (Directory.Exists(staging)) Directory.Delete(staging);
        }
    }

    internal static void VerifyInstalled(string path, string hash)
    {
        if (!SecureLaunch.IsAdminOnly(path)) throw new UnauthorizedAccessException("Installed executable is not protected.");
        using var file = SafeFile.OpenRead(path);
        if (!Convert.ToHexString(SHA256.HashData(file)).Equals(hash, StringComparison.OrdinalIgnoreCase))
            throw new IOException("Installed executable hash does not match the source.");
    }

    internal static string ShortcutFailureReason { get; private set; } = "";

    internal static bool CreateShortcut(string executable)
    {
        ShortcutFailureReason = "";
        object? shell = null, shortcut = null;
        string? temporary = null;
        try
        {
            if (!SecureLaunch.IsAdminOnly(executable)) throw new UnauthorizedAccessException("Shortcut target is not protected.");
            string productTitle = ProductName == "NitroControl" ? "Nitro Control" : "Predator Control";
            string directory = SecureLaunch.CreateAdminOnlyDirectory(Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.CommonPrograms), productTitle), usersMayRead: true);
            string final = Path.Combine(directory, productTitle + ".lnk");
            if (File.Exists(final) && !SecureLaunch.IsAdminOnly(final)) throw new UnauthorizedAccessException("Existing shortcut is not protected.");
            temporary = Path.Combine(directory, Guid.NewGuid().ToString("N") + ".lnk");
            shell = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell")!);
            shortcut = ((dynamic)shell!).CreateShortcut(temporary);
            ((dynamic)shortcut).TargetPath = executable;
            ((dynamic)shortcut).WorkingDirectory = Path.GetDirectoryName(executable);
            ((dynamic)shortcut).IconLocation = executable + ",0";
            ((dynamic)shortcut).Save();
            if (!SecureLaunch.IsAdminOnly(temporary)) throw new UnauthorizedAccessException("New shortcut is not protected.");
            File.Move(temporary, final, overwrite: true);
            return SecureLaunch.IsAdminOnly(final);
        }
        catch (Exception ex) { ShortcutFailureReason = ex.Message; return false; }
        finally
        {
            if (shortcut != null) Marshal.FinalReleaseComObject(shortcut);
            if (shell != null) Marshal.FinalReleaseComObject(shell);
            if (temporary != null && File.Exists(temporary)) File.Delete(temporary);
        }
    }
}
