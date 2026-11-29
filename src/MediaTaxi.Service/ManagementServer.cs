using System.IO.Pipes;
using System.Security.AccessControl;
using System.Security.Principal;
using MediaTaxi.Management;
using Microsoft.Extensions.Logging;

namespace MediaTaxi.Service;

internal static class ManagementServer
{
    public static async Task RunAsync(string name, Func<ManagementRequest, ManagementSnapshot> snapshot, ILogger logger, CancellationToken ct)
    {
        var security = CreateSecurity();
        while (!ct.IsCancellationRequested)
        {
            try
            {
                using var pipe = NamedPipeServerStreamAcl.Create(ServiceProtocol.PipeName(name), PipeDirection.InOut, 1,
                    PipeTransmissionMode.Byte, PipeOptions.Asynchronous, 65536, 65536, security);
                await pipe.WaitForConnectionAsync(ct);
                using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct); deadline.CancelAfter(TimeSpan.FromSeconds(5));
                var request = await ServiceProtocol.ReadAsync<ManagementRequest>(pipe, deadline.Token);
                await ServiceProtocol.WriteAsync(pipe, snapshot(request), deadline.Token);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { break; }
            catch (Exception ex) when (ex is IOException or OperationCanceledException or System.Text.Json.JsonException)
            { logger.LogDebug("Local management client disconnected: {Error}", ex.Message); }
        }
    }
    internal static PipeSecurity CreateSecurity()
    {
        var security = new PipeSecurity();
        security.SetAccessRuleProtection(true, false);
        security.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.NetworkSid, null), PipeAccessRights.FullControl, AccessControlType.Deny));
        foreach (var sid in new[] { WindowsIdentity.GetCurrent().User!, new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null), new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null) }.Distinct())
            security.AddAccessRule(new PipeAccessRule(sid, PipeAccessRights.FullControl, AccessControlType.Allow));
        return security;
    }
}
