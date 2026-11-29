using System.IO.Pipes;
using System.Security.Cryptography;
using System.Text;

namespace MediaTaxi.Desktop;

/// <summary>Repeated launches restore the tray window, without constructing a second runtime.</summary>
internal sealed class SingleInstance : IDisposable
{
    private readonly Mutex mutex;
    private readonly string name;
    private readonly CancellationTokenSource lifetime = new();
    public bool Owner { get; }
    public SingleInstance(string configPath)
    {
        var hash = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(Path.GetFullPath(configPath).ToUpperInvariant())))[..24];
        name = "MediaTaxi.UI." + System.Diagnostics.Process.GetCurrentProcess().SessionId + "." + hash;
        mutex = new Mutex(true, "Local\\" + name, out var created); Owner = created;
        if (!Owner)
        {
            try { using var pipe = new NamedPipeClientStream(".", name, PipeDirection.Out, PipeOptions.CurrentUserOnly); pipe.Connect(2000); pipe.WriteByte(1); }
            catch (Exception ex) when (ex is IOException or TimeoutException) { MessageBox.Show("Media Taxi is already starting/running. Open it through the tray icon.", "Media Taxi"); }
        }
    }
    public void Listen(Action show, Func<Task<bool>> prepareUpdate) => _ = Task.Run(async () =>
    {
        while (!lifetime.IsCancellationRequested)
        {
            try
            {
                await using var pipe = new NamedPipeServerStream(name, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                await pipe.WaitForConnectionAsync(lifetime.Token);
                using var deadline = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token); deadline.CancelAfter(TimeSpan.FromSeconds(5));
                var command = new byte[1];
                if (await pipe.ReadAsync(command, deadline.Token) == 1)
                {
                    if (command[0] == 1) show();
                    else if (command[0] == 2) { var ready = await prepareUpdate(); await pipe.WriteAsync(new byte[] { ready ? (byte)1 : (byte)0 }, lifetime.Token); }
                }
            }
            catch (OperationCanceledException) { if (lifetime.IsCancellationRequested) break; }
            catch (IOException) { try { await Task.Delay(200, lifetime.Token); } catch (OperationCanceledException) { break; } }
        }
    });
    public void Dispose() { lifetime.Cancel(); if (Owner) mutex.ReleaseMutex(); mutex.Dispose(); }
}
