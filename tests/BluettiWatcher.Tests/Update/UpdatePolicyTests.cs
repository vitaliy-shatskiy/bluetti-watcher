using BluettiWatcher.Decision;
using BluettiWatcher.Update;
using static BluettiWatcher.Tests.Update.Ux;

namespace BluettiWatcher.Tests.Update;

public sealed class UpdatePolicyTests
{
    private static readonly TimeSpan Minute = TimeSpan.FromMinutes(1);

    private static FeedAnswer.Found Found(Version version, DateTimeOffset? signedAt = null) =>
        new(new ReleaseManifest(version, "bw.zip", 3, "", signedAt ?? Noon.AddDays(-2)), default);

    // ---- the daily check

    [Fact]
    public void CheckDue_24HoursAfterTheLastTry_AndNotInTheFirst5Minutes()
    {
        var tried = new UpdateState { TriedAt = Noon.AddHours(-24) };
        Assert.True(UpdatePolicy.CheckDue(tried, World()));
        Assert.False(UpdatePolicy.CheckDue(tried, World(Noon.AddSeconds(-1))));
        Assert.True(UpdatePolicy.CheckDue(new UpdateState(), World()));
        Assert.True(UpdatePolicy.CheckDue(tried, World() with { Uptime = 5 * Minute }));
        Assert.False(UpdatePolicy.CheckDue(tried, World() with { Uptime = 5 * Minute - TimeSpan.FromSeconds(1) }));
        Assert.False(UpdatePolicy.CheckDue(tried, World() with { Enabled = false }));
    }

    [Fact]
    public void Sane_TimeInTheFuture_CountsAsNow()
    {
        var wrong = new UpdateState
        {
            TriedAt = Noon.AddYears(4), InstallTriedAt = Noon.AddDays(1), CheckedAt = Noon.AddYears(4),
            Attempt = new UpdateAttempt(V220, V221, Noon.AddHours(1)),
        };
        Assert.False(UpdatePolicy.CheckDue(wrong, World()));
        var sane = UpdatePolicy.Sane(wrong, World());
        Assert.Equal(new UpdateState { TriedAt = Noon, InstallTriedAt = Noon, CheckedAt = Noon, Attempt = new UpdateAttempt(V220, V221, Noon) }, sane);
        Assert.True(UpdatePolicy.CheckDue(sane, World(Noon.AddHours(24))));
        // a clock that is not set yet after a start changes nothing
        Assert.Equal(wrong, UpdatePolicy.Sane(wrong, World() with { Uptime = Minute }));
        Assert.Equal(Offered(), UpdatePolicy.Sane(Offered(), World()));
    }

    // ---- the offer

    [Theory]
    [InlineData("2.2.0", null, false)]     // the running one, whose assembly says 2.2.0.0
    [InlineData("2.1.9", null, false)]
    [InlineData("2.2.1", "2.3.0", false)]  // a higher one was verified here
    [InlineData("2.2.1", "2.2.1", true)]
    [InlineData("2.2.10", "2.2.9", true)]
    public void Offer_VersionNotHigher_OffersNothing(string version, string? highest, bool offered)
    {
        var state = UpdatePolicy.Answered(new UpdateState { Auto = true, Highest = highest is null ? null : Version.Parse(highest) }, Found(Version.Parse(version)), Noon);
        Assert.Equal(offered, UpdatePolicy.Offer(state, World()) is not null);
        Assert.Equal(offered, UpdatePolicy.Button(state, World()).Acts);
        Assert.Equal(offered ? UpdateStep.Ask : UpdateStep.None, UpdatePolicy.Automatic(state, World()));
        Assert.Null(UpdatePolicy.Offer(state, World() with { Enabled = false }));
    }

    [Fact]
    public void Answered_LowerThanTheHighest_KeepsTheHighest()
    {
        var state = UpdatePolicy.Answered(new UpdateState(), Found(V230), Noon);
        Assert.Equal(V230, state.Highest);
        state = UpdatePolicy.Answered(state, Found(V221), Noon);
        Assert.Equal((V230, V221), (state.Highest, state.Latest!.Version));
        Assert.Null(UpdatePolicy.Offer(state, World()));
    }

    // ---- the button

    [Theory]
    [InlineData("On", 30, null)]
    [InlineData("Unknown", 30, null)]
    [InlineData("Off", 30, "needs-mains")]
    [InlineData("Off", 600, null)]   // too old to tell
    [InlineData("Off", null, null)]
    public void Button_MainsOff_DoesNotAct(string mains, int? ageSec, string? problem)
    {
        var world = World() with { Mains = Enum.Parse<Grid>(mains), ReadingAge = ageSec is { } s ? TimeSpan.FromSeconds(s) : null };
        var (acts, why) = UpdatePolicy.Button(Offered(auto: false), world);
        Assert.Equal((problem is null, problem), (acts, why?.Code));
    }

