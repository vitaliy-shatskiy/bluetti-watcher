using System.Buffers;
using System.IO.Compression;

namespace BluettiWatcher.Http;

/// <summary>Brotli or gzip by Accept-Encoding; anything else is sent as it is.</summary>
internal static class HttpEncoding
{
    /// <summary>Bodies under this size go as they are: they fit one packet either way.</summary>
    public const int MinSize = 1400;

    /// <summary>"br", "gzip" or null (identity). Brotli wins when both are acceptable; q=0 refuses a coding; "*" stands for any not named.</summary>
    public static string? Pick(string? acceptEncoding)
    {
        if (string.IsNullOrEmpty(acceptEncoding)) return null;
        bool? br = null, gzip = null, star = null;
        foreach (var item in acceptEncoding.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var parts = item.Split(';', StringSplitOptions.TrimEntries);
            bool ok = true;
            foreach (var p in parts.Skip(1))
                if (p.StartsWith("q=", StringComparison.OrdinalIgnoreCase)
                    && double.TryParse(p[2..], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double q))
                    ok = q > 0;
            if (parts[0].Equals("br", StringComparison.OrdinalIgnoreCase)) br = ok;
            else if (parts[0].Equals("gzip", StringComparison.OrdinalIgnoreCase)) gzip = ok;
            else if (string.Equals(parts[0], "*", StringComparison.Ordinal)) star = ok;
        }
        if (br ?? star ?? false) return "br";
        if (gzip ?? star ?? false) return "gzip";
        return null;
    }

    /// <summary>The body encoded; <paramref name="best"/> = the smallest output (once, for content that never changes), else a fast level.</summary>
    public static byte[] Encode(string encoding, ReadOnlySpan<byte> body, bool best)
    {
        if (string.Equals(encoding, "br", StringComparison.Ordinal))
        {
            byte[] buf = ArrayPool<byte>.Shared.Rent(BrotliEncoder.GetMaxCompressedLength(body.Length));
            try
            {
                // The window just covers the body (10..22 bits): a smaller window is a smaller encoder state to set up per call.
                int window = Math.Clamp(32 - System.Numerics.BitOperations.LeadingZeroCount((uint)body.Length), 10, 22);
                if (!BrotliEncoder.TryCompress(body, buf, out int written, best ? 11 : 4, window)) throw new InvalidOperationException("brotli failed");
                return buf.AsSpan(0, written).ToArray();
            }
            finally { ArrayPool<byte>.Shared.Return(buf); }
        }
        using var ms = new MemoryStream(body.Length / 4 + 64);
        using (var z = new GZipStream(ms, best ? CompressionLevel.SmallestSize : CompressionLevel.Fastest, leaveOpen: true)) z.Write(body);
        return ms.ToArray();
    }

    /// <summary>A compressible type: the page and JSON (plain-text answers are short errors).</summary>
    public static bool Compressible(string contentType) =>
        contentType.StartsWith("application/json", StringComparison.Ordinal) || contentType.StartsWith("text/html", StringComparison.Ordinal);
}
