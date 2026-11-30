namespace BluettiWatcher.DtekWatcher;

internal sealed record DtekHouseResult(DtekStatus Status, DtekHouse? House, string Detail);