    [Fact]
    public void Button_CannotAct_SaysWhy()
    {
        var blocked = new PageNote("other-folder", "another folder");
        Assert.Equal((false, blocked), UpdatePolicy.Button(Offered(), World() with { Blocked = blocked }));
        Assert.Equal("busy", UpdatePolicy.Button(UpdatePolicy.Started(Offered(), World(), V221, automatic: true), World()).Problem!.Code);
        Assert.Equal((false, null), UpdatePolicy.Button(new UpdateState(), World()));
    }

    [Fact]
    public void Unconfirmed_NotTheLatestAnyMore_IsWithdrawn()
    {
        Assert.Null(UpdatePolicy.Unconfirmed(V221, Found(V221)));
        Assert.Null(UpdatePolicy.Unconfirmed(V221, Found(V230)));   // a newer one came out since: the press installs that
        Assert.Equal("withdrawn", UpdatePolicy.Unconfirmed(V230, Found(V221))!.Code);
        Assert.Equal("withdrawn", UpdatePolicy.Unconfirmed(V221, new FeedAnswer.NoRelease())!.Code);
        Assert.Equal("download-failed", UpdatePolicy.Unconfirmed(V221, new FeedAnswer.NoAnswer("HTTP 502"))!.Code);
        Assert.Equal("bad-signature", UpdatePolicy.Unconfirmed(V221, new FeedAnswer.Refused(new PageNote("bad-signature", "")))!.Code);
    }

    // ---- the automatic installation

    [Fact]
    public void Automatic_SwitchOff_InstallsNothing()
    {
        Assert.Equal(UpdateStep.None, UpdatePolicy.Automatic(Offered(auto: false), World()));
        Assert.Equal(UpdateStep.None, UpdatePolicy.Automatic(Offered(auto: false), World() with { JustAsked = true }));
    }

    [Fact]
    public void Automatic_EveryConditionHolds_Installs()
    {
        Assert.Equal(UpdateStep.Ask, UpdatePolicy.Automatic(Offered(), World()));
        var asked = UpdatePolicy.Answered(UpdatePolicy.Asked(Offered(), Noon, UpdateStep.Ask), Found(V221), Noon);
        Assert.Equal(UpdateStep.Install, UpdatePolicy.Automatic(asked, World() with { JustAsked = true }));
        // a newer release found by that very question has its own 24 hours
        var newer = UpdatePolicy.Answered(asked, Found(V230, Noon.AddHours(-1)), Noon);
        Assert.Equal(UpdateStep.None, UpdatePolicy.Automatic(newer, World() with { JustAsked = true }));
    }

    public static TheoryData<string, bool> Conditions => new()
    {
        { "signed 24 h ago", true }, { "signed 1 s less ago", false }, { "signed in the future", false },
        { "signed 90 days ago", true }, { "signed 1 s more ago", false },
        { "mains off", false }, { "mains unknown", false }, { "no reading", false }, { "old reading", false }, { "reading of the future", false },
        { "no station", true },
        { "outage in 30 min", false }, { "outage in 31 min", true }, { "outage on", false }, { "no station, outage in 30 min", false },
        { "blocked", false }, { "running already", false }, { "update check off", false },
    };

    [Theory]
    [MemberData(nameof(Conditions))]
    public void Automatic_OneConditionChanged_Decides(string what, bool installs)
    {
        static UpdateState Signed(TimeSpan ago) => Offered() with { Latest = new OfferedRelease(V221, Noon - ago) };
        var second = TimeSpan.FromSeconds(1);
        var w = World() with { JustAsked = true };
        var (state, world) = what switch
        {
            "signed 24 h ago" => (Signed(TimeSpan.FromHours(24)), w),
            "signed 1 s less ago" => (Signed(TimeSpan.FromHours(24) - second), w),
            "signed in the future" => (Signed(TimeSpan.FromHours(-1)), w),
            "signed 90 days ago" => (Signed(TimeSpan.FromDays(90)), w),
            "signed 1 s more ago" => (Signed(TimeSpan.FromDays(90) + second), w),
            "mains off" => (Offered(), w with { Mains = Grid.Off }),
            "mains unknown" => (Offered(), w with { Mains = Grid.Unknown }),
            "no reading" => (Offered(), w with { ReadingAge = null }),
            "old reading" => (Offered(), w with { ReadingAge = w.MaxGap }),
            "reading of the future" => (Offered(), w with { ReadingAge = -second }),
            "no station" => (Offered(), w with { SourcesOff = true, Mains = Grid.Unknown, ReadingAge = null }),
            "outage in 30 min" => (Offered(), w with { OutageStart = Noon + 30 * Minute }),
            "outage in 31 min" => (Offered(), w with { OutageStart = Noon + 31 * Minute }),
            "outage on" => (Offered(), w with { OutageStart = Noon - 30 * Minute }),
            "no station, outage in 30 min" => (Offered(), w with { SourcesOff = true, OutageStart = Noon + 30 * Minute }),
            "blocked" => (Offered(), w with { Blocked = new PageNote("other-folder", "") }),
            "running already" => (UpdatePolicy.Started(Offered(), w, V221, automatic: false), w),
            "update check off" => (Offered(), w with { Enabled = false }),
            _ => throw new ArgumentOutOfRangeException(nameof(what)),
        };
        Assert.Equal(installs ? UpdateStep.Install : UpdateStep.None, UpdatePolicy.Automatic(state, world));
        // with no fresh answer the same conditions decide whether to ask for one
        Assert.Equal(installs ? UpdateStep.Ask : UpdateStep.None, UpdatePolicy.Automatic(state, world with { JustAsked = false }));
    }

