using System.Text.Json;

namespace PredatorControl.Diagnostics;

internal static class Program
{
    private static readonly JsonSerializerOptions JsonOpts = new() { WriteIndented = true };

    private static int Main(string[] args)
    {
        bool guided = false;
        string outDir = Path.Combine(AppContext.BaseDirectory, "diag-output");

        for (int i = 0; i < args.Length; i++)
        {
            switch (args[i])
            {
                case "--help":
                case "-h":
                    PrintHelp();
                    return 0;
                case "--read-only":
                    guided = false;
                    break;
                case "--guided-test":
                    guided = true;
                    break;
                case "--out-dir" when i + 1 < args.Length:
                    outDir = args[++i];
                    break;
            }
        }

        if (guided)
            return GuidedPhn18TestRunner.Run(outDir);

        var report = ReadOnlyCollector.Collect();
        Directory.CreateDirectory(outDir);
        string stamp = DateTime.UtcNow.ToString("yyyyMMdd-HHmmss");

        string jsonPath = Path.Combine(outDir, $"diag-report-{stamp}.json");
        string mdPath = Path.Combine(outDir, $"diag-summary-{stamp}.md");
        string logPath = Path.Combine(outDir, $"diag-log-{stamp}.txt");

        string json = Redactor.Sanitize(JsonSerializer.Serialize(report, JsonOpts));
        string md = ReadOnlyCollector.RenderMarkdown(report);
        string logs = Redactor.Sanitize(string.Join(Environment.NewLine, report.Logs));

        File.WriteAllText(jsonPath, json);
        File.WriteAllText(mdPath, md);
        File.WriteAllText(logPath, logs);

        Console.WriteLine($"Read-only diagnostics complete (v{report.BackendVersion}).");
        Console.WriteLine($"  JSON: {Redactor.Sanitize(jsonPath)}");
        Console.WriteLine($"  MD  : {Redactor.Sanitize(mdPath)}");
        Console.WriteLine($"  Log : {Redactor.Sanitize(logPath)}");
        return 0;
    }

    private static void PrintHelp()
    {
        Console.WriteLine("PredatorControl-Diag-1.4.5-dev");
        Console.WriteLine("  --read-only        Collect sanitized system, service, WMI, HID, and capability diagnostics (default)");
        Console.WriteLine("  --guided-test      Interactive PHN18-71 lighting verification (requires typing YES)");
        Console.WriteLine("  --out-dir <path>   Output directory for JSON/MD/log reports");
    }
}
