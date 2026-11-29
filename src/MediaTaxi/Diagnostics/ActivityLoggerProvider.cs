namespace MediaTaxi.Diagnostics;

/// <summary>Framework/unexpected errors remain visible even if diagnostic file logging is disabled.</summary>
public sealed class ActivityLoggerProvider(ActivityFeed feed) : ILoggerProvider
{
    public const int AlreadyReported = 6000;
    public ILogger CreateLogger(string categoryName) => new Sink(feed, categoryName);
    public void Dispose() { }
    private sealed class Sink(ActivityFeed feed, string category) : ILogger
    {
        private string? last;
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel level) => level >= LogLevel.Warning && level != LogLevel.None;
        public void Log<TState>(LogLevel level, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (!IsEnabled(level) || eventId.Id == AlreadyReported || category == "MediaTaxi.Inventory.InventoryService") return;
            var message = formatter(state, exception);
            if (Interlocked.Exchange(ref last, message) == message) return;
            feed.Publish(new(DateTimeOffset.UtcNow, level, category.Split('.').Last(), message, Detail: exception?.ToString(), Diagnostic: true));
        }
    }
}
