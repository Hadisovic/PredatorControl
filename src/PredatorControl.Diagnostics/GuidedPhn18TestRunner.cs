using System.Management;

namespace PredatorControl.Diagnostics;

internal static class GuidedPhn18TestRunner
{
    private sealed record StepResult(string Name, string Commands, string Outcome, string Notes);

    public static int Run(string outDir)
    {
        Console.WriteLine("============================================================");
        Console.WriteLine("GUIDED HARDWARE LIGHTING VERIFICATION (--guided-test)");
        Console.WriteLine("Supported targets: PHN18-71 (Keyboard + Rear Logo), PHN16-71, PHN16-72");
        Console.WriteLine("WARNING: This mode sends WMI lighting commands to root\\WMI.");
        Console.WriteLine("Type exact 'YES' to proceed, or anything else to abort:");
        Console.Write("> ");
        string? confirm = Console.ReadLine();
        if (!string.Equals(confirm?.Trim(), "YES", StringComparison.Ordinal))
        {
            Console.WriteLine("Aborted. Zero hardware writes performed.");
            return 1;
        }

        var log = new List<string>();
        var results = new List<StepResult>();
        byte[]? priorBacklight = ReadBacklight(log);

        try
        {
            RunStep(results, log, "1. Static Red (255,0,0)", () => ApplyStatic4Zone(255, 0, 0, 100, log));
            RunStep(results, log, "2. Static Green (0,255,0)", () => ApplyStatic4Zone(0, 255, 0, 100, log));
            RunStep(results, log, "3. Static Blue (0,0,255)", () => ApplyStatic4Zone(0, 0, 255, 100, log));
            RunStep(results, log, "4. Static White (255,255,255)", () => ApplyStatic4Zone(255, 255, 255, 100, log));
            RunStep(results, log, "5. Brightness 25%/50%/100%", () =>
            {
                ApplyStatic4Zone(255, 255, 255, 25, log);
                Thread.Sleep(500);
                ApplyStatic4Zone(255, 255, 255, 50, log);
                Thread.Sleep(500);
                ApplyStatic4Zone(255, 255, 255, 100, log);
            });
            RunStep(results, log, "6. Dynamic (Neon) -> Static Red", () =>
            {
                ApplyDynamic(mode: 2, brightness: 100, speed: 5, log);
                Thread.Sleep(1500);
                ApplyStatic4Zone(255, 0, 0, 100, log);
            });
            RunStep(results, log, "7. Static Blue -> Dynamic (Breathing)", () =>
            {
                ApplyStatic4Zone(0, 0, 255, 100, log);
                Thread.Sleep(1500);
                ApplyDynamic(mode: 1, brightness: 100, speed: 5, log);
            });
            RunStep(results, log, "8. Rear Logo On/Red/Green/Blue/50%/Off", () =>
            {
                ApplyEcLogo(255, 0, 0, 100, mode: 0, log);
                Thread.Sleep(600);
                ApplyEcLogo(0, 255, 0, 100, mode: 0, log);
                Thread.Sleep(600);
                ApplyEcLogo(0, 0, 255, 50, mode: 0, log);
                Thread.Sleep(600);
                ApplyEcLogo(0, 0, 0, 0, mode: 3, log);
            });
            RunStep(results, log, "9. Keyboard (Cyan) + Logo (Magenta) Non-Interference", () =>
            {
                ApplyStatic4Zone(0, 255, 255, 100, log);
                ApplyEcLogo(255, 0, 255, 100, mode: 0, log);
            });
            RunStep(results, log, "10. 5-Minute Static Stability Observation", () =>
            {
                ApplyStatic4Zone(255, 128, 0, 100, log);
                Console.WriteLine("Observing static stability for 5 minutes (300s)...");
                for (int i = 1; i <= 10; i++)
                {
                    Thread.Sleep(30_000);
                    byte[]? cur = ReadBacklight(log);
                    Console.WriteLine($"  [{i * 30}s/300s] Readback: {(cur != null ? Convert.ToHexString(cur) : "null")}");
                }
            });
        }
        finally
        {
            Console.WriteLine("Restoring prior lighting state...");
            RestoreBacklight(priorBacklight, log);
        }

        Directory.CreateDirectory(outDir);
        string stamp = DateTime.UtcNow.ToString("yyyyMMdd-HHmmss");
        string reportPath = Path.Combine(outDir, $"phn18-guided-test-{stamp}.md");
        var lines = new List<string>
        {
            "# PHN18-71 Guided Hardware Test Report",
            $"- Timestamp (UTC): {DateTime.UtcNow:O}",
            "",
            "## Step Results"
        };
        foreach (var r in results)
            lines.Add($"- **{r.Name}**: `{r.Outcome}` — {r.Notes}");
        lines.Add("");
        lines.Add("## Sanitized Command Log");
        lines.AddRange(log.Select(l => "- " + Redactor.Sanitize(l)));
        File.WriteAllLines(reportPath, lines);
        Console.WriteLine($"Saved guided test report: {Redactor.Sanitize(reportPath)}");
        return 0;
    }

