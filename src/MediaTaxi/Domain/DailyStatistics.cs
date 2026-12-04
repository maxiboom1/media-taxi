namespace MediaTaxi.Domain;

public sealed record StatisticEvent(string Key, string Kind, string Mode, DateTimeOffset At);
public sealed record DailyStatisticsSnapshot(string TimeZone, DateTimeOffset TrackingStartedUtc,
    DateTimeOffset GeneratedUtc, IReadOnlyList<DailyStatisticsDay> Days);
public sealed record DailyStatisticsDay(DateOnly Date, string Coverage, int? Native, int? Transcoded,
    int? Proxies, int? Copies, int? Errors)
{
    public int? Total => Native + Transcoded + Proxies + Copies + Errors;
}
public sealed record WorkerLoad(int Active, int Configured, int Waiting);
