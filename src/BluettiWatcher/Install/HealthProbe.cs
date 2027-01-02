using System.Net;

namespace BluettiWatcher.Install;

/// <summary>Whether the service on this PC answers at a port.</summary>
internal static class HealthProbe
{
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(3);

    /// <summary>A new connection for each question: the service that answers may be another one than a moment ago.</summary>
    private static readonly HttpClient Http = new(new SocketsHttpHandler { UseProxy = false, AllowAutoRedirect = false, PooledConnectionLifetime = TimeSpan.Zero }) { Timeout = Limit };

    /// <summary>One question. Anything but 200 (a refused connection, no answer in time, an error status) is "not yet".</summary>
    public static async Task<bool> AnswersAsync(int port)
    {
        try
        {
            using var answer = await Http.GetAsync(new Uri($"http://127.0.0.1:{port}/api/health"), HttpCompletionOption.ResponseHeadersRead);
            return answer.StatusCode == HttpStatusCode.OK;
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException or IOException) { return false; }
    }
}