    [Fact]
    public void Automatic_AskedInVain_AsksAgainAfter24Hours()
    {
        var asked = UpdatePolicy.Asked(Offered(), Noon, UpdateStep.Ask);
        Assert.Equal((Noon, Noon), (asked.TriedAt, asked.InstallTriedAt));
        Assert.Equal(UpdateStep.None, UpdatePolicy.Automatic(asked, World(Noon.AddHours(24).AddSeconds(-1))));
        Assert.Equal(UpdateStep.Ask, UpdatePolicy.Automatic(asked, World(Noon.AddHours(24))));
        Assert.Null(UpdatePolicy.Asked(Offered(), Noon).InstallTriedAt);
    }

    [Fact]
    public void Automatic_FailedVersion_WaitsForAPress()
    {
        var world = World() with { JustAsked = true };
        var failed = UpdatePolicy.Ended(UpdatePolicy.Started(Offered(), world, V221, automatic: false), "health");
        Assert.Equal(new UpdateFailure(V221, "health"), failed.Failed);
        Assert.Null(failed.Attempt);
        Assert.Equal(UpdateStep.None, UpdatePolicy.Automatic(failed, world));
        Assert.Equal((true, null), UpdatePolicy.Button(failed, world));
        // the next version is another matter
        Assert.Equal(UpdateStep.Install, UpdatePolicy.Automatic(UpdatePolicy.Answered(failed, Found(V230), Noon), world));
    }

    [Fact]
    public void Automatic_VersionLeftByHandAfterItWasInstalled_IsNotInstalledAgain()
    {
        var world = World() with { JustAsked = true };
        var updated = UpdatePolicy.Ended(UpdatePolicy.Started(Offered(), world, V221, automatic: true), null);
        Assert.Equal((null, null, V221), (updated.Attempt, updated.Failed, updated.AutoRun));
        // installed by a press, then the user went back by hand: it does not come again by itself
        Assert.Equal(V221, UpdatePolicy.Ended(UpdatePolicy.Started(Offered(), world, V221, automatic: false), null).AutoRun);
        Assert.Null(UpdatePolicy.Ended(UpdatePolicy.Started(Offered(), world, V221, automatic: false), "hung").AutoRun);
        Assert.Equal(UpdateStep.None, UpdatePolicy.Automatic(updated, world));
        Assert.True(UpdatePolicy.Button(updated, world).Acts);
    }

    [Fact]
    public void AttemptLost_NoResultFor15MinutesAndNoTask_IsLost()
    {
        var state = UpdatePolicy.Started(Offered(), World(), V221, automatic: true);
        Assert.Equal(new UpdateAttempt(V220, V221, Noon), state.Attempt);
        Assert.False(UpdatePolicy.AttemptLost(state, World(Noon + 15 * Minute - TimeSpan.FromSeconds(1)), taskExists: false));
        Assert.True(UpdatePolicy.AttemptLost(state, World(Noon + 15 * Minute), taskExists: false));
        Assert.False(UpdatePolicy.AttemptLost(state, World(Noon + 59 * Minute), taskExists: true));
        Assert.True(UpdatePolicy.AttemptLost(state, World(Noon + 60 * Minute), taskExists: true));   // a task that cannot run
        Assert.False(UpdatePolicy.AttemptLost(Offered(), World(Noon.AddDays(1)), taskExists: false));
    }

    // ---- days of it

