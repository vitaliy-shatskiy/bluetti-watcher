using System.Net;
using System.Text.Json;
using BluettiWatcher.Decision;

namespace BluettiWatcher.Io;

internal sealed partial class BluettiCloudReader
{
    private const string AccessTokenField = "access_token";
    private const string RefreshTokenField = "refresh_token";

    private (CloudToken? Token, string Why) CurrentToken()
    {
        if (_unsaved is not { } kept) return LoadToken();
        try
        {
            Save(config.CloudTokenFile, kept);
            _unsaved = null;
            log("cloud: the refreshed token is written now");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            log($"cloud: the refreshed token still could not be written ({e.GetType().Name}); kept in memory");
        }
        return (kept, "");
    }

    /// <summary>
    /// The token and the station's serial for <see cref="CloudHistoryReader"/>: the same token, refreshed early as a read
    /// refreshes it; the serial is the one the last device list gave (one device-list read when none has yet).
    /// <paramref name="refused"/>: the access token the history API answered msgCode 805 to; refreshed now unless a read
    /// already replaced it. Holds the reader's lock for these calls: a cloud read waits for them (design.md §4a).
    /// </summary>
    internal async Task<(string? Access, string? Serial, string Why)> HistorySessionAsync(string? refused, CancellationToken ct)
    {
        await _gate.WaitAsync(ct);
        try
        {
            if (_serial is null)
            {
                var (_, why) = await WithTokenAsync(DevicesAsync, ct);
                if (_serial is null) return (null, null, why.Length > 0 ? why : $"no {config.Station.Model} serial in the cloud answer");
            }
            if (refused is not null)
            {
                var (current, currentWhy) = CurrentToken();
                if (current is null) return (null, null, currentWhy);
                if (!string.Equals(current.Access, refused, StringComparison.Ordinal)) return (current.Access, _serial, "");
                var (renewed, refreshWhy) = await RefreshAsync(current, ct);
                return renewed is null ? (null, null, $"msgCode {Expired} (token expired) and {refreshWhy}") : (renewed.Access, _serial, "");
            }
            var (token, _, tokenWhy) = await FreshTokenAsync(ct);
            return token is null ? (null, null, tokenWhy) : (token.Access, _serial, "");
        }
        finally { _gate.Release(); }
    }

    /// <summary>The current token, refreshed first when it expires within <see cref="RefreshAhead"/>.</summary>
    private async Task<(CloudToken? Token, bool Refreshed, string Why)> FreshTokenAsync(CancellationToken ct)
    {
        var (token, why) = CurrentToken();
        if (token is null) return (null, false, why);
        var now = time.GetUtcNow();
        if (token.ExpiresAt - now >= RefreshAhead || (_earlyRefreshFailedAt is { } failedAt && now - failedAt < EarlyRefreshHold)) return (token, false, "");
        var (fresh, failed) = await RefreshAsync(token, ct);
        if (fresh is not null) return (fresh, true, "");
        // The token may still be good: read with it, and try the refresh again in an hour, not every poll.
        _earlyRefreshFailedAt = now;
        log($"cloud: the early token refresh failed - {failed}; reading with the current token");
        return (token, true, "");
    }

    /// <summary>One cloud call with the current token: refreshed first when due, and once more after a refresh when it answers 805.</summary>
    private async Task<(Reading? Reading, string Why)> WithTokenAsync(Func<string, CancellationToken, Task<(int? MsgCode, Reading? Reading, string Why)>> call, CancellationToken ct)
    {
        var (token, refreshed, why) = await FreshTokenAsync(ct);
        if (token is null) return (null, why);
        // The access token already answered 805 and its refresh was refused: no call can succeed until a new sign-in.
        if (HeldRefusal(token) is { } held && string.Equals(held.DeadAccess, token.Access, StringComparison.Ordinal)) return (null, SignInNeeded(held));
        var answer = await call(token.Access, ct);
        if (answer.MsgCode != Expired) return (answer.Reading, answer.Why);
        if (refreshed) return (null, $"msgCode {Expired} (token expired) after a token refresh");
        var (renewed, refreshWhy) = await RefreshAsync(token, ct);
        if (renewed is null && _refused is { } refused && string.Equals(refused.Refresh, token.Refresh, StringComparison.Ordinal)) _refused = refused with { DeadAccess = token.Access };
        if (renewed is null) return (null, $"msgCode {Expired} (token expired) and {refreshWhy}");
        answer = await call(renewed.Access, ct);
        return answer.MsgCode == Expired ? (null, $"msgCode {Expired} (token expired) after a token refresh") : (answer.Reading, answer.Why);
    }

    /// <summary>A refused refresh token still held back: no call goes out with it until a new sign-in or the hold passes.</summary>
    private Refusal? HeldRefusal(CloudToken token)
    {
        if (_refused is not { } r) return null;
        if (string.Equals(r.Refresh, token.Refresh, StringComparison.Ordinal) && time.GetUtcNow() - r.At < RefusedHold) return r;
        if (!string.Equals(r.Refresh, token.Refresh, StringComparison.Ordinal)) _refused = null;   // a sign-in outside the page (--cloud-login) replaced the token
        return null;
    }

