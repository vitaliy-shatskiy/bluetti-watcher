using System.Text;

namespace BluettiWatcher.Http;

/// <summary>An answer. <see cref="ContentEncoding"/> set = the body is already encoded; <see cref="VaryEncoding"/> = it depends on Accept-Encoding.</summary>
internal sealed record HttpResponse(int Status, string ContentType, byte[] Body)
{
    public string CacheControl { get; init; } = "no-store";
    public string? ETag { get; init; }
    public string? ContentEncoding { get; init; }
    public bool VaryEncoding { get; init; }

    public static HttpResponse Text(int status, string text) => new(status, "text/plain; charset=utf-8", Encoding.UTF8.GetBytes(text + "\n"));
    /// <summary>403: the write guard or the Host check refused the request; <paramref name="why"/> says which.</summary>
    public static HttpResponse Forbidden(string why) => Text(403, "forbidden: " + why);

    /// <summary>405: the route takes only <paramref name="methods"/> ("POST", "GET or PUT").</summary>
    public static HttpResponse MethodNotAllowed(string methods) => Text(405, methods + " only");

    public static HttpResponse Json(int status, byte[] body) => new(status, "application/json; charset=utf-8", body);
}
