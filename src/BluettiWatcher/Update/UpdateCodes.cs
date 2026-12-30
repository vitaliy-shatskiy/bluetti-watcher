namespace BluettiWatcher.Update;

/// <summary>The problem codes of <c>/api/update</c>; the page words them (<c>up_</c> + the code, hyphens as underscores).</summary>
internal static class UpdateCodes
{
    // the button does not act
    public const string NeedsMains = "needs-mains";
    public const string Busy = "busy";
    public const string Off = "off";
    public const string NoOffer = "no-offer";
    // the download
    public const string DownloadFailed = "download-failed";
    public const string BadSignature = "bad-signature";
    public const string BadFile = "bad-file";
    public const string Withdrawn = "withdrawn";
    public const string Disk = "disk";
}
