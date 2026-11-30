using System.Security.Cryptography;

namespace BluettiWatcher.Http;

/// <summary>
/// Content fixed for the life of the process (the page): encoded once per coding on first use, a weak ETag of its bytes,
/// "no-cache" so every load revalidates and an unchanged page is a 304 with no body.
/// </summary>
internal sealed class StaticAsset(byte[] body, string contentType)
{
    private byte[]? _br, _gzip;
    public string ETag { get; } = "W/\"" + Convert.ToHexStringLower(SHA256.HashData(body).AsSpan(0, 12)) + "\"";

    public HttpResponse Respond(HttpRequest r)
    {
        if (r.Headers.TryGetValue("if-none-match", out var inm) && Matches(inm, ETag))
            return new HttpResponse(304, contentType, []) { CacheControl = "no-cache", ETag = ETag, VaryEncoding = true };
        string? enc = HttpEncoding.Pick(r.Headers.GetValueOrDefault("accept-encoding"));
        byte[] bytes = enc switch
        {
            "br" => _br ??= HttpEncoding.Encode("br", body, best: true),
            "gzip" => _gzip ??= HttpEncoding.Encode("gzip", body, best: true),
            _ => body,
        };
        return new HttpResponse(200, contentType, bytes) { CacheControl = "no-cache", ETag = ETag, ContentEncoding = enc, VaryEncoding = true };
    }

    /// <summary>If-None-Match: "*" or a list of tags, compared weakly (the W/ prefix ignored on both sides).</summary>
    internal static bool Matches(string header, string etag)
    {
        string bare = etag.StartsWith("W/", StringComparison.Ordinal) ? etag[2..] : etag;
        return header.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Any(t => string.Equals(t, "*", StringComparison.Ordinal) || string.Equals(t.StartsWith("W/", StringComparison.Ordinal) ? t[2..] : t, bare, StringComparison.Ordinal));
    }
}
