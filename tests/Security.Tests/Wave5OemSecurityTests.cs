using System.Reflection;

static class Wave5OemSecurityTests
{
    private const BindingFlags NonPublicStatic = BindingFlags.NonPublic | BindingFlags.Static;

    public static async Task Run(Assembly assembly, Func<string, Func<Task<bool>>, Task> check)
    {
        await check("Wave5: 1.2.2108.0 no-challenge fallback is restricted to exact 2108 hash pair and trusted PID", () =>
        {
            var proto = assembly.GetType("PredatorControlApp.VerifiedAcerProtocol")!;
            var svcType = assembly.GetType("PredatorControlApp.ServiceEvidence")!;
            var is2108 = proto.GetMethod("Is2108Service", NonPublicStatic)!;

            string c2108 = (string)proto.GetField("CentralSha256_2108", NonPublicStatic)!.GetValue(null)!;
            string a2108 = (string)proto.GetField("AgentSha256_2108", NonPublicStatic)!.GetValue(null)!;
            string c2111 = (string)proto.GetField("CentralSha256", NonPublicStatic)!.GetValue(null)!;
            string a2111 = (string)proto.GetField("AgentSha256", NonPublicStatic)!.GetValue(null)!;

            object MakeEvidence(bool trusted, uint pid, string central, string agent) =>
                Activator.CreateInstance(svcType, "AASSvc", true, true, trusted, true, "1.2.2108.0", central, pid, agent)!;

            bool exact2108 = (bool)is2108.Invoke(null, [MakeEvidence(true, 100, c2108, a2108)])!;
            bool untrusted2108 = (bool)is2108.Invoke(null, [MakeEvidence(false, 100, c2108, a2108)])!;
            bool zeroPid2108 = (bool)is2108.Invoke(null, [MakeEvidence(true, 0, c2108, a2108)])!;
            bool is2111 = (bool)is2108.Invoke(null, [MakeEvidence(true, 100, c2111, a2111)])!;

            return Task.FromResult(exact2108 && !untrusted2108 && !zeroPid2108 && !is2111);
        });

        await check("Wave5: OemServiceManager rejects non-allowlisted or quote-injected service names", () =>
        {
            var mgr = assembly.GetType("PredatorControlApp.OemServiceManager")!;
            var setStartup = mgr.GetMethod("SetServiceStartup", BindingFlags.Public | BindingFlags.Static)!;
            var stopSafe = mgr.GetMethod("StopServiceSafe", BindingFlags.Public | BindingFlags.Static)!;
            var startSafe = mgr.GetMethod("StartServiceSafe", BindingFlags.Public | BindingFlags.Static)!;

            bool r1 = !(bool)setStartup.Invoke(null, ["AASSvc\" && calc.exe", "auto"])!;
            bool r2 = !(bool)setStartup.Invoke(null, ["Spooler", "disabled"])!;
            bool r3 = !(bool)stopSafe.Invoke(null, ["Spooler", 100])!;
            bool r4 = !(bool)startSafe.Invoke(null, ["Spooler", 100])!;
            return Task.FromResult(r1 && r2 && r3 && r4);
        });

        await check("Wave5: DisplayCcdController rejects explicit disconnected GDI target without mutating primary", () =>
        {
            var ccd = assembly.GetType("PredatorControlApp.DisplayCcdController")!;
            var setRate = ccd.GetMethod("SetRefreshRate", BindingFlags.Public | BindingFlags.Static)!;
            bool ok = (bool)setRate.Invoke(null, [60, @"\\.\DISPLAY_NONEXISTENT_999"])!;
            return Task.FromResult(!ok);
        });
    }
}
