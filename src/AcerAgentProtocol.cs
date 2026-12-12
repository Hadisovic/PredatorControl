using System.Text;
using System.Text.Json;

namespace PredatorControlApp;

internal static class AcerAgentProtocol
{
    private const int MaxFrameBytes = 32768;

    // Byte-stream reads may split the ACER header, UTF-8 codepoints or JSON at any position,
    // and AcerAgentService may coalesce frames or emit unsolicited broadcasts lacking "request".
    internal static Task<string?> ReadReply(Stream stream, uint command, CancellationToken token) =>
        ReadFramedReply(stream, command, new List<byte>(), discardBroadcasts: false, token);

    internal static async Task<string?> ReadFramedReply(Stream stream, uint command, List<byte> buffer, bool discardBroadcasts, CancellationToken token)
    {
        byte[] chunk = new byte[4096];
        while (true)
        {
            if (TryExtractFrame(buffer, command, discardBroadcasts, out bool fatalError, out string? json))
            {
                if (json != null) return json;
                if (fatalError) return null;
                continue;
            }
            if (buffer.Count >= MaxFrameBytes) return null;
            int toRead = Math.Min(chunk.Length, MaxFrameBytes - buffer.Count);
            int read = await stream.ReadAsync(chunk.AsMemory(0, toRead), token).ConfigureAwait(false);
            if (read == 0) return null;
            buffer.AddRange(chunk.AsSpan(0, read));
        }
    }

    private static bool TryExtractFrame(List<byte> buffer, uint command, bool discardBroadcasts, out bool fatalError, out string? json)
    {
        fatalError = false;
        json = null;
        if (buffer.Count == 0) return false;

        bool framed = buffer[0] == (byte)'A';
        int offset = 0;
        uint frameCmd = command;
        if (framed)
        {
            if (buffer.Count < 8) return false;
            if (buffer[0] != (byte)'A' || buffer[1] != (byte)'C' || buffer[2] != (byte)'E' || buffer[3] != (byte)'R')
            {
                fatalError = true;
                return true;
            }
            frameCmd = BitConverter.ToUInt32(new ReadOnlySpan<byte>(buffer.ToArray(), 4, 4));
            offset = 8;
        }

        while (offset < buffer.Count && buffer[offset] is (byte)' ' or (byte)'\t' or (byte)'\r' or (byte)'\n')
            offset++;
        if (offset >= buffer.Count) return false;
        if (buffer[offset] != (byte)'{')
        {
            fatalError = true;
            return true;
        }

        int depth = 0;
        bool inString = false;
        bool escaped = false;
        int jsonEnd = -1;
        for (int i = offset; i < buffer.Count; i++)
        {
            byte b = buffer[i];
            if (inString)
            {
                if (escaped) escaped = false;
                else if (b == (byte)'\\') escaped = true;
                else if (b == (byte)'"') inString = false;
                continue;
            }
            if (b == (byte)'"') inString = true;
            else if (b == (byte)'{') depth++;
            else if (b == (byte)'}')
            {
                depth--;
                if (depth == 0) { jsonEnd = i; break; }
            }
        }
        if (jsonEnd < 0) return false;

        int consumed = jsonEnd + 1;
        byte[] slice = new byte[consumed - offset];
        buffer.CopyTo(offset, slice, 0, slice.Length);
        buffer.RemoveRange(0, consumed);

        string text;
        try { text = new UTF8Encoding(false, true).GetString(slice); }
        catch (DecoderFallbackException) { fatalError = true; return true; }

        try
        {
            using var doc = JsonDocument.Parse(text, new JsonDocumentOptions { MaxDepth = 16 });
            if (doc.RootElement.ValueKind != JsonValueKind.Object) { fatalError = true; return true; }
            bool hasRequest = doc.RootElement.TryGetProperty("request", out _);
            if (discardBroadcasts && !hasRequest)
            {
                // Unsolicited broadcast: discard and continue reading the next frame.
                return true;
            }
            if (framed && frameCmd != command)
            {
                fatalError = true;
                return true;
            }
            json = text;
            return true;
        }
        catch (JsonException)
        {
            fatalError = true;
            return true;
        }
    }

    internal static int GpuMask(string? reply)
    {
        try
        {
            using var json = JsonDocument.Parse(reply ?? "");
            if (json.RootElement.ValueKind != JsonValueKind.Object) return 0;
            if (json.RootElement.TryGetProperty("result", out var result) &&
                !(result.ValueKind == JsonValueKind.String && result.GetString() == "0") &&
                !(result.ValueKind == JsonValueKind.Number && result.TryGetInt32(out int code) && code == 0)) return 0;
            if (json.RootElement.TryGetProperty("SUPPORT_GPU_MODE_CAPABILITY", out var mask) &&
                mask.ValueKind == JsonValueKind.Array && mask.GetArrayLength() == 1 && mask[0].ValueKind == JsonValueKind.Number && mask[0].TryGetInt32(out int value) && value is > 0 and <= 7) return value;
        }
        catch (JsonException) { }
        return 0;
    }
}
