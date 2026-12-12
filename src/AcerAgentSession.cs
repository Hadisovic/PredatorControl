using System.Net.Sockets;
using System.Text;
using Microsoft.Win32;

namespace PredatorControlApp;

public static partial class AcerAgentClient
{
    // Accessed only while _sendLock is held. Authentication belongs to the
    // connection, so capability queries and readbacks reuse that same connection.
    private static TcpClient? _reviewedConnection;
    private static readonly List<byte> _reviewedReadBuffer = new();
    private static readonly Dictionary<(uint ProcessId, string ProtocolSha256), DateTimeOffset> _handshakeBackoffUntil = new();
    private static readonly TimeSpan HandshakeBackoffDuration = TimeSpan.FromSeconds(30);
    private static uint _reviewedServerPid, _reviewedServicePid;
    private static DateTimeOffset _reviewedExpires;
    internal static string? LastReadFailure { get; private set; }

    internal static void ResetSessionForTests()
    {
        ResetReviewedSession();
        _handshakeBackoffUntil.Clear();
    }

    private static void ResetReviewedSession()
    {
        _reviewedConnection?.Dispose();
        _reviewedConnection = null;
        _reviewedReadBuffer.Clear();
        _reviewedServerPid = _reviewedServicePid = 0;
        _reviewedExpires = default;
    }

    private static bool IsSocketConnected(Socket socket)
    {
        try { return socket.Connected && !(socket.Poll(0, SelectMode.SelectRead) && socket.Available == 0); }
        catch { return false; }
    }

    private static (uint, string) HandshakeKey(ServiceEvidence service) =>
        (service.ProcessId, service.ProtocolBinarySha256 ?? string.Empty);

    private static void RecordHandshakeFailure(ServiceEvidence service) =>
        _handshakeBackoffUntil[HandshakeKey(service)] = DateTimeOffset.UtcNow + HandshakeBackoffDuration;

    private static byte[] Frame(uint packetId, string json)
    {
        byte[] payload = Encoding.UTF8.GetBytes(json);
        if (payload.Length > 16384) throw new ArgumentException("OEM request exceeds the supported size.");
        byte[] frame = new byte[8 + payload.Length];
        MagicBytes.CopyTo(frame, 0);
        BitConverter.GetBytes(packetId).CopyTo(frame, 4);
        payload.CopyTo(frame, 8);
        return frame;
    }

    private static async Task<string?> SessionExchangeAsync(uint packetId, string json, CancellationToken token)
    {
        if (_reviewedConnection == null || !AcerAgentEndpoint.TcpConnectedToTrustedServer(_reviewedConnection.Client, TcpPort, _reviewedServerPid)) return null;
        if (packetId == CMD_SET_DEVICE_DATA && !IsAuthorizedWrite()) return null;
        var stream = _reviewedConnection.GetStream();
        await stream.WriteAsync(Frame(packetId, json), token).ConfigureAwait(false);
        return await AcerAgentProtocol.ReadFramedReply(stream, packetId, _reviewedReadBuffer, discardBroadcasts: true, token).ConfigureAwait(false);
    }

    private static async Task<string?> SendReviewedSessionAsync(uint packetId, string json, ServiceEvidence service, int timeoutMs)
    {
        using var deadline = new CancellationTokenSource(timeoutMs);
        bool inHandshake = false;
        try
        {
            if (_reviewedConnection != null && (_reviewedServicePid != service.ProcessId || DateTimeOffset.UtcNow >= _reviewedExpires ||
                !IsSocketConnected(_reviewedConnection.Client))) ResetReviewedSession();
            if (_reviewedConnection == null)
            {
                if (_handshakeBackoffUntil.TryGetValue(HandshakeKey(service), out var backoffUntil))
                {
                    if (DateTimeOffset.UtcNow < backoffUntil)
                    { LastReadFailure = "The reviewed OEM session is in handshake backoff after a recent failure."; return null; }
                    _handshakeBackoffUntil.Remove(HandshakeKey(service));
                }
                if (!AcerAgentEndpoint.TcpTrusted(TcpPort, out uint listenerPid))
                { LastReadFailure = "The trusted OEM TCP endpoint is unavailable."; return null; }
                using var bios = Registry.LocalMachine.OpenSubKey(@"HARDWARE\DESCRIPTION\System\BIOS");
                if (bios?.GetValue("SystemProductName") is not string { Length: > 0 and <= 256 } model)
                { LastReadFailure = "The OEM authentication model value is unavailable."; return null; }
                inHandshake = true;
                _reviewedConnection = new TcpClient();
                _reviewedServerPid = listenerPid;
                _reviewedServicePid = service.ProcessId;
                await _reviewedConnection.ConnectAsync(Host, TcpPort, deadline.Token).ConfigureAwait(false);
                var started = DateTimeOffset.Now; // OEM client uses local hour/day and Unix time from the same Date.
                string? challengeReply = await SessionExchangeAsync(CMD_INITIALIZATION, AcerAgentAuthentication.RequestChallengeJson, deadline.Token).ConfigureAwait(false);
                if (AcerAgentAuthentication.TryParseChallenge(challengeReply, out var challenge))
                {
                    string request = AcerAgentAuthentication.CreateChallengeRequest(model, started, challenge!);
                    string? authenticated = await SessionExchangeAsync(CMD_INITIALIZATION, request, deadline.Token).ConfigureAwait(false);
                    if (!AcerAgentAuthentication.IsAuthenticated(authenticated))
                    { LastReadFailure = "The OEM service did not accept client authentication."; RecordHandshakeFailure(service); ResetReviewedSession(); return null; }
                    _reviewedExpires = started.AddSeconds(challenge!.ExpireSeconds);
                    if (DateTimeOffset.UtcNow >= _reviewedExpires)
                    { LastReadFailure = "The OEM authentication challenge expired."; RecordHandshakeFailure(service); ResetReviewedSession(); return null; }
                }
                else if (VerifiedAcerProtocol.Is2108Service(service) && AcerAgentAuthentication.IsChallengeNotRequiredReply(challengeReply))
                {
                    // Legacy 1.2.2108.0 AASSvc returns non-"0" result for Request_Challenge when challenge auth is not required.
                    // Proceed only on this exact allowlisted hash pair and already-verified PID-bound TCP endpoint.
                    _reviewedExpires = DateTimeOffset.UtcNow.AddMinutes(5);
                }
                else
                {
                    LastReadFailure = "The reviewed OEM authentication challenge is unavailable or malformed.";
                    RecordHandshakeFailure(service);
                    ResetReviewedSession();
                    return null;
                }
                inHandshake = false;
            }
            string? reply = await SessionExchangeAsync(packetId, json, deadline.Token).ConfigureAwait(false);
            LastReadFailure = reply == null ? "OEM reply was unavailable, truncated or incompatible; no command was retried." : null;
            if (reply == null) ResetReviewedSession();
            return reply;
        }
        catch
        {
            if (inHandshake) RecordHandshakeFailure(service);
            LastReadFailure = "The reviewed OEM session failed or timed out; no command was retried.";
            ResetReviewedSession();
            return null;
        }
    }
}
