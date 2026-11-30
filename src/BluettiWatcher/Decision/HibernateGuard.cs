using System.Globalization;

namespace BluettiWatcher.Decision;

/// <summary>
/// The last threshold, never on trust: the decision must have proposed it, no kill switch, and a FRESH reading taken right
/// before acting must be accepted (complete, plausible next to the last accepted one), on battery and at or under
/// hibernateAt. No fresh reading = no hibernation. Nothing here looks at a flag write or an earlier action.
/// </summary>
internal static class HibernateGuard
{
    private static bool Proposed(StationDecisionResult d) => d.Actions.Contains(StationAction.Hibernate);

    /// <summary>null = go on and take the fresh reading; else why not.</summary>
    public static string? BeforeRead(StationDecisionResult d, bool killSwitch)
    {
        if (!Proposed(d)) return "the decision did not propose it";
        if (killSwitch) return "disabled by the kill switch";
        return null;
    }

    /// <summary>null = hibernate; else why not.</summary>
    public static string? AfterRead(StationDecisionResult d, Reading? fresh, DateTimeOffset now, StationConfig c)
    {
        return Proposed(d) ? Fresh(fresh, d.State, now, c) : "the decision did not propose it";
    }

    /// <summary>The fresh reading right before acting: accepted next to <paramref name="state"/>, on battery, at or under hibernateAt. null = hibernate.</summary>
    public static string? Fresh(Reading? fresh, StationState state, DateTimeOffset now, StationConfig c)
    {
        if (fresh is null) return "no fresh reading";
        string why = StationDecision.Check(fresh, state, now, c);
        if (why.Length > 0) return $"the fresh reading is {why}";
        if (StationDecision.GridOf(fresh) != Grid.Off) return "not on battery";
        if (fresh.Soc > c.HibernateAt)
            return $"battery {fresh.Soc.Value.ToString("0.##", CultureInfo.InvariantCulture)} % is above {c.HibernateAt.ToString("0.##", CultureInfo.InvariantCulture)} %";
        return null;
    }
}
