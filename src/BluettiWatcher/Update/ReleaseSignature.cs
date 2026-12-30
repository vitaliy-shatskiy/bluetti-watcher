using System.Security.Cryptography;
using System.Text.Json;

namespace BluettiWatcher.Update;

/// <summary>
/// The signature of a release: <c>update.json</c> is <c>{ "signed": base64, "signature": base64 }</c>, the signature ECDSA
/// P-256 with SHA-256 over the bytes of <c>signed</c> (IEEE P1363, .NET's own format). Nothing of <c>signed</c> is read
/// before a trusted key verified it.
/// </summary>
internal static class ReleaseSignature
{
    private const int KeyBits = 256;

    public static ReleaseCheck Verify(ReadOnlyMemory<byte> updateJson, IReadOnlyList<string> keys)
    {
        ArgumentNullException.ThrowIfNull(keys);
        if (Halves(updateJson) is not var (signed, signature))
            return Refused(UpdateCodes.BadSignature, "update.json holds no signed text and signature");
        if (!keys.Any(k => Signs(k, signed, signature)))
            return Refused(UpdateCodes.BadSignature, "update.json is not signed by a key this version knows: install the release by hand");
        return ReleaseManifest.Parse(signed) is { } manifest
            ? new ReleaseCheck(manifest, null)
            : Refused(UpdateCodes.BadFile, "the signed text of update.json does not describe a release");
    }

    private static ReleaseCheck Refused(string code, string text) => new(null, new PageNote(code, text));

    private static (byte[] Signed, byte[] Signature)? Halves(ReadOnlyMemory<byte> updateJson)
    {
        try
        {
            using var doc = JsonDocument.Parse(updateJson);
            var root = doc.RootElement;
            return root.ValueKind == JsonValueKind.Object && Bytes(root, "signed") is { } signed && Bytes(root, "signature") is { } signature ? (signed, signature) : null;
        }
        catch (JsonException) { return null; }
    }

    private static byte[]? Bytes(JsonElement root, string name) =>
        root.TryGetProperty(name, out var e) && e.ValueKind == JsonValueKind.String && e.TryGetBytesFromBase64(out var bytes) ? bytes : null;

    /// <summary>A key that is empty or no P-256 public key signs nothing.</summary>
    private static bool Signs(string key, byte[] signed, byte[] signature)
    {
        if (key.Length == 0) return false;
        try
        {
            using var ecdsa = ECDsa.Create();
            ecdsa.ImportSubjectPublicKeyInfo(Convert.FromBase64String(key), out _);
            return ecdsa.KeySize == KeyBits && ecdsa.VerifyData(signed, signature, HashAlgorithmName.SHA256);
        }
        catch (Exception e) when (e is FormatException or CryptographicException) { return false; }
    }
}
