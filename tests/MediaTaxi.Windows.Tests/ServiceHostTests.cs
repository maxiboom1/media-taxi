using System.IO.Pipes;
using System.Security.AccessControl;
using System.Security.Principal;
using MediaTaxi.Management;
using MediaTaxi.Service;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace MediaTaxi.Windows.Tests;

public sealed class ServiceHostTests
{
    [Fact]
    public void PipeAclDeniesNetworkAndGrantsOnlySelectedIdentityAdministratorsAndSystem()
    {
        var security = ManagementServer.CreateSecurity(); Assert.True(security.AreAccessRulesProtected);
        var rules = security.GetAccessRules(true,false,typeof(SecurityIdentifier)).Cast<PipeAccessRule>().ToArray();
        Assert.Equal(4,rules.Length);
        Assert.Contains(rules,r=>r.AccessControlType==AccessControlType.Deny && ((SecurityIdentifier)r.IdentityReference).IsWellKnown(WellKnownSidType.NetworkSid));
        Assert.Contains(rules,r=>r.AccessControlType==AccessControlType.Allow && r.IdentityReference.Equals(WindowsIdentity.GetCurrent().User));
        Assert.DoesNotContain(rules,r=>((SecurityIdentifier)r.IdentityReference).IsWellKnown(WellKnownSidType.WorldSid));
    }
    [Fact]
    public async Task InvalidConfigurationKeepsManagementAvailableAndTruncatedClientCannotStopIt()
    {
        using var fixture = new Fixture(); File.WriteAllText(fixture.Config,"[broken]\nvalue=bad\n");
        using var host = fixture.Build(); await host.StartAsync();
        var snapshot = await fixture.UntilAsync(s=>s.State=="Faulted");
        Assert.NotNull(snapshot.Error); Assert.Null(snapshot.System); Assert.Null(snapshot.ConfigurationHash);
        using (var client = new NamedPipeClientStream(".",ServiceProtocol.PipeName(fixture.Name),PipeDirection.InOut,PipeOptions.Asynchronous))
        { using var deadline = new CancellationTokenSource(3000); await client.ConnectAsync(deadline.Token); await client.WriteAsync(new byte[]{5,0},deadline.Token); }
        Assert.Equal("Faulted",(await fixture.UntilAsync(s=>s.State=="Faulted")).State);
        await host.StopAsync();
    }
    [Fact]
    public async Task SupervisorPublishesConfigurationAndEarlierActivityThenGracefullyReleasesStateAndCache()
    {
        using var fixture = new Fixture(); using var host = fixture.Build(); await host.StartAsync();
        var snapshot = await fixture.UntilAsync(s=>s.State=="Running" && s.Events.Count>0);
        Assert.Equal(fixture.Config,snapshot.ConfigPath); Assert.NotNull(snapshot.ConfigurationHash); Assert.NotNull(snapshot.System);
        Assert.Contains(snapshot.Events,e=>e.Component=="Service"); Assert.Contains(snapshot.Events,e=>e.Component=="Workers");
        Assert.Contains(snapshot.Options!.Destinations,d=>d.Host=="127.0.0.1");
        await host.StopAsync();
        using var state = new FileStream(Path.Combine(fixture.Root,"state/instance.lock"),FileMode.Open,FileAccess.ReadWrite,FileShare.None);
        using var cache = new FileStream(Path.Combine(fixture.Root,"work/cache.lock"),FileMode.Open,FileAccess.ReadWrite,FileShare.None);
    }
    private sealed class Fixture : IDisposable
    {
        public string Root { get; } = Path.Combine(Path.GetTempPath(),"taxi-service-"+Guid.NewGuid().ToString("N"));
        public string Config => Path.Combine(Root,"media-taxi.ini");
        public string Name { get; } = "MediaTaxi.Test."+Guid.NewGuid().ToString("N");
        public Fixture()
        {
            Directory.CreateDirectory(Root);
            foreach(var folder in new[]{"watch","finished","failed","proxy","work","state","destination"}) Directory.CreateDirectory(Path.Combine(Root,folder));
            File.WriteAllText(Config,"[folders]\nwatch=watch\nfinished=finished\nfailed=failed\nproxy=proxy\nwork=work\nstate=state\n[web]\nlisten=http://127.0.0.1:0\n[destinations:local]\nname=Local test\npath=destination\nhost=127.0.0.1\nport=1\n");
        }
        public IHost Build() => new HostBuilder().ConfigureServices(services=>
        { services.AddLogging(); services.AddSingleton(new ServiceSettings(Config,Name)); services.AddHostedService<ServiceSupervisor>(); }).Build();
        public async Task<ManagementSnapshot> UntilAsync(Func<ManagementSnapshot,bool> condition)
        {
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            while(true)
            {
                var snapshot = await ServiceProtocol.QueryAsync(new(),deadline.Token,Name);
                if(condition(snapshot)) return snapshot;
                await Task.Delay(20,deadline.Token);
            }
        }
        public void Dispose() => Directory.Delete(Root,true);
    }
}
