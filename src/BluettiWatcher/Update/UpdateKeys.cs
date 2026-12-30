namespace BluettiWatcher.Update;

/// <summary>
/// The public keys a release may be signed with, SubjectPublicKeyInfo as base64 (ECDSA P-256): the current one and the
/// spare, whose private half is kept in another place. An empty one verifies nothing. <c>tools/release.ps1</c> reads both
/// constants by pattern: they stay plain literals.
/// </summary>
internal static class UpdateKeys
{
    public const string Current = "";
    public const string Spare = "";

#if UPDATE_TEST_FEED
    public static IReadOnlyList<string> Trusted => [UpdateTrial.Key];
#else
    public static IReadOnlyList<string> Trusted => [Current, Spare];
#endif
}
