using System.Text.Json;

namespace BluettiWatcher.Tests;

/// <summary>The planned outages on the battery chart: a striped amber band per interval, clipped to the chart's range, named in the legend.</summary>
public sealed class PagePlannedOutageTests
{
    [Fact]
    public void Chart_draws_planned_bands_and_the_legend_names_them()
    {
        string page = PageI18nTests.Page().Replace("\r\n", "\n", StringComparison.Ordinal);
        string script = $$"""
            const src = {{JsonSerializer.Serialize(PageI18nTests.FunctionText(page, "plannedBands"))}};
            const bands = new Function(src + '; return plannedBands;')();
            const H = 3600000, t0 = Date.UTC(2026, 10, 27, 0), t1 = t0 + 24 * H, x = (t) => 44 + 1000 * (t - t0) / (t1 - t0);
            const iso = (ms) => new Date(ms).toISOString();
            const planned = [
              { start: iso(t0 - 5 * H), end: iso(t0 - 2 * H), queues: ['GPV1.1'] },   // before the range: no band
              { start: iso(t0 - 1 * H), end: iso(t0 + 3 * H), queues: ['GPV1.1'] },   // crosses the start: clipped to it
              { start: iso(t0 + 6 * H), end: iso(t0 + 9 * H), queues: ['GPV1.1'] },   // inside
              { start: iso(t1 - 2 * H), end: iso(t1 + 4 * H), queues: ['GPV1.1'] },   // crosses the end: clipped to it
              { start: iso(t1 + 1 * H), end: iso(t1 + 2 * H), queues: ['GPV1.1'] } ]; // after the range: no band
            console.log(JSON.stringify({ svg: bands(planned, t0, t1, x, 14, 258), none: bands(null, t0, t1, x, 14, 258), empty: bands([], t0, t1, x, 14, 258) }));
            """;
        var r = JsonElement.Parse(PageI18nTests.RunScript(script));
        Assert.Equal(
            "<rect x=\"44.0\" y=\"14\" width=\"125.0\" height=\"258\" fill=\"url(#planned)\"/>"
            + "<rect x=\"294.0\" y=\"14\" width=\"125.0\" height=\"258\" fill=\"url(#planned)\"/>"
            + "<rect x=\"960.7\" y=\"14\" width=\"83.3\" height=\"258\" fill=\"url(#planned)\"/>",
            r.GetProperty("svg").GetString());
        Assert.Equal("", r.GetProperty("none").GetString());
        Assert.Equal("", r.GetProperty("empty").GetString());
        // the chart draws them from /api/now under its own striped amber pattern, and the legend item shows only with a band
        Assert.Contains("plannedBands((D.dtekWatcher || {}).planned, t0, t1, x, T, H - T - B)", page, StringComparison.Ordinal);
        Assert.Contains("<pattern id=\"planned\"", page, StringComparison.Ordinal);
        Assert.Contains("$('legendPlannedItem').hidden = !planned;", page, StringComparison.Ordinal);
        Assert.Contains("<span id=\"legendPlannedItem\" hidden><b", page, StringComparison.Ordinal);
        Assert.Contains("<span data-i18n=\"legendPlanned\"></span></span>", page, StringComparison.Ordinal);
        var (en, uk) = PageI18nTests.Dictionaries(page);
        Assert.True(en.Contains("legendPlanned") && uk.Contains("legendPlanned"));
    }
}
