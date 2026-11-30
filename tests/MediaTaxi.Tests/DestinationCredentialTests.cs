using MediaTaxi.Configuration;
using MediaTaxi.Security;

namespace MediaTaxi.Tests;

public sealed class DestinationCredentialTests
{
    private sealed class Store : ICredentialStore
    {
        public Dictionary<string,DestinationSecret> Items {get;}=new();
        public DestinationSecret? Read(string target)=>Items.GetValueOrDefault(target);
        public void Write(string target,DestinationSecret secret)=>Items[target]=secret;
        public void Delete(string target)=>Items.Remove(target);
    }
    private static TaxiOptions Options(string username="abekas")=>new() {ConfigPath=Path.GetFullPath("taxi-credential-test.ini"),Destinations=[new() {Id="tria",Path=@"\\TRIA\h\Video\TEST",UseCustomCredentials=true,Username=username}]};
    [Theory]
    [InlineData("abekas")]
    [InlineData(@"TRIA\abekas")]
    public async Task CustomCredentialsAreUsedWithoutRewritingUsernamesAndSnapshotUntilRestart(string username)
    {
        var options=Options(username); var store=new Store(); var target=WindowsCredentialStore.Target(options.ConfigPath,"tria");
        store.Write(target,new(username,"test-only-secret")); string? observed=null;
        var access=new DestinationAccess(options,store,(share,secret)=>{Assert.Equal(@"\\TRIA\h",share); observed=secret.Password; Assert.Equal(username,secret.Username); return 0;});
        store.Write(target,new(username,"replacement"));
        await access.EnsureAsync(options.Destinations[0]); Assert.Equal("test-only-secret",observed);
        var json=System.Text.Json.JsonSerializer.Serialize(options)+System.Text.Json.JsonSerializer.Serialize(store.Read(target));
        Assert.DoesNotContain("replacement",json); Assert.DoesNotContain("replacement",store.Read(target)!.ToString());
    }
    [Fact]
    public async Task AuthenticationConflictIsActionableAndCancelledWaitersDoNotMultiplyConnections()
    {
        var options=Options(); var store=new Store(); store.Write(WindowsCredentialStore.Target(options.ConfigPath,"tria"),new("abekas","secret"));
        var release=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously); var entered=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously); var calls=0;
        var access=new DestinationAccess(options,store,(_,_)=>{Interlocked.Increment(ref calls); entered.TrySetResult(); release.Task.GetAwaiter().GetResult();return 1219;});
        using var cancel=new CancellationTokenSource();
        var first=access.EnsureAsync(options.Destinations[0],cancel.Token); await entered.Task.WaitAsync(TimeSpan.FromSeconds(2)); cancel.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(()=>first);
        var second=access.EnsureAsync(options.Destinations[0]); release.TrySetResult();
        var error=await Assert.ThrowsAsync<IOException>(()=>second); Assert.Contains("credential conflict",error.Message);Assert.DoesNotContain("secret",error.Message);Assert.Equal(1,calls);
        await Task.Delay(2100); await Assert.ThrowsAsync<IOException>(()=>access.EnsureAsync(options.Destinations[0])); Assert.Equal(1,calls);
    }
    [Fact]
    public void PasswordSaveIsTransactionalAndNeverWritesPasswordIntoIni()
    {
        using var fixture=new DesktopConfigFixture(); var store=new Store(); var doc=new IniDocument(fixture.Path); var draft=new CredentialDraft(store);
        var target=WindowsCredentialStore.Target(fixture.Path,"test");
        doc.Set("destinations:test:username","abekas"); doc.Set("destinations:test:credential_revision","changed"); draft.Set("test","unit-password"); draft.Save(doc);
        Assert.DoesNotContain("unit-password",File.ReadAllText(fixture.Path)); Assert.Equal("unit-password",store.Read(target)!.Password);
        var conflict=new IniDocument(fixture.Path); draft.Set("test","new-password"); File.AppendAllText(fixture.Path,"\n; external edit\n");
        Assert.Throws<IOException>(()=>draft.Save(conflict)); Assert.Equal("unit-password",store.Read(target)!.Password);
        var reload=new IniDocument(fixture.Path); draft.Set("test",null); draft.Save(reload); Assert.Null(store.Read(target));
    }
    [Fact]
    public void MissingPasswordsAndDifferentUsernamesDoNotFallBackToServiceCredentials()
    {
        var options=Options(); var store=new Store(); var access=new DestinationAccess(options,store,(_,_)=>throw new Exception("Must not connect"));
        Assert.Throws<IOException>(()=>access.Ensure(options.Destinations[0]));
        using var fixture=new DesktopConfigFixture(); var doc=new IniDocument(fixture.Path);
        doc.Set("destinations:test:path",@"\\TRIA\h\Video"); doc.Set("destinations:test:use_custom_credentials","true"); doc.Set("destinations:test:username","abekas");
        Assert.Throws<InvalidDataException>(()=>new CredentialDraft(store).Save(doc));
    }
}
