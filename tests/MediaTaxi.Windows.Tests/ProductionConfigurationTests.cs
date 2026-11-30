using MediaTaxi.Configuration;
using MediaTaxi.Desktop;
using MediaTaxi.Security;

namespace MediaTaxi.Windows.Tests;

public sealed class ProductionConfigurationTests : IDisposable
{
    private readonly string root = Path.Combine(Path.GetTempPath(), "taxi-production-" + Guid.NewGuid().ToString("N"));
    private string Source => Path.Combine(root, "source", "media-taxi.ini");
    private string Target => Path.Combine(root, "data", "media-taxi.ini");
    private string Programs => Path.Combine(root, "programs");
    private readonly Store store = new();
    public ProductionConfigurationTests()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Source)!); Directory.CreateDirectory(Path.GetDirectoryName(Target)!);
        File.Copy(Path.Combine(AppContext.BaseDirectory, "media-taxi.example.ini"), Source);
        File.AppendAllText(Source, "\n; Keep operator comment\n[operator]\ncustom = keep me\n");
    }
    private string Id => new IniDocument(Source).DestinationIds.First();
    private string Key(string config) => WindowsCredentialStore.Target(config, Id);

    [Fact]
    public void ProductionDataHasNoOriginalProgramDependencyAndKeepsCommentsAndDestinationIdentity()
    {
        var before = File.ReadAllBytes(Source); var original = OptionsLoader.Load(Source);
        store.Write(Key(Source), new("abekas", "test-only-password"));
        var operation = new ProductionConfiguration(store); operation.Prepare(Source, Target, Programs);
        var moved = OptionsLoader.Load(Target);
        Assert.Equal(before, File.ReadAllBytes(Source));
        Assert.Equal(Path.Combine(Programs, "tools", "ffmpeg.exe"), moved.Media.FfmpegPath);
        Assert.Equal(Path.Combine(Programs, "tools", "ffprobe.exe"), moved.Media.FfprobePath);
        Assert.Equal(Path.Combine(root, "data", "runtime", "state"), moved.Folders.State);
        Assert.Equal(Path.Combine(root, "data", "runtime", "work"), moved.Folders.Work);
        Assert.Equal(Path.Combine(root, "data", "runtime", "logs"), moved.FileLog.Directory);
        Assert.Equal(original.Folders.Watch, moved.Folders.Watch);
        Assert.Equal(original.Destinations.Select(d => d.Id), moved.Destinations.Select(d => d.Id));
        Assert.Contains("; Keep operator comment", File.ReadAllText(Target)); Assert.Equal("keep me", new IniDocument(Target).Get("operator:custom"));
        Assert.NotNull(store.Read(Key(Source))); Assert.Equal("test-only-password", store.Read(Key(Target))!.Password);
        Assert.DoesNotContain("test-only-password", File.ReadAllText(Target));
        operation.Finish(Source, Target);
        Assert.Null(store.Read(Key(Source))); Assert.NotNull(store.Read(Key(Target)));
    }
    [Fact]
    public void ExistingProductionCredentialsAreNeverOverwritten()
    {
        store.Write(Key(Source), new("abekas", "old")); store.Write(Key(Target), new("abekas", "other"));
        Assert.Throws<IOException>(() => new ProductionConfiguration(store).Prepare(Source, Target, Programs));
        Assert.False(File.Exists(Target)); Assert.Equal("other", store.Read(Key(Target))!.Password); Assert.Equal("old", store.Read(Key(Source))!.Password);
    }
    [Fact]
    public void FailedProtectedWriteRollsBackOnlyNewCopies()
    {
        var document = new IniDocument(Source); var second = document.AddDestination(); document.Save();
        store.Write(Key(Source), new("abekas", "first")); store.Write(WindowsCredentialStore.Target(Source, second), new("abekas", "second"));
        store.FailOn = WindowsCredentialStore.Target(Target, second);
        Assert.Throws<IOException>(() => new ProductionConfiguration(store).Prepare(Source, Target, Programs));
        Assert.False(File.Exists(Target)); Assert.Null(store.Read(Key(Target))); Assert.NotNull(store.Read(Key(Source)));
    }
    [Fact]
    public void AbortRetainsOriginalSecretsAndFinishRequiresVerifiedCopy()
    {
        store.Write(Key(Source), new("abekas", "first"));
        var operation = new ProductionConfiguration(store); operation.Prepare(Source, Target, Programs);
        store.Write(Key(Target), new("abekas", "changed"));
        Assert.Throws<IOException>(() => operation.Finish(Source, Target)); Assert.NotNull(store.Read(Key(Source)));
        operation.Abort(Source, Target); Assert.Null(store.Read(Key(Target))); Assert.NotNull(store.Read(Key(Source)));
    }
    public void Dispose() => Directory.Delete(root, true);
    private sealed class Store : ICredentialStore
    {
        private readonly Dictionary<string, DestinationSecret> entries = new();
        public string? FailOn { get; set; }
        public DestinationSecret? Read(string target) => entries.GetValueOrDefault(target);
        public void Write(string target, DestinationSecret value) { if (target == FailOn) throw new IOException("Test protected write failure"); entries[target] = value; }
        public void Delete(string target) => entries.Remove(target);
    }
}
