using System.Text.Json.Nodes;
using BluettiWatcher.DtekWatcher;
using static BluettiWatcher.Tests.DtekWatcher.Dx;

namespace BluettiWatcher.Tests.DtekWatcher;

/// <summary>design.md §11 rule 34, no store and no source: what of an answer is an announcement, and what the view makes of it.</summary>
public sealed class DtekWatcherAnnouncementTests
{
    private const string Announced = "За наказом НЕК Укренерго введені екстрені відключення електроенергії.\nГрафіки відключень при цьому не діють.";

    [Theory]
    [InlineData(Announced, true)]
    [InlineData("УВАГА! ЕКСТРЕНІ ВІДКЛЮЧЕННЯ. Графіки НЕ ДІЮТЬ", true)]
    [InlineData("Екстрені відключення. Плановий графік не діє.", true)]
    [InlineData("Екстрені відключення скасовано, діють графіки погодинних відключень.", false)]
    [InlineData("Екстрені відключення скасовано. Графіки відключень не діють, обмежень немає.", false)]
    [InlineData("Графіки скасовано, введені екстрені відключення, графіки не діють.", true)]
    [InlineData("За наказом НЕК Укренерго 27.12 діють стабілізаційні відключення електроенергії.", false)]
    [InlineData("Ми проводимо технічні роботи, деякі сервіси тимчасово недоступні та не діють", false)]
    [InlineData(null, false)]
    public void ParseDataset_AttentionText_TellsAnEmergencyOnlyWhenTheSchedulesAreNotInForce(string? text, bool? emergency)
    {
        var root = JsonNode.Parse(Fixture("dataset.json"))!.AsObject();
        root["attention"] = text is null ? null : new JsonObject { ["text"] = text };
        var r = DtekParser.ParseDataset(root.ToJsonString(), null);
        Assert.Equal((DtekStatus.Ok, emergency), (r.Status, r.Emergency));
    }

    // The collector's own reading of the notices, where it gives one: it wins over the text; null = it cannot tell.
    [Theory]
    [InlineData("true", "Планові роботи", true)]
    [InlineData("false", Announced, false)]
    [InlineData("null", "Повідомлено про аварію або масові відключення. Графік може не діяти.", null)]
    [InlineData("null", Announced, null)]
    [InlineData("\"yes\"", Announced, true)]   // no reading of a known shape: the text decides
    public void ParseDataset_MetaEmergency_WinsOverTheText(string flag, string text, bool? emergency)
    {
        var root = JsonNode.Parse(Fixture("dataset.json"))!.AsObject();
        root["attention"] = new JsonObject { ["text"] = text };
        root["meta"] = new JsonObject { ["emergency"] = JsonNode.Parse(flag) };
        var r = DtekParser.ParseDataset(root.ToJsonString(), null);
        Assert.Equal((DtekStatus.Ok, emergency), (r.Status, r.Emergency));
    }

    [Theory]
    [InlineData("[]")]
    [InlineData("\"екстрені відключення не діють\"")]
    [InlineData("{\"text\":5}")]
    [InlineData("{\"text\":\"\\ud800 екстрені відключення не діють\"}")]
    public void ParseDataset_AttentionOfAnotherShape_KeepsTheSchedule(string attention)
    {
        var root = JsonNode.Parse(Fixture("dataset.json"))!.AsObject();
        root.Remove("attention");
        var r = DtekParser.ParseDataset("{\"attention\":" + attention + "," + root.ToJsonString()[1..], null);
        Assert.Equal((DtekStatus.Ok, false), (r.Status, r.Emergency));
        Assert.NotNull(r.Schedule);
    }

    // During emergency outages the collector can publish the announcement with no day of a schedule.
    [Fact]
    public void ParseDataset_NoDays_StillTellsTheAnnouncement()
    {
        var root = JsonNode.Parse(Fixture("dataset.json"))!.AsObject();
        root["fact"]!["data"] = new JsonArray();
        root["attention"] = new JsonObject { ["text"] = Announced };
        root["lastUpdated"] = "2026-10-07T09:25:00Z";
        var r = DtekParser.ParseDataset(root.ToJsonString(), null);
        Assert.Equal((DtekStatus.Format, true, At("2026-10-07 12:25")), (r.Status, r.Emergency, r.AnnouncedAt));
    }

    /// <summary>A cut that outlived A's window of 17:00-21:00.</summary>
    private static DtekView Late(bool? emergency) => DtekOutlook.Compute(Config("A", House), new DtekSnapshot
    {
        Schedule = TwoDays(), DatasetCheckedAt = At("2026-10-07 21:30"), Emergency = emergency, EmergencyAt = At("2026-10-07 18:25"),
        OpenCut = new DtekOpenCut { Start = At("2026-10-07 17:05"), StartKnown = true, Held = TwoDays() },
    }, true, 5, new ManualClock(At("2026-10-07 21:40")), Kyiv);

    [Fact]
    public void Compute_CutPastItsWindowInAnEmergency_IsNotOverdue()
    {
        Assert.Equal((true, 40), (Late(false).Overdue, Late(false).OverdueMin));
        Assert.Equal((false, null), (Late(true).Overdue, Late(true).OverdueMin));
    }

    // Two days after the announcement was collected: it stands only while the collector goes on confirming the dataset.
    [Theory]
    [InlineData("2026-10-08 11:00", true)]
    [InlineData("2026-10-06 11:00", false)]
    public void Compute_AnOldAnnouncement_StandsWhileItsDatasetIsConfirmed(string checkedAt, bool emergency)
    {
        var snap = new DtekSnapshot { Schedule = TwoDays(), DatasetCheckedAt = At(checkedAt), Emergency = true, EmergencyAt = At("2026-10-06 11:00") };
        Assert.Equal(emergency, DtekOutlook.Compute(Config("A", House), snap, false, null, new ManualClock(At("2026-10-08 12:00")), Kyiv).Emergency);
    }

    [Theory]
    [InlineData(DtekConfig.DefaultDatasetUrl, DtekConfig.DefaultHost, "https://www.dtek-krem.com.ua/ua/shutdowns")]
    [InlineData("https://raw.githubusercontent.com/uapowerguardkit/outage-data-ua/main/data/odesa.json", "www.dtek-oem.com.ua", "https://www.dtek-oem.com.ua/ua/shutdowns")]
    [InlineData("https://raw.githubusercontent.com/uapowerguardkit/outage-data-ua/main/data/volyn.json", DtekConfig.DefaultHost, "")]   // another region, its site not named
    public void View_SiteUrl_IsTheDistributorsPageWhenItIsKnown(string dataset, string host, string page)
    {
        var c = Config(queues: House);
        (c.DatasetUrl, c.Host) = (dataset, host);
        Assert.Equal(page, DtekOutlook.Compute(c, new DtekSnapshot(), false, null, new ManualClock(At("2026-10-07 12:00")), Kyiv).SiteUrl);
    }
}
