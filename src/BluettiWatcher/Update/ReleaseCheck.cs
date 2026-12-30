namespace BluettiWatcher.Update;

/// <summary>What a verification found: the signed manifest, or why the release is refused.</summary>
internal sealed record ReleaseCheck(ReleaseManifest? Manifest, PageNote? Problem);
