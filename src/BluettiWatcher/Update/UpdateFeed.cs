using System.Net;

namespace BluettiWatcher.Update;

/// <summary>
/// The update's only network: the latest release's <c>update.json</c> and the signed zip, anonymous, from github.com and
/// *.githubusercontent.com over https and nowhere else. A redirect's address is checked before a request goes there. Every
/// address is built from this repository and the signed version, none is taken from an answer.
/// </summary>
internal sealed class UpdateFeed : IDisposable
{
    private const string Repository = "https://github.com/vitaliy-shatskiy/bluetti-watcher";
    private const int MaxRedirects = 5;
    internal const int MaxUpdateJson = 64 * 1024;
    internal static readonly TimeSpan RequestLimit = TimeSpan.FromSeconds(30);
    internal static readonly TimeSpan DownloadLimit = TimeSpan.FromMinutes(10);

    private readonly HttpMessageHandler _handler;
    private readonly HttpClient _http;
    private readonly IReadOnlyList<string> _keys;
    private readonly TimeProvider _time;

    /// <summary>Tests hand in the keys and a handler, so no test touches the network; the service passes neither.</summary>
    public UpdateFeed(TimeProvider time, IReadOnlyList<string>? keys = null, HttpMessageHandler? handler = null)
    {
        _time = time;
        _keys = keys ?? UpdateKeys.Trusted;
        // No automatic redirect, no cookie store, no proxy: every hop is this class's own.
        _handler = handler ?? new SocketsHttpHandler
        {
            AllowAutoRedirect = false,
            UseCookies = false,
            UseProxy = false,
            ConnectTimeout = TimeSpan.FromSeconds(15),
            PooledConnectionIdleTimeout = TimeSpan.FromSeconds(20),
        };
        _http = new HttpClient(_handler, disposeHandler: false) { Timeout = Timeout.InfiniteTimeSpan };
    }

    public void Dispose()
    {
        _http.Dispose();
        _handler.Dispose();
    }

#if UPDATE_TEST_FEED
    /// <summary>A trial build (the property UpdateTestFeed): a server on this PC stands in for GitHub.</summary>
    private const string Source = UpdateTrial.Feed;

    internal static bool Allowed(Uri uri) => string.Equals(uri.GetLeftPart(UriPartial.Authority), UpdateTrial.Feed, StringComparison.Ordinal);
#else
    private const string Source = Repository;

    internal static bool Allowed(Uri uri) => string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.Ordinal) && uri.IsDefaultPort
        && (string.Equals(uri.Host, "github.com", StringComparison.OrdinalIgnoreCase) || uri.Host.EndsWith(".githubusercontent.com", StringComparison.OrdinalIgnoreCase));
#endif

    private static readonly Uri LatestAddress = new($"{Source}/releases/latest/download/update.json");

    /// <summary>The page of a release, for a person to read or to install from by hand.</summary>
    public static Uri NotesAddress(Version version) => new($"{Repository}/releases/tag/v{version}");

    private static Uri ZipAddress(ReleaseManifest m) => new($"{Source}/releases/download/v{m.Version}/{m.File}");

    /// <summary>One look at the latest release. Throws only for the caller's own cancellation.</summary>
    public async Task<FeedAnswer> CheckAsync(CancellationToken ct)
    {
        using var limit = new CancellationTokenSource(RequestLimit, _time);
        using var either = CancellationTokenSource.CreateLinkedTokenSource(ct, limit.Token);
        try
        {
            using var res = await GetAsync(LatestAddress, either.Token);
            if (res.StatusCode == HttpStatusCode.NotFound) return new FeedAnswer.NoRelease();
            if (!res.IsSuccessStatusCode) return new FeedAnswer.NoAnswer($"HTTP {(int)res.StatusCode}");
            await res.Content.LoadIntoBufferAsync(MaxUpdateJson, either.Token);
            byte[] body = await res.Content.ReadAsByteArrayAsync(either.Token);
            return ReleaseSignature.Verify(body, _keys) switch
            {
                { Manifest: { } manifest } => new FeedAnswer.Found(manifest, body),
                { Problem: var problem } => new FeedAnswer.Refused(problem!),   // one of the two is always there
            };
        }
        catch (Exception e) when (Failure(e, ct) is { } why) { return new FeedAnswer.NoAnswer(why); }
    }

    /// <summary>The signed zip into <paramref name="path"/>: null when it is there and verified, else why not. The caller deletes a refused file.</summary>
    public async Task<PageNote?> DownloadAsync(ReleaseManifest manifest, string path, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(manifest);
        using var limit = new CancellationTokenSource(DownloadLimit, _time);
        using var either = CancellationTokenSource.CreateLinkedTokenSource(ct, limit.Token);
        try
        {
            using var res = await GetAsync(ZipAddress(manifest), either.Token);
            if (!res.IsSuccessStatusCode) return UpdatePackage.DownloadFailed($"HTTP {(int)res.StatusCode}");
            var body = await res.Content.ReadAsStreamAsync(either.Token);
            await using (body) return await UpdatePackage.SaveAsync(body, manifest, path, either.Token);
        }
        catch (Exception e) when (Failure(e, ct) is { } why) { return UpdatePackage.DownloadFailed(why); }
    }

    /// <summary>The failure in words; null for the caller's own cancellation and for a defect, which go on up.</summary>
    private static string? Failure(Exception e, CancellationToken ct) => e switch
    {
        OperationCanceledException when !ct.IsCancellationRequested => "no answer in time",
        HttpRequestException or IOException => e.Message,
        _ => null,
    };

    private async Task<HttpResponseMessage> GetAsync(Uri uri, CancellationToken ct)
    {
        for (int hop = 0; hop <= MaxRedirects; hop++)
        {
            if (!Allowed(uri)) throw new HttpRequestException($"a request to {uri.GetLeftPart(UriPartial.Authority)} refused: only GitHub is asked");
            using var req = new HttpRequestMessage(HttpMethod.Get, uri);
            // The name alone: no version, nothing of the user or the station.
            req.Headers.TryAddWithoutValidation("User-Agent", "bluetti-watcher");
            var res = await _http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct);
            if ((int)res.StatusCode is not (>= 300 and < 400) || res.Headers.Location is not { } to) return res;
            res.Dispose();
            uri = to.IsAbsoluteUri ? to : new Uri(uri, to);
        }
        throw new HttpRequestException("too many redirects");
    }
}
