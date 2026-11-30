using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using MediaTaxi.Configuration;

namespace MediaTaxi.Security;

public interface IDestinationAccess { void Ensure(DestinationOptions destination); Task EnsureAsync(DestinationOptions destination,CancellationToken ct=default); }
public sealed class DestinationAccess : IDestinationAccess
{
    private readonly Dictionary<string, DestinationSecret?> secrets = new();
    private readonly Dictionary<string, string> errors = new();
    private readonly ConcurrentDictionary<string, object> gates = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string,(Task Task,long Started)> attempts=new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> rejected=new(StringComparer.OrdinalIgnoreCase);
    private readonly Func<string, DestinationSecret, int> connect;
    public DestinationAccess(TaxiOptions options, ICredentialStore? store = null, Func<string, DestinationSecret, int>? connect = null)
    {
        store ??= new WindowsCredentialStore(); this.connect = connect ?? Connect;
        foreach (var d in options.Destinations.Where(d => d.UseCustomCredentials))
        {
            try
            {
                var secret = store.Read(WindowsCredentialStore.Target(options.ConfigPath,d.Id));
                if (secret is null || !secret.Username.Equals(d.Username,StringComparison.OrdinalIgnoreCase)) errors[d.Id] = "No matching saved password. Enter destination credentials in Settings, Save and Restart.";
                else secrets[d.Id] = secret;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { errors[d.Id] = "Protected destination credentials are unavailable to the service account. Save them using the same Windows account as the service."; }
        }
        foreach(var group in options.Destinations.Where(d=>d.UseCustomCredentials && secrets.ContainsKey(d.Id)).GroupBy(d=>Share(d.Path).Split('\\',StringSplitOptions.RemoveEmptyEntries)[0],StringComparer.OrdinalIgnoreCase))
        {
            var first=secrets[group.First().Id]!;
            if(group.Any(d=>secrets[d.Id]!.Password != first.Password)) foreach(var d in group) errors[d.Id]="Destinations on the same SMB server must use the same username and password.";
        }
    }
    public static string Share(string path)
    {
        var parts = path.Split('\\',StringSplitOptions.RemoveEmptyEntries);
        if (!path.StartsWith(@"\\",StringComparison.Ordinal) || parts.Length < 2) throw new InvalidDataException(@"Custom destination credentials require a UNC path such as \\server\share\folder.");
        return @"\\" + parts[0] + @"\" + parts[1];
    }
    public void Ensure(DestinationOptions destination) => EnsureAsync(destination).GetAwaiter().GetResult();
    public Task EnsureAsync(DestinationOptions destination,CancellationToken ct=default)
    {
        if (!destination.UseCustomCredentials) return Task.CompletedTask;
        if(errors.TryGetValue(destination.Id,out var error)) throw new IOException(error);
        var share=Share(destination.Path); var server=share.Split('\\',StringSplitOptions.RemoveEmptyEntries)[0];
            lock(attempts)
            {
                if(!attempts.TryGetValue(share,out var attempt) || !rejected.Contains(share) && attempt.Task.IsCompleted && Environment.TickCount64-attempt.Started>2000)
                {
                    var task=Task.Run(()=>
                    {
                        // A shared server lock prevents simultaneous WNet authentication races.
                        lock(gates.GetOrAdd(server,_=>new object()))
                        {
                            var result=connect(share,secrets[destination.Id]!);
                            // Bad credentials must not repeatedly hit the server and lock an account.
                            if(result is 5 or 86 or 1219 or 1326 or 1327 or 1328 or 1329 or 1330 or 1331 or 1385 or 1909) lock(attempts) rejected.Add(share);
                            if(result!=0) throw new IOException(result==1219 ? "SMB credential conflict: this service session already has a connection to that server using different credentials. Review destination credentials and restart the service; existing connections were not disconnected." : $"Destination authentication failed (Windows error {result}). Check the destination username, password and share permissions.");
                        }
                    });
                    attempts[share]=attempt=(task,Environment.TickCount64);
                }
                return attempt.Task.WaitAsync(ct);
            }
    }
    [StructLayout(LayoutKind.Sequential,CharSet=CharSet.Unicode)]
    private struct Resource { public uint Scope,Type,DisplayType,Usage; public string? Local,Remote,Comment,Provider; }
    [DllImport("mpr.dll",CharSet=CharSet.Unicode)]
    private static extern int WNetAddConnection2(ref Resource resource,string password,string username,uint flags);
    private static int Connect(string share,DestinationSecret secret)
    {
        if(!OperatingSystem.IsWindows()) throw new IOException("Destination authentication requires Windows.");
        var resource=new Resource {Type=1,Remote=share};
        return WNetAddConnection2(ref resource,secret.Password,secret.Username,4);
    }
}
