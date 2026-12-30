using System.IO.Compression;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using BluettiWatcher.Decision;
using BluettiWatcher.Update;

namespace BluettiWatcher.Tests.Update;

/// <summary>Releases signed with keys made for the run, and a world in which every condition of an automatic installation holds.</summary>
internal static class Ux
{
    public static readonly ECDsa Current = ECDsa.Create(ECCurve.NamedCurves.nistP256);
    public static readonly ECDsa Spare = ECDsa.Create(ECCurve.NamedCurves.nistP256);
    public static readonly IReadOnlyList<string> Keys = [Public(Current), Public(Spare)];

    public static readonly DateTimeOffset Noon = new(2026, 12, 30, 12, 0, 0, TimeSpan.Zero);
    public static readonly Version V220 = new(2, 2, 0), V221 = new(2, 2, 1), V230 = new(2, 3, 0);

    public static string Public(ECDsa key) => Convert.ToBase64String(key.ExportSubjectPublicKeyInfo());

    public static string SignedText(string version = "2.2.1", string file = "bw.zip", string size = "3", string? sha256 = null, string signedAt = "2026-12-28T12:00:00Z") =>
        $$"""{ "version": "{{version}}", "file": "{{file}}", "size": {{size}}, "sha256": "{{sha256 ?? new string('a', 64)}}", "signedAt": "{{signedAt}}" }""";

    /// <summary>update.json around <paramref name="signed"/>, whose signature is over <paramref name="over"/> when that differs.</summary>
    public static byte[] UpdateJson(string signed, ECDsa? key = null, string? over = null, DSASignatureFormat format = DSASignatureFormat.IeeeP1363FixedFieldConcatenation)
    {
        byte[] signature = (key ?? Current).SignData(Encoding.UTF8.GetBytes(over ?? signed), HashAlgorithmName.SHA256, format);
        return Encoding.UTF8.GetBytes($$"""{ "signed": "{{Convert.ToBase64String(Encoding.UTF8.GetBytes(signed))}}", "signature": "{{Convert.ToBase64String(signature)}}" }""");
    }

    public static string TextFor(byte[] zip, string version = "2.2.1") =>
        SignedText(version, size: zip.Length.ToString(System.Globalization.CultureInfo.InvariantCulture), sha256: Convert.ToHexStringLower(SHA256.HashData(zip)));

    public static ReleaseManifest Manifest(byte[] zip) => ReleaseManifest.Parse(Encoding.UTF8.GetBytes(TextFor(zip)))!;

    public static byte[] Zip(params (string Name, string Text)[] entries)
    {
        using var bytes = new MemoryStream();
        using (var zip = new ZipArchive(bytes, ZipArchiveMode.Create))
        {
            foreach (var (name, text) in entries)
            {
                using var w = new StreamWriter(zip.CreateEntry(name).Open());
                w.Write(text);
            }
        }
        return bytes.ToArray();
    }

    public static UpdateWorld World(DateTimeOffset? now = null) => new()
    {
        Now = now ?? Noon,
        Uptime = TimeSpan.FromHours(1),
        Running = new Version(2, 2, 0, 0),   // as an assembly has it
        Mains = Grid.On,
        ReadingAge = TimeSpan.FromSeconds(30),
        MaxGap = TimeSpan.FromSeconds(600),
    };

    /// <summary>The switch on, 2.2.1 seen, signed two days ago.</summary>
    public static UpdateState Offered(bool auto = true) => new()
    {
        Auto = auto,
        TriedAt = Noon.AddHours(-3),
        CheckedAt = Noon.AddHours(-3),
        Latest = new OfferedRelease(V221, Noon.AddDays(-2)),
        Highest = V221,
    };

    public static HttpResponseMessage Bytes(byte[] body) => new(HttpStatusCode.OK) { Content = new ByteArrayContent(body) };

    public static HttpResponseMessage Redirect(string to)
    {
        var r = new HttpResponseMessage(HttpStatusCode.Found);
        r.Headers.Location = new Uri(to, UriKind.RelativeOrAbsolute);
        return r;
    }
}

/// <summary>GitHub as the test wants it; keeps every address that was asked.</summary>
internal sealed class FakeGitHub(Func<Uri, CancellationToken, Task<HttpResponseMessage>> answer) : HttpMessageHandler
{
    public FakeGitHub(Func<Uri, HttpResponseMessage> answer) : this((uri, _) => Task.FromResult(answer(uri))) { }

    public List<HttpRequestMessage> Seen { get; } = [];
    public IEnumerable<string> Addresses => Seen.Select(r => r.RequestUri!.AbsoluteUri);

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        Seen.Add(request);
        return answer(request.RequestUri!, cancellationToken);
    }
}
