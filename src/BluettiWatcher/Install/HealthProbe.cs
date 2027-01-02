using System.Net;

namespace BluettiWatcher.Install;

/// <summary>Whether the service on this PC answers at a port.</summary>
internal static class HealthProbe
{
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(3);

    /// <summary>One question. Anything but 200 (a refused connection, no answer in time, an error status) is "not yet".</summary>
    public static async Task<bool> AnswersAsync(int port)
    {
        using var handler = new SocketsHttpHandler { UseProxy = false, AllowAutoRedirect = false };
        using var http = new HttpClient(handler) { Timeout = Limit };
        try
        {
            using var answer = await http.GetAsync(new Uri($"http://127.0.0.1:{port}/api/health"), HttpCompletionOption.ResponseHeadersRead);
            return answer.StatusCode == HttpStatusCode.OK;
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException or IOException) { return false; }
    }
}