    /// <summary>
    /// The service's pass over the saved state, minute by minute, on a PC that is switched off and killed at random (between
    /// a save and what it was saved for too), whose clock is set back now and then and whose user goes back by hand; GitHub is
    /// down at times, downloads and installations fail. Requests are counted in real time.
    /// </summary>
    private sealed class Simulation(uint seed)
    {
        private uint _random = seed;
        private DateTimeOffset _real = Noon;
        private TimeSpan _clockBehind;
        private DateTimeOffset _startedAt = Noon;
        private UpdateState _saved = new() { Auto = true };
        private UpdateState _state = new() { Auto = true };
        private Version _running = V220;

        public List<DateTimeOffset> Requests { get; } = [];
        public List<Version> Runs { get; } = [];

        private bool Chance(int oneIn) => Next(oneIn) == 0;

        private int Next(int below)
        {
            unchecked { _random = (_random * 1664525u) + 1013904223u; }
            return (int)((_random >> 8) % (uint)below);
        }

        /// <summary>A new release every 5 days; every third is withdrawn after 2, the one before it is the latest again.</summary>
        private FeedAnswer Answer()
        {
            if (Chance(4)) return new FeedAnswer.NoAnswer("down");
            int n = (int)((_real - Noon).TotalDays / 5);
            if (n == 0) return new FeedAnswer.NoRelease();
            var at = Noon.AddDays(5 * n);
            if (n % 3 == 0 && _real - at > TimeSpan.FromDays(2)) (n, at) = (n - 1, at.AddDays(-5));
            return Found(new Version(2, 2, n), at);
        }

        private bool Killed()
        {
            if (!Chance(5)) return false;
            Restart(TimeSpan.FromMinutes(Next(20)));
            return true;
        }

        private void Restart(TimeSpan off)
        {
            _real += off;
            _startedAt = _real;
            _state = _saved;
        }

        private UpdateWorld Now(bool justAsked = false) => World(_real - _clockBehind) with { Uptime = _real - _startedAt, Running = _running, JustAsked = justAsked, Mains = Chance(3) ? Grid.Off : Grid.On };

        /// <summary>null = the service was killed on the way.</summary>
        private bool? Ask(UpdateStep step)
        {
            _saved = _state = UpdatePolicy.Asked(_state, Now().Now, step);
            if (Killed()) return null;
            Requests.Add(_real);
            var answer = Answer();
            _state = UpdatePolicy.Answered(_state, answer, Now().Now);
            if (Killed()) return null;
            _saved = _state;
            return answer is FeedAnswer.Found;
        }

        private void Pass()
        {
            _state = UpdatePolicy.Sane(_state, Now());
            if (UpdatePolicy.AttemptLost(_state, Now(), taskExists: false)) _saved = _state = UpdatePolicy.Ended(_state, "interrupted");
            bool? fresh = false;
            if (UpdatePolicy.CheckDue(_state, Now())) fresh = Ask(UpdateStep.None);
            if (fresh is null) return;
            var step = UpdatePolicy.Automatic(_state, Now(fresh.Value));
            if (step == UpdateStep.Ask)
            {
                fresh = Ask(step);
                if (fresh is null) return;
                step = UpdatePolicy.Automatic(_state, Now(fresh.Value));
            }
            if (step == UpdateStep.Install && !Chance(4)) Install(_state.Latest!.Version);   // else the download failed
        }

        private void Install(Version to)
        {
            _saved = _state = UpdatePolicy.Started(_state, Now(), to, automatic: true);
            if (Killed()) return;
            Runs.Add(to);
            if (Killed()) return;   // the result never came
            bool failed = Chance(3);
            _saved = _state = UpdatePolicy.Ended(_state, failed ? "health" : null);
            if (!failed) _running = to;
            Restart(Minute);
        }

        public Simulation Run(int days)
        {
            while (_real < Noon.AddDays(days))
            {
                _real += Minute;
                if (Chance(400)) Restart(TimeSpan.FromMinutes(Next(600)));
                if (Chance(5000)) _clockBehind += TimeSpan.FromMinutes(Next(60));
                if (Chance(5000)) _running = V220;   // the user went back by hand
                Pass();
            }
            return this;
        }
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    public void Passes_OverDaysOfRestarts_AskTwiceADayAndRunEachInstallerOnce(uint seed)
    {
        var s = new Simulation(seed).Run(days: 60);
        for (int i = 2; i < s.Requests.Count; i++)
            Assert.True(s.Requests[i] - s.Requests[i - 2] >= TimeSpan.FromHours(24), $"3 requests from {s.Requests[i - 2]:O} to {s.Requests[i]:O}");
        Assert.Equal(s.Runs.Distinct(), s.Runs);
        // and it does ask and install
        Assert.InRange(s.Requests.Count, 30, 120);
        Assert.InRange(s.Runs.Count, 3, 11);
    }
}
