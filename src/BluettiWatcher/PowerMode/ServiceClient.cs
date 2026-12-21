using System.Net.Http.Headers;
using System.Text;

namespace BluettiWatcher.PowerMode;

/// <summary>The command line's way to the running service: its API on 127.0.0.1, synchronous as the command is, bounded.</summary>
/// <remarks>Pattern: Proxy.</remarks>
internal sealed class ServiceClient : IDisposable
{
    private readonly SocketsHttpHandler _handler = new() { UseProxy = false, AllowAutoRedirect = false };
    private readonly HttpClient _http;

    public ServiceClient(int port)
    {
        _http = new HttpClient(_handler, disposeHandler: false)
        {
            BaseAddress = new Uri($"http://127.0.0.1:{port.ToString(System.Globalization.CultureInfo.InvariantCulture)}/"),
            Timeout = TimeSpan.FromSeconds(15),   // past the server's own request limit
        };
        _http.DefaultRequestHeaders.Add("X-Station", "1");
    }

    public ServiceAnswer Post(string path, string json)
    {
        using var body = new ByteArrayContent(Encoding.UTF8.GetBytes(json));
        body.Headers.ContentType = new MediaTypeHeaderValue("application/json");
        using var request = new HttpRequestMessage(HttpMethod.Post, path) { Content = body };
        return Send(request);
    }

    public ServiceAnswer Get(string path)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, path);
        return Send(request);
    }

    private ServiceAnswer Send(HttpRequestMessage request)
    {
        try
        {
            using var response = _http.Send(request);
            using var reader = new StreamReader(response.Content.ReadAsStream(), Encoding.UTF8);
            return new((int)response.StatusCode, reader.ReadToEnd().Trim());
        }
        catch (HttpRequestException e) when (e.HttpRequestError == HttpRequestError.ConnectionError) { return new(ServiceAnswer.NoService, e.Message); }
        catch (Exception e) when (e is HttpRequestException or OperationCanceledException or IOException) { return new(ServiceAnswer.NoAnswer, e.Message); }
    }

    public void Dispose()
    {
        _http.Dispose();
        _handler.Dispose();
    }
}
