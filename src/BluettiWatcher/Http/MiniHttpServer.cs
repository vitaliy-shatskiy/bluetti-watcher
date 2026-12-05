using System.Buffers;
using System.Collections.Concurrent;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text;
using BluettiWatcher.Io.Ble;

namespace BluettiWatcher.Http;

/// <summary>
/// A minimal HTTP/1.1 server on a TcpListener: one request per connection (Connection: close), headers up to 16 KB, a body
/// up to 4 KB (64 KB on the power-modes routes), the request head within 5 s (an idle connection is closed), 10 s per
/// connection (14 s for the first-run scan), at most 32 at a time; a handler exception is answered 400 (bad input) or 500 and logged. No URL ACL and no admin rights: it binds 127.0.0.1 only.
/// </summary>
internal sealed class MiniHttpServer(IPAddress address, int port, Func<HttpRequest, CancellationToken, Task<HttpResponse>> handler, Action<string> log,
    TimeSpan? headTimeout = null, Func<string, TimeSpan>? requestLimit = null) : IDisposable
{
    public void Dispose()
    {
        _listener?.Dispose();
        _slots.Dispose();
    }

    private const int MaxHead = 16 * 1024;
    private const int MaxBody = 4 * 1024;
    private const int MaxModesBody = 64 * 1024;

    /// <summary>A body's limit: 64 KB for the power-modes routes (a whole mode or rule list), 4 KB elsewhere.</summary>
    internal static int MaxBodyFor(string path) => ModesApi.Owns(path) ? MaxModesBody : MaxBody;
    private const int Slots = 32;
    private readonly SemaphoreSlim _slots = new(Slots, Slots);
    private readonly TimeSpan _headTimeout = headTimeout ?? TimeSpan.FromSeconds(5);
    private TcpListener? _listener;

    /// <summary>Binds; throws SocketException when the port is taken.</summary>
    public void Start()
    {
        _listener = new TcpListener(address, port);
        _listener.Server.ExclusiveAddressUse = true;
        _listener.Start(16);
    }

    public int BoundPort => ((IPEndPoint)_listener!.LocalEndpoint).Port;

    public async Task RunAsync(CancellationToken ct)
    {
        // The stop is the one way out of a pending accept: an accept given the token as well raced the stop and could end in
        // a SocketException (operation aborted) that escaped the loop as a fault.
        using var reg = ct.Register(() => _listener?.Stop());
        while (!ct.IsCancellationRequested)
        {
            TcpClient client;
            try { client = await _listener!.AcceptTcpClientAsync(CancellationToken.None); }
            catch (SocketException) when (ct.IsCancellationRequested) { break; }
            catch (ObjectDisposedException) { break; }
            await _slots.WaitAsync(ct);
            _ = Task.Run(async () =>
            {
                try { await ServeAsync(client, ct); }
                finally { _slots.Release(); client.Dispose(); }
            }, CancellationToken.None);
        }
    }

    /// <summary>
    /// Waits until every request read so far is answered, at most <paramref name="limit"/>: a stop right after it cuts no answer
    /// short. False when one is still not sent. A connection that has sent no whole request is not waited for.
    /// </summary>
    internal async Task<bool> DrainAsync(TimeSpan limit)
    {
        try
        {
            await Task.WhenAll(_answering.Keys.Select(a => a.Task)).WaitAsync(limit);
            return true;
        }
        catch (TimeoutException) { return false; }
    }

    private readonly ConcurrentDictionary<TaskCompletionSource, byte> _answering = new();

    /// <summary>The most one connection lives, from its accept to its last byte written (<see cref="RequestLimitFor"/>).</summary>
    internal static readonly TimeSpan RequestLimit = TimeSpan.FromSeconds(10);

    /// <summary>
    /// A route's limit, from the accept: <see cref="RequestLimit"/>, except the first-run scan, which listens
    /// <see cref="StationScan.Duration"/> and answers within <see cref="StationScan.AnswerWithin"/>, plus time to write it.
    /// </summary>
    internal static TimeSpan RequestLimitFor(string path) =>
        string.Equals(path, "/api/setup/scan", StringComparison.Ordinal) ? StationScan.AnswerWithin + TimeSpan.FromSeconds(2) : RequestLimit;
    private readonly Func<string, TimeSpan> _requestLimit = requestLimit ?? RequestLimitFor;

    private async Task ServeAsync(TcpClient client, CancellationToken ct)
    {
        long started = System.Diagnostics.Stopwatch.GetTimestamp();
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(RequestLimit);
        try
        {
            var stream = client.GetStream();
            HttpRequest? req;
            HttpResponse? bad;
            // An idle connection holds a slot only until the header timeout, then it is closed.
            using (var head = CancellationTokenSource.CreateLinkedTokenSource(cts.Token))
            {
                head.CancelAfter(_headTimeout);
                (req, bad) = await ReadRequestAsync(stream, head.Token);
            }
            if (req is not null)
            {
                var left = _requestLimit(req.Path) - System.Diagnostics.Stopwatch.GetElapsedTime(started);
                cts.CancelAfter(left > TimeSpan.Zero ? left : TimeSpan.Zero);
            }
            var answered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            _answering.TryAdd(answered, 0);
            try { await AnswerAsync(stream, req, bad, started, cts.Token); }
            finally
            {
                _answering.TryRemove(answered, out _);
                answered.SetResult();
            }
        }
        catch (Exception e) when (e is IOException or SocketException or OperationCanceledException)
        {
            log($"http: connection dropped ({e.GetType().Name})");
        }
    }

    /// <summary>The handler's answer to one read request (or the bad request's own), written out.</summary>
    private async Task AnswerAsync(Stream stream, HttpRequest? req, HttpResponse? bad, long started, CancellationToken ct)
    {
        HttpResponse resp;
        try { resp = bad ?? await handler(req! with { StartedAt = started }, ct); }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            // Every handler failure is answered: bad input 400, anything else 500; both logged.
            bool input = e is ArgumentException or FormatException or OverflowException;
            log($"http: {req!.Method} {req.Path} failed with {(input ? 400 : 500)}: {e.GetType().Name}: {e.Message}");
            resp = input ? HttpResponse.Text(400, "bad request") : HttpResponse.Text(500, "internal error");
        }
        if (req is not null) resp = Negotiate(req, resp);
        await WriteAsync(stream, resp, ct);
    }

    /// <summary>
    /// A 200 the handler left unencoded, of a compressible type and at least <see cref="HttpEncoding.MinSize"/> bytes, is
    /// encoded by the request's Accept-Encoding at a fast level (the page comes pre-encoded from <see cref="StaticAsset"/>).
    /// </summary>
    internal static HttpResponse Negotiate(HttpRequest req, HttpResponse resp)
    {
        if (resp.ContentEncoding is not null || resp.Status != 200 || resp.Body.Length < HttpEncoding.MinSize || !HttpEncoding.Compressible(resp.ContentType))
            return resp;
        string? enc = HttpEncoding.Pick(req.Headers.GetValueOrDefault("accept-encoding"));
        return enc is null ? resp with { VaryEncoding = true } : resp with { Body = HttpEncoding.Encode(enc, resp.Body, best: false), ContentEncoding = enc, VaryEncoding = true };
    }

    internal static async Task<(HttpRequest? Request, HttpResponse? Bad)> ReadRequestAsync(Stream stream, CancellationToken ct)
    {
        byte[] buf = ArrayPool<byte>.Shared.Rent(MaxHead);
        try
        {
            int len = 0, headEnd = -1;
            while (headEnd < 0)
            {
                if (len >= MaxHead) return (null, HttpResponse.Text(431, "headers too large"));
                int n = await stream.ReadAsync(buf.AsMemory(len, MaxHead - len), ct);
                if (n == 0) return (null, HttpResponse.Text(400, "incomplete request"));
                len += n;
                headEnd = buf.AsSpan(0, len).IndexOf("\r\n\r\n"u8);
            }
            var (req, bad) = ParseHead(Encoding.ASCII.GetString(buf, 0, headEnd));
            if (bad is not null) return (null, bad);
            int bodyLen = 0;
            if (req!.Headers.TryGetValue("content-length", out var cl) && (!int.TryParse(cl, NumberStyles.Integer, CultureInfo.InvariantCulture, out bodyLen) || bodyLen < 0))
                return (null, HttpResponse.Text(400, "bad content-length"));
            if (bodyLen > MaxBodyFor(req.Path)) return (null, HttpResponse.Text(413, "body too large"));
            if (bodyLen == 0) return (req, null);
            int have = len - (headEnd + 4);
            var body = new byte[bodyLen];
            Array.Copy(buf, headEnd + 4, body, 0, Math.Min(have, bodyLen));
            while (have < bodyLen)
            {
                int n = await stream.ReadAsync(body.AsMemory(have, bodyLen - have), ct);
                if (n == 0) return (null, HttpResponse.Text(400, "incomplete body"));
                have += n;
            }
            return (req with { Body = body }, null);
        }
        finally { ArrayPool<byte>.Shared.Return(buf); }
    }

    /// <summary>The request line and headers. A repeated Host, Origin or X-Station header is a bad request.</summary>
    internal static (HttpRequest? Request, HttpResponse? Bad) ParseHead(string head)
    {
        var lines = head.Split("\r\n");
        var parts = lines[0].Split(' ');
        if (parts.Length != 3 || !parts[2].StartsWith("HTTP/1.", StringComparison.Ordinal)) return (null, HttpResponse.Text(400, "bad request line"));
        var (headers, bad) = ParseHeaders(lines);
        if (bad is not null) return (null, bad);
        string target = parts[1];
        int q = target.IndexOf('?', StringComparison.Ordinal);
        string path = q < 0 ? target : target[..q];
        return (new HttpRequest(parts[0], path, ParseQuery(target, q), headers, []), null);
    }

    /// <summary>The header lines after the request line, names without case; a repeated Host, Origin, X-Station or Content-Length is a bad request.</summary>
    private static (Dictionary<string, string> Headers, HttpResponse? Bad) ParseHeaders(string[] lines)
    {
        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var line in lines.Skip(1))
        {
            int colon = line.IndexOf(':', StringComparison.Ordinal);
            if (colon <= 0) return (headers, HttpResponse.Text(400, "bad header"));
            string name = line[..colon].Trim(), value = line[(colon + 1)..].Trim();
            if (headers.ContainsKey(name))
            {
                if (name.Equals("host", StringComparison.OrdinalIgnoreCase) || name.Equals("origin", StringComparison.OrdinalIgnoreCase)
                    || name.Equals("x-station", StringComparison.OrdinalIgnoreCase) || name.Equals("content-length", StringComparison.OrdinalIgnoreCase))
                    return (headers, HttpResponse.Text(400, $"repeated {name}"));
                headers[name] += ", " + value;
            }
            else headers[name] = value;
        }
        return (headers, null);
    }

    /// <summary>The query of the request target (its '?' at <paramref name="q"/>, -1 = none), unescaped; a later key wins.</summary>
    private static Dictionary<string, string> ParseQuery(string target, int q)
    {
        var query = new Dictionary<string, string>(StringComparer.Ordinal);
        if (q < 0) return query;
        foreach (var kv in target[(q + 1)..].Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            int eq = kv.IndexOf('=', StringComparison.Ordinal);
            string k = Uri.UnescapeDataString(eq < 0 ? kv : kv[..eq]);
            query[k] = eq < 0 ? "" : Uri.UnescapeDataString(kv[(eq + 1)..].Replace('+', ' '));
        }
        return query;
    }

    private static string Reason(int status) => status switch
    {
        200 => "OK", 202 => "Accepted", 304 => "Not Modified", 400 => "Bad Request", 403 => "Forbidden", 404 => "Not Found", 405 => "Method Not Allowed", 409 => "Conflict",
        413 => "Payload Too Large", 431 => "Request Header Fields Too Large", 500 => "Internal Server Error", 502 => "Bad Gateway",
        _ => "Status",
    };

    private const string FixedHeaders = "X-Content-Type-Options: nosniff\r\nX-Frame-Options: DENY\r\nReferrer-Policy: no-referrer\r\n"
        + "Content-Security-Policy: default-src 'self'; script-src 'self' 'unsafe-inline'; style-src 'unsafe-inline'; img-src 'self' data:; connect-src 'self'; frame-ancestors 'none'\r\n"
        + "Connection: close\r\n\r\n";

    /// <summary>The head and the body in one write (one send). A 304 carries no body, no Content-Length and no Content-Type.</summary>
    internal static async Task WriteAsync(Stream stream, HttpResponse r, CancellationToken ct)
    {
        var sb = new StringBuilder(512);
        sb.Append("HTTP/1.1 ").Append(r.Status).Append(' ').Append(Reason(r.Status)).Append("\r\n");
        if (r.Status != 304) sb.Append("Content-Type: ").Append(r.ContentType).Append("\r\nContent-Length: ").Append(r.Body.Length).Append("\r\n");
        if (r.ContentEncoding is not null) sb.Append("Content-Encoding: ").Append(r.ContentEncoding).Append("\r\n");
        if (r.VaryEncoding) sb.Append("Vary: Accept-Encoding\r\n");
        if (r.ETag is not null) sb.Append("ETag: ").Append(r.ETag).Append("\r\n");
        sb.Append("Cache-Control: ").Append(r.CacheControl).Append("\r\n").Append(FixedHeaders);
        string head = sb.ToString();
        int headLen = head.Length;   // ASCII: one byte per char
        int bodyLen = r.Status == 304 ? 0 : r.Body.Length;
        byte[] buf = ArrayPool<byte>.Shared.Rent(headLen + bodyLen);
        try
        {
            Encoding.ASCII.GetBytes(head, buf);
            r.Body.AsSpan(0, bodyLen).CopyTo(buf.AsSpan(headLen));
            await stream.WriteAsync(buf.AsMemory(0, headLen + bodyLen), ct);
            await stream.FlushAsync(ct);
        }
        finally { ArrayPool<byte>.Shared.Return(buf); }
    }
}
