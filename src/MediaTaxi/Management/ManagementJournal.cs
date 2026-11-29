using MediaTaxi.Diagnostics;

namespace MediaTaxi.Management;

/// <summary>Maps service sequences to the GUI's own bounded journal, across reconnects and restarts.</summary>
public sealed class ManagementJournal(ActivityFeed target)
{
    public string? Instance { get; private set; }
    public long After { get; private set; }
    public ManagementRequest Request => new(Instance, After);
    public void Accept(ManagementSnapshot snapshot)
    {
        if (Instance != snapshot.Instance)
        {
            if (Instance is not null) target.Write("Service", "Connected to a new service instance.");
            Instance = snapshot.Instance; After = 0;
        }
        if (snapshot.FirstSequence > After + 1)
            target.Write("Service", "Earlier service activity has expired from the bounded live log. See log files for retained diagnostics.", Microsoft.Extensions.Logging.LogLevel.Warning);
        foreach (var item in snapshot.Events.Where(e => e.Sequence > After))
        { target.Publish(item); After = item.Sequence; }
        // An empty response must not skip unreceived events.
    }
}
