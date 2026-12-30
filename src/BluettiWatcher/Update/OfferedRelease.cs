namespace BluettiWatcher.Update;

/// <summary>The latest release as last seen. The zip's hash is not kept: it is read again, signed, right before an installation.</summary>
internal sealed record OfferedRelease(Version Version, DateTimeOffset SignedAt);
