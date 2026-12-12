using System.Text;
using System.Text.Json;
using PredatorControlApp;

static class Wave5OemServicesTests
{
    public static void Run(Action<bool, string> check)
    {
        // 1. 1.2.2111.0 Request_Challenge parsing (strict string "0" + int Expire)
        string reply2111String = "{\"request\":\"Request_Challenge\",\"result\":\"0\",\"Nonce\":\"abc-2111\",\"Expire\":120}";
        check(AcerAgentAuthentication.TryParseChallenge(reply2111String, out var ch1) &&
            ch1 is { Nonce: "abc-2111", ExpireSeconds: 120 },
            "Wave5: 1.2.2111.0 Request_Challenge with string result and int Expire parses");

        check(AcerAgentAuthentication.IsAuthenticated("{\"request\":\"Challenge\",\"result\":\"0\"}") &&
            !AcerAgentAuthentication.IsAuthenticated("{\"request\":\"Challenge\",\"result\":0}"),
            "Wave5: Challenge reply accepts string \"0\" and rejects numeric 0");

        // 2. 1.2.2108.0 no-challenge fallback identification & recorded reply validation
        var svc2108 = new ServiceEvidence("AASSvc", true, true, true, true, "1.2.2108.0",
            VerifiedAcerProtocol.CentralSha256_2108, 4321, VerifiedAcerProtocol.AgentSha256_2108);
        var svc2111 = new ServiceEvidence("AASSvc", true, true, true, true, "1.2.2111.0",
            VerifiedAcerProtocol.CentralSha256, 4321, VerifiedAcerProtocol.AgentSha256);
        var svcMixed = new ServiceEvidence("AASSvc", true, true, true, true, "1.2.2108.0",
            VerifiedAcerProtocol.CentralSha256, 4321, VerifiedAcerProtocol.AgentSha256_2108);

        check(VerifiedAcerProtocol.Is2108Service(svc2108) &&
            !VerifiedAcerProtocol.Is2108Service(svc2111) &&
            !VerifiedAcerProtocol.Is2108Service(svcMixed),
            "Wave5: Is2108Service matches ONLY the exact allowlisted 1.2.2108.0 hash pair");

        check(AcerAgentAuthentication.IsChallengeNotRequiredReply("{\"request\":\"Request_Challenge\",\"result\":\"1\"}") &&
            AcerAgentAuthentication.IsChallengeNotRequiredReply("{\"request\":\"Request_Challenge\",\"result\":2}"),
            "Wave5: IsChallengeNotRequiredReply accepts valid Request_Challenge echo with non-0 result");

        check(!AcerAgentAuthentication.IsChallengeNotRequiredReply("{\"request\":\"Request_Challenge\",\"result\":\"0\"}") &&
            !AcerAgentAuthentication.IsChallengeNotRequiredReply("{\"request\":\"Request_Challenge\",\"result\":0}") &&
            !AcerAgentAuthentication.IsChallengeNotRequiredReply("{\"request\":\"OTHER\",\"result\":\"1\"}") &&
            !AcerAgentAuthentication.IsChallengeNotRequiredReply("{\"result\":\"1\"}"),
            "Wave5: IsChallengeNotRequiredReply rejects zero result or non-Request_Challenge replies");

        // 3. AcerAgentProtocol balanced-brace framing + unsolicited broadcast discard
        byte[] MakeFrame(uint cmd, string json)
        {
            byte[] payload = Encoding.UTF8.GetBytes(json);
            byte[] frame = new byte[8 + payload.Length];
            Encoding.ASCII.GetBytes("ACER").CopyTo(frame, 0);
            BitConverter.GetBytes(cmd).CopyTo(frame, 4);
            payload.CopyTo(frame, 8);
            return frame;
        }

        byte[] broadcast = MakeFrame(20, "{\"event\":\"fan_tick\",\"data\":{\"rpm\":2100}}");
        byte[] realReply = MakeFrame(20, "{\"request\":\"OPERATING_MODE\",\"result\":\"0\",\"data\":{\"mode\":4}}");
        byte[] coalesced = broadcast.Concat(realReply).ToArray();
        using (var ms = new MemoryStream(coalesced))
        {
            var buf = new List<byte>();
            string? extracted = AcerAgentProtocol.ReadFramedReply(ms, 20, buf, discardBroadcasts: true, CancellationToken.None).GetAwaiter().GetResult();
            check(extracted == "{\"request\":\"OPERATING_MODE\",\"result\":\"0\",\"data\":{\"mode\":4}}",
                "Wave5: AcerAgentProtocol.ReadReply discards coalesced broadcast and returns matching reply");
        }

        // 4. 3-fan FanSpeedMatches and AllFansManual
        var threeFans = new OemFanChannel[]
        {
            new(0, "CPU", 10, 100),
            new(1, "GPU", 10, 100),
            new(2, "SYS", 10, 100)
        };
        using var fanDoc = JsonDocument.Parse(
            "[{\"fan_index\":0,\"fan_name\":\"CPU\",\"fan_custom_speed\":65,\"fan_custom_auto\":0}," +
            "{\"fan_index\":1,\"fan_name\":\"GPU\",\"fan_custom_speed\":75,\"fan_custom_auto\":0}," +
            "{\"fan_index\":2,\"fan_name\":\"SYS\",\"fan_custom_speed\":40,\"fan_custom_auto\":1}]");
        check(VerifiedAcerProtocol.FanSpeedMatches(fanDoc.RootElement, threeFans, 65, 75) &&
            VerifiedAcerProtocol.AllFansManual(fanDoc.RootElement, threeFans),
            "Wave5: 3-fan FanSpeedMatches and AllFansManual validate CPU+GPU while preserving SYS channel");

        // 5. NVML NeedsReconnect only on fatal session errors (1, 15, 16)
        check(NvmlGpuMonitor.NeedsReconnect(1) && NvmlGpuMonitor.NeedsReconnect(15) && NvmlGpuMonitor.NeedsReconnect(16) &&
            !NvmlGpuMonitor.NeedsReconnect(999) && !NvmlGpuMonitor.NeedsReconnect(2) && !NvmlGpuMonitor.NeedsReconnect(3),
            "Wave5: NVML NeedsReconnect triggers only on fatal session errors, not single-channel 999/2/3");
    }
}