    private static void RunStep(List<StepResult> results, List<string> log, string name, Action action)
    {
        Console.WriteLine($"\n--- {name} ---");
        try
        {
            action();
            Console.Write("Did it pass visually? [PASS/FAIL/SKIP]: ");
            string outcome = (Console.ReadLine() ?? "SKIP").Trim().ToUpperInvariant();
            results.Add(new StepResult(name, "WMI", outcome, "User verified"));
        }
        catch (Exception ex)
        {
            log.Add($"{name} exception: {ex.Message}");
            results.Add(new StepResult(name, "WMI", "ERROR", Redactor.Sanitize(ex.Message)));
        }
    }

    private static void ApplyStatic4Zone(byte r, byte g, byte b, byte brightness, List<string> log)
    {
        byte mask = (r != 0 || g != 0 || b != 0) ? (byte)0x0F : (byte)0x00;
        var led = new byte[16];
        led[0] = 0x08;
        led[5] = mask;
        InvokeWmi("SetGamingLED", led, log);

        var kb = new byte[16];
        kb[0] = 0x00; kb[1] = 0x00; kb[2] = brightness;
        kb[5] = r; kb[6] = g; kb[7] = b; kb[8] = 0x03; kb[9] = 0x01;
        InvokeWmi("SetGamingKBBacklight", kb, log);
        Thread.Sleep(30);

        for (int z = 0; z < 4; z++)
        {
            ulong payload = (1UL << z) | ((ulong)r << 8) | ((ulong)g << 16) | ((ulong)b << 24);
            InvokeWmi("SetGamingRgbKb", payload, log);
            Thread.Sleep(30);
        }
    }

    private static void ApplyDynamic(byte mode, byte brightness, byte speed, List<string> log)
    {
        var kb = new byte[16];
        kb[0] = mode; kb[1] = speed; kb[2] = brightness; kb[4] = 1;
        kb[8] = 0x03; kb[9] = 0x01;
        InvokeWmi("SetGamingKBBacklight", kb, log);
        Thread.Sleep(30);
    }

    private static void ApplyEcLogo(byte r, byte g, byte b, byte brightness, int mode, List<string> log)
    {
        byte speed = mode == 0 || mode == 3 ? (byte)0 : (byte)5;
        ulong colorInput = 1UL | ((ulong)r << 8) | ((ulong)g << 16) | ((ulong)b << 24) | ((ulong)brightness << 32) | ((ulong)speed << 40);
        InvokeWmi("SetGamingLEDColor", colorInput, log);
        ulong behaviorCode = mode switch { 0 => 1UL, 1 => 3UL, 2 => 4UL, _ => 0UL };
        InvokeWmi("SetGamingLEDBehavior", (behaviorCode << 16) | 1UL, log);
        Thread.Sleep(30);
    }

    private static byte[]? ReadBacklight(List<string> log)
    {
        try
        {
            using var searcher = new ManagementObjectSearcher(@"root\WMI", "SELECT * FROM AcerGamingFunction");
            foreach (ManagementObject obj in searcher.Get())
            {
                using var inP = obj.GetMethodParameters("GetGamingKBBacklight");
                inP["gmInput"] = 1u;
                using var outP = obj.InvokeMethod("GetGamingKBBacklight", inP, null);
                return outP?["gmOutput"] as byte[];
            }
        }
        catch (Exception ex) { log.Add($"ReadBacklight error: {ex.Message}"); }
        return null;
    }

    private static void RestoreBacklight(byte[]? prior, List<string> log)
    {
        if (prior == null || prior.Length < 8) return;
        try
        {
            ApplyStatic4Zone(prior[5], prior[6], prior[7], prior[2], log);
        }
        catch (Exception ex) { log.Add($"Restore error: {ex.Message}"); }
    }

    private static void InvokeWmi(string method, object input, List<string> log)
    {
        using var searcher = new ManagementObjectSearcher(@"root\WMI", "SELECT * FROM AcerGamingFunction");
        foreach (ManagementObject obj in searcher.Get())
        {
            using var inP = obj.GetMethodParameters(method);
            inP["gmInput"] = input;
            using var outP = obj.InvokeMethod(method, inP, null);
            log.Add($"{method} -> {outP?["gmOutput"]}");
            return;
        }
        throw new InvalidOperationException($"AcerGamingFunction instance not found for {method}");
    }
}
