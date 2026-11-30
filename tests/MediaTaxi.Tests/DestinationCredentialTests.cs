using MediaTaxi.Configuration;
using MediaTaxi.Security;

namespace MediaTaxi.Tests;

public sealed class DestinationCredentialTests
{
    [Fact]
    public void RemovingDestinationDeletesOnlyItsCredentialOnSuccessfulSaveAndRollsBackOnConflict()
    {
        using var fixture=new DesktopConfigFixture();var store=new Store();var doc=new IniDocument(fixture.Path);
        var removed=doc.AddDestination();doc.Save();
        var keepTarget=WindowsCredentialStore.Target(fixture.Path,"test");var removedTarget=WindowsCredentialStore.Target(fixture.Path,removed);
        store.Write(keepTarget,new("abekas","keep"));store.Write(removedTarget,new("abekas","remove"));
        var draft=new CredentialDraft(store);doc.RemoveDestination(removed);
        Assert.NotNull(store.Read(removedTarget)); // Removing a tab is still an unsaved draft.
        File.AppendAllText(fixture.Path,"\n; external change\n");
        Assert.Throws<IOException>(()=>draft.Save(doc));Assert.NotNull(store.Read(removedTarget));
        var reloaded=new IniDocument(fixture.Path);reloaded.RemoveDestination(removed);draft.Save(reloaded);
        Assert.Null(store.Read(removedTarget));Assert.Equal("keep",store.Read(keepTarget)!.Password);
    }
    [Fact]
    public void UncDestinationsAlwaysRequireCredentialsAndLocalTestFoldersDoNot()
    {
        using var fixture=new DesktopConfigFixture();var doc=new IniDocument(fixture.Path);
        Assert.False(doc.Validate().Destinations[0].UseCustomCredentials);
        doc.Set("destinations:test:path",@"\\TRIA\h\Video");doc.Set("destinations:test:username","abekas");
        doc.Set("destinations:test:use_custom_credentials","false");
        Assert.True(doc.Validate().Destinations[0].UseCustomCredentials);
    }
    private sealed class Store : ICredentialStore
    {
        public Dictionary<string,DestinationSecret> Items {get;}=new();
        public DestinationSecret? Read(string target)=>Items.GetValueOrDefault(target);
        public void Write(string target,DestinationSecret secret)=>Items[target]=secret;
        public void Delete(string target)=>Items.Remove(target);
    }
    private static TaxiOptions Options(string username="abekas")=>new() {ConfigPath=Path.GetFullPath("taxi-credential-test.ini"),Destinations=[new() {Id="tria",Path=@"\\TRIA\h\Video\TEST",Username=username}]};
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
        draft.Clear(); draft.Save(new IniDocument(fixture.Path)); Assert.Equal("unit-password",store.Read(target)!.Password);
    }
    [Fact]
    public void MissingPasswordsAndDifferentUsernamesDoNotFallBackToServiceCredentials()
    {
        var options=Options(); var store=new Store(); var access=new DestinationAccess(options,store,(_,_)=>throw new Exception("Must not connect"));
        Assert.Throws<IOException>(()=>access.Ensure(options.Destinations[0]));
        using var fixture=new DesktopConfigFixture(); var doc=new IniDocument(fixture.Path);
        doc.Set("destinations:test:path",@"\\TRIA\h\Video"); doc.Set("destinations:test:username","abekas");
        Assert.Throws<InvalidDataException>(()=>new CredentialDraft(store).Save(doc));
    }
}
