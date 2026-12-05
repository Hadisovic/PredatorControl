using System.Text.RegularExpressions;

namespace PredatorControl.Diagnostics;

internal static partial class Redactor
{
    private static readonly string CurrentUser = Environment.UserName;
    private static readonly string UserProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

    [GeneratedRegex(@"\b([0-9A-Fa-f]{2}[:-]){5}[0-9A-Fa-f]{2}\b", RegexOptions.Compiled)]
    private static partial Regex MacRegex();

    [GeneratedRegex(@"eyJ[A-Za-z0-9_-]{10,}\.[A-Za-z0-9_-]{10,}\.[A-Za-z0-9_-]{10,}", RegexOptions.Compiled)]
    private static partial Regex JwtRegex();

    [GeneratedRegex(@"(?i)\b(password|secret|token|apikey|api_key|bearer)\s*[:=]\s*[^\s,;""']+", RegexOptions.Compiled)]
    private static partial Regex SecretAssignRegex();

    [GeneratedRegex(@"(?i)[A-Z]:\\Users\\[^\\/:*?""<>|\r\n]+", RegexOptions.Compiled)]
    private static partial Regex UserPathRegex();

    public static string Sanitize(string? input)
    {
        if (string.IsNullOrEmpty(input)) return string.Empty;
        string s = input;
        if (!string.IsNullOrEmpty(UserProfile))
            s = s.Replace(UserProfile, @"C:\Users\[REDACTED-USER]", StringComparison.OrdinalIgnoreCase);
        s = UserPathRegex().Replace(s, @"C:\Users\[REDACTED-USER]");
        if (!string.IsNullOrEmpty(CurrentUser) && CurrentUser.Length >= 3)
            s = Regex.Replace(s, @"\b" + Regex.Escape(CurrentUser) + @"\b", "[REDACTED-USER]", RegexOptions.IgnoreCase);
        s = MacRegex().Replace(s, "[REDACTED-MAC]");
        s = JwtRegex().Replace(s, "[REDACTED-JWT]");
        s = SecretAssignRegex().Replace(s, "$1=[REDACTED-SECRET]");
        return s;
    }

    public static string RedactSerial(string? serial)
    {
        if (string.IsNullOrWhiteSpace(serial)) return "[NONE]";
        string trimmed = serial.Trim();
        if (trimmed.Equals("To be filled by O.E.M.", StringComparison.OrdinalIgnoreCase) ||
            trimmed.Equals("Default string", StringComparison.OrdinalIgnoreCase) ||
            trimmed.Equals("None", StringComparison.OrdinalIgnoreCase))
            return "[PLACEHOLDER]";
        return "[REDACTED-SERIAL]";
    }
}