    private static string SignInNeeded(Refusal r) =>
        Invariant($"sign-in needed: the token refresh was refused (HTTP {r.Http}); sign in again on the page or with --cloud-login (no retry for {RefusedHold.TotalHours:0} h)");

    private async Task<(CloudToken? Token, string Why)> RefreshAsync(CloudToken token, CancellationToken ct)
    {
        if (token.Refresh.Length == 0) return (null, "the token file has no refresh token");
        if (HeldRefusal(token) is { } held) return (null, SignInNeeded(held));
        using var req = new HttpRequestMessage(HttpMethod.Post, new Uri(TokenUrl))
        {
            Content = new FormUrlEncodedContent([
                new("grant_type", "refresh_token"), new(RefreshTokenField, token.Refresh),
                new("client_id", ClientId), new("client_secret", ClientSecret)]),
        };
        var (status, body, why) = await SendAsync(req, ct);
        if (body is null) return (null, $"the token refresh {why}");
        if (status is HttpStatusCode.BadRequest or HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
        {
            // A dead grant answers the same every time: held back instead of sent at every poll.
            var refused = new Refusal(token.Refresh, null, (int)status, time.GetUtcNow());
            _refused = refused;
            return (null, SignInNeeded(refused));
        }
        if (status != HttpStatusCode.OK) return (null, Invariant($"the token refresh answered HTTP {(int)status}"));
        CloudToken? fresh;
        try
        {
            using var doc = JsonDocument.Parse(body);
            fresh = Renewed(doc.RootElement, token, time.GetUtcNow().ToUnixTimeSeconds());
        }
        catch (JsonException) { return (null, "the token refresh answer is not JSON"); }
        if (fresh is null) return (null, "the token refresh answer has no access token");
        // The server may have retired the old pair: the new one is used whether or not it reached the disk.
        _unsaved = null;
        try { Save(config.CloudTokenFile, fresh); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            _unsaved = fresh;
            log($"cloud: the refreshed token could not be written ({e.GetType().Name}); kept in memory, written again next poll");
        }
        return (fresh, "");
    }

    /// <summary>A standard OAuth2 answer (or one wrapped in <c>data</c>); a missing refresh token, type or lifetime keeps the old one.</summary>
    internal static CloudToken? Renewed(JsonElement root, CloudToken old, long now)
    {
        var t = root.ValueKind == JsonValueKind.Object && !root.TryGetProperty(AccessTokenField, out _) && root.TryGetProperty("data", out var data) ? data : root;
        if (t.ValueKind != JsonValueKind.Object || Str(t, AccessTokenField) is not { Length: > 0 } access) return null;
        return new CloudToken(access, Str(t, RefreshTokenField) is { Length: > 0 } r ? r : old.Refresh, Str(t, "token_type") ?? old.TokenType,
            t.TryGetProperty("expires_in", out var e) && Long(e) is long exp && exp > 0 ? exp : old.ExpiresIn, now);
    }

    private (CloudToken? Token, string Why) LoadToken()
    {
        string text;
        try { text = File.ReadAllText(config.CloudTokenFile); }
        catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException) { return (null, "no token file"); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return (null, $"the token file is unreadable ({e.GetType().Name})"); }
        try
        {
            using var doc = JsonDocument.Parse(text);
            var t = doc.RootElement;
            if (t.ValueKind != JsonValueKind.Object || Str(t, AccessTokenField) is not { Length: > 0 } access) return (null, "the token file has no access token");
            long Field(string k) => t.TryGetProperty(k, out var v) ? Long(v) ?? 0 : 0;
            return (new CloudToken(access, Str(t, RefreshTokenField) ?? "", Str(t, "token_type") ?? "bearer", Field("expires_in"), Field("created_at")), "");
        }
        catch (JsonException) { return (null, $"the token file is not JSON (torn or zeroed?): {config.CloudTokenFile} needs a fresh token from a new login"); }
    }

    /// <summary>Temp file beside it, flushed to the disk, then a replace: a reader (or a hard power loss) never leaves half a token file.</summary>
    internal static void Save(string path, CloudToken t)
    {
        string tmp = path + ".tmp";
        using (var fs = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None))
        {
            using (var w = new Utf8JsonWriter(fs))
            {
                w.WriteStartObject();
                w.WriteString(AccessTokenField, t.Access);
                w.WriteString(RefreshTokenField, t.Refresh);
                w.WriteString("token_type", t.TokenType);
                w.WriteNumber("expires_in", t.ExpiresIn);
                w.WriteNumber("created_at", t.CreatedAt);
                w.WriteEndObject();
            }
            fs.Flush(flushToDisk: true);
        }
        File.Move(tmp, path, overwrite: true);
    }
}
