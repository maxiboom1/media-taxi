using MediaTaxi.Domain;

namespace MediaTaxi.Engine;

public sealed partial class JobEngine
{
    private readonly Dictionary<string, int> waitingWorkers = new() { ["native"] = 0, ["normalize"] = 0, ["copy"] = 0 };
    private bool ProxyWaiting(JobRecord job) => job.Managed && !job.IsDuplicate && !job.Retiring && job.AbsentScans == 0 &&
        job.Archived && job.DeliveryCompleted && !job.TerminalFailure && job.ProxyStatus is not (ProxyState.Ready or ProxyState.Failed) && !proxyRunning.ContainsKey(job.Id);
    private IReadOnlyDictionary<string, WorkerLoad> WorkerLoads() => new Dictionary<string, WorkerLoad>
    {
        ["native"] = new(activeWorkers["native"], options.Workers.Native, waitingWorkers["native"]),
        ["normalize"] = new(activeWorkers["normalize"], options.Workers.Normalize, waitingWorkers["normalize"]),
        ["proxy"] = new(activeWorkers["proxy"], options.Workers.Proxy, jobs.Values.Count(ProxyWaiting)),
        ["copy"] = new(activeWorkers["copy"], options.Workers.Copy, waitingWorkers["copy"])
    };
    private WorkerWait RegisterWorkerWait(string name)
    {
        lock (gate) { waitingWorkers[name]++; Changed(); }
        return new(() => { lock (gate) { waitingWorkers[name]--; Changed(); } });
    }
    private sealed class WorkerWait(Action release) : IDisposable
    {
        private Action? remaining = release;
        public void Dispose() => Interlocked.Exchange(ref remaining, null)?.Invoke();
    }
    private async Task<IAsyncDisposable> AcquireAsync(SemaphoreSlim semaphore, string name, CancellationToken ct, WorkerWait? registered = null)
    {
        using var waiting = registered ?? RegisterWorkerWait(name);
        await semaphore.WaitAsync(ct);
        lock (gate) { waiting.Dispose(); activeWorkers[name]++; Changed(); }
        return new Slot(() => { lock (gate) { activeWorkers[name]--; semaphore.Release(); Changed(); } });
    }
    private sealed class Slot(Action release) : IAsyncDisposable
    { public ValueTask DisposeAsync() { release(); return ValueTask.CompletedTask; } }
}
