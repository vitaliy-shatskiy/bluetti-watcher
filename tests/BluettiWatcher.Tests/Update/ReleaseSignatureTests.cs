using System.Security.Cryptography;
using System.Text;
using BluettiWatcher.Update;
using static BluettiWatcher.Tests.Update.Ux;

namespace BluettiWatcher.Tests.Update;

public sealed class ReleaseSignatureTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Verify_SignedByEitherKey_GivesTheManifest(bool spare)
    {
        var (manifest, problem) = ReleaseSignature.Verify(UpdateJson(SignedText(sha256: new string('A', 64)), spare ? Spare : Current), Keys);
        Assert.Null(problem);
        Assert.Equal(new ReleaseManifest(V221, "bw.zip", 3, new string('a', 64), Noon.AddDays(-2)), manifest);
    }

    public static TheoryData<string> Untrusted => [.. UntrustedFiles.Keys];

    private static readonly Dictionary<string, byte[]> UntrustedFiles = new()
    {
        ["another text than the signed one"] = UpdateJson(SignedText("2.3.0"), over: SignedText()),
        ["another key"] = UpdateJson(SignedText(), ECDsa.Create(ECCurve.NamedCurves.nistP256)),
        ["a DER signature"] = UpdateJson(SignedText(), format: DSASignatureFormat.Rfc3279DerSequence),
        ["no signature"] = """{ "signed": "e30=" }"""u8.ToArray(),
        ["an empty signature"] = """{ "signed": "e30=", "signature": "" }"""u8.ToArray(),
        ["no base64"] = """{ "signed": "{}", "signature": "e30=" }"""u8.ToArray(),
        ["cut short"] = UpdateJson(SignedText())[..^20],
        ["an array"] = "[]"u8.ToArray(),
        ["empty"] = [],
        ["a page"] = "<html></html>"u8.ToArray(),
    };

    [Theory]
    [MemberData(nameof(Untrusted))]
    public void Verify_NotSignedByAKnownKey_IsRefused(string file)
    {
        var (manifest, problem) = ReleaseSignature.Verify(UntrustedFiles[file], Keys);
        Assert.Null(manifest);
        Assert.Equal("bad-signature", problem!.Code);
    }

    [Fact]
    public void Verify_NoUsableKey_IsRefused()
    {
        using var p384 = ECDsa.Create(ECCurve.NamedCurves.nistP384);
        byte[] file = UpdateJson(SignedText(), p384);
        foreach (var keys in new IReadOnlyList<string>[] { [], ["", ""], ["no key"], ["e30="], [Public(p384)] })
            Assert.Equal("bad-signature", ReleaseSignature.Verify(file, keys).Problem!.Code);
        // one bad key does not stop the other
        Assert.NotNull(ReleaseSignature.Verify(UpdateJson(SignedText()), ["no key", Public(Current)]).Manifest);
    }

    public static TheoryData<string> NoReleases =>
    [
        SignedText("2.2"), SignedText("2.2.1.0"), SignedText("02.2.1"), SignedText("2.2.1-rc"), SignedText("../2.2.1"),
        SignedText(file: "../bw.zip"), SignedText(file: "a/bw.zip"), SignedText(file: "C:bw.zip"), SignedText(file: ".zip"), SignedText(file: "bw.exe"), SignedText(file: new string('b', 100) + ".zip"),
        SignedText(size: "0"), SignedText(size: "-3"), SignedText(size: "1.5"), SignedText(size: "\"3\""), SignedText(size: "67108865"),
        SignedText(sha256: new string('a', 63)), SignedText(sha256: new string('g', 64)),
        SignedText(signedAt: ""), SignedText(signedAt: "yesterday"),
        "{}", "[]", "no json",
    ];

    [Theory]
    [MemberData(nameof(NoReleases))]
    public void Verify_SignedTextThatIsNoRelease_IsRefused(string text)
    {
        var (manifest, problem) = ReleaseSignature.Verify(UpdateJson(text), Keys);
        Assert.Null(manifest);
        Assert.Equal("bad-file", problem!.Code);
    }

    [Fact]
    public void Parse_TheLargestZipAndATimeWithoutAnOffset_AreRead()
    {
        var m = ReleaseManifest.Parse(Encoding.UTF8.GetBytes(SignedText(size: "67108864", signedAt: "2026-12-28T12:00:00")))!;
        Assert.Equal((64L * 1024 * 1024, Noon.AddDays(-2)), (m.Size, m.SignedAt));
    }

    [Fact]
    public void Trusted_IsTheTwoBuiltInKeys_EachEmptyOrAP256Key()
    {
        Assert.Equal([UpdateKeys.Current, UpdateKeys.Spare], UpdateKeys.Trusted);
        foreach (var key in UpdateKeys.Trusted.Where(k => k.Length > 0))
        {
            using var ecdsa = ECDsa.Create();
            ecdsa.ImportSubjectPublicKeyInfo(Convert.FromBase64String(key), out _);
            Assert.Equal(256, ecdsa.KeySize);
        }
    }
}
