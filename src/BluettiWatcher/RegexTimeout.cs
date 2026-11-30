using System.Text.RegularExpressions;

namespace BluettiWatcher;

/// <summary>The match time-out every pattern runs under, and the match that fails closed when it runs out.</summary>
internal static class RegexTimeout
{
    /// <summary>The match time-out of every pattern: their input comes from files, the station and the environment.</summary>
    internal const int MatchTimeoutMs = 200;

    /// <summary><paramref name="input"/> matches; a match that runs out of time is no match, so the input is refused.</summary>
    internal static bool Matches(Regex pattern, string input)
    {
        try { return pattern.IsMatch(input); }
        catch (RegexMatchTimeoutException) { return false; }   // refused: never a pass on input that defeats the check
    }
}
