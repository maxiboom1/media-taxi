using MediaTaxi.Configuration;

namespace MediaTaxi.Tests;

public sealed class DesktopConfigurationTests
{
    [Fact]
    public void OperatorFieldsExposeOnlyTheRequestedSettingsAndBindToOriginalIniKeys()
    {
        var catalog = SettingsCatalog.Read(File.ReadAllText(System.IO.Path.Combine(AppContext.BaseDirectory, "media-taxi.example.ini")));
        Assert.Equal(new[] { "Folders", "Workers", "Proxy", "Web", "UI", "Logging", "Destinations" }, OperatorSettings.Categories);
        var visible = OperatorSettings.Categories.SelectMany(category => OperatorSettings.Fields(category, catalog)).ToArray();
        Assert.DoesNotContain(visible, f => f.FullKey is "folders:work" or "folders:state" or "web:time_zone" or "logging:directory" || f.Section is "timing" or "cache");
        Assert.All(visible, f => Assert.True(char.IsUpper(f.Label[0])));
        var workers = OperatorSettings.Fields("Workers", catalog);
        Assert.Equal("Transcode workers", workers.Single(f => f.FullKey == "workers:normalize").Label);
        Assert.Contains(workers, f => f.FullKey == "media:allow_normalization" && f.Boolean);
        Assert.Contains(workers, f => f.FullKey == "media:threads" && f.Help.Contains("not a total CPU limit"));
        Assert.Equal(new[] { "logging:file_enabled", "logging:level", "logging:max_files", "logging:max_mib" }, OperatorSettings.Fields("Logging", catalog).Select(f => f.FullKey));
        Assert.Contains(OperatorSettings.Fields("Folders", catalog), f => f.FullKey == "folders:duplicates" && f.Label == "Duplicates folder");
    }
    [Fact]
    public void EmptyDuplicatesSettingUsesTheActualWatchInServiceAndGui()
    {
        using var fixture = new DesktopConfigFixture(); var document = new IniDocument(fixture.Path);
        document.Set("folders:watch", "actual-watch"); document.Set("folders:duplicates", ""); document.Save();
        var field = SettingsCatalog.Read(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "media-taxi.example.ini"))).Single(f=>f.FullKey=="folders:duplicates");
        var expected = Path.Combine(fixture.Root, "actual-watch", "Duplicates");
        Assert.Equal(expected, OptionsLoader.Load(fixture.Path).Folders.Duplicates);
        Assert.Equal(expected, OperatorSettings.Value(document, field));
        document.Set("folders:duplicates", "separate-duplicates");
        Assert.Equal(Path.Combine(fixture.Root,"separate-duplicates"), document.Save().Folders.Duplicates);
        Assert.Equal("separate-duplicates", OperatorSettings.Value(document, field));
    }
    [Fact]
    public void GuiEditsPreserveHiddenValuesAndDestinationIdentities()
    {
        using var fixture = new DesktopConfigFixture();
        var document = new IniDocument(fixture.Path); document.Set("cache:max_gib", "77"); document.Set("media:timeout_seconds", "99");
        document.Set("web:time_zone", "UTC"); document.Set("logging:directory", "private-logs"); document.Set("timing:stability_seconds", "17"); document.Save();
        var ids = document.DestinationIds.ToArray();
        document.Set("workers:normalize", "2"); document.Set("media:allow_normalization", "true"); document.Set("media:threads", "4");
        var saved = document.Save(); var reloaded = new IniDocument(fixture.Path);
        Assert.Equal(ids, reloaded.DestinationIds); Assert.Equal(77, saved.Cache.MaxGiB); Assert.Equal(99, saved.Media.TimeoutSeconds);
        Assert.Equal("UTC", saved.Web.TimeZone); Assert.Equal("private-logs", reloaded.Get("logging:directory")); Assert.Equal(17, saved.Timing.StabilitySeconds);
        Assert.Equal(2, saved.Workers.Normalize); Assert.True(saved.Media.AllowNormalization); Assert.Equal(4, saved.Media.Threads);
    }
    [Fact]
    public void AddedDestinationIdsAreAutomaticStableAndLimitedIncludingDisabledTabs()
    {
        using var fixture = new DesktopConfigFixture(); var document = new IniDocument(fixture.Path);
        var original = Assert.Single(document.DestinationIds); var added = new List<string>();
        for (var i = 0; i < 3; i++) added.Add(document.AddDestination());
        Assert.Equal(4, document.DestinationIds.Count()); Assert.All(added, id => Assert.Equal("false", document.Get("destinations:" + id + ":enabled")));
        Assert.Throws<InvalidOperationException>(() => document.AddDestination());
        document.Set("destinations:" + added[0] + ":name", "Studio A"); document.Save();
        Assert.Equal(new[] { original }.Concat(added), new IniDocument(fixture.Path).DestinationIds);
        document.RemoveDestination(added[1]); var replacement = document.AddDestination(); Assert.DoesNotContain(replacement, added);
        document.Set("destinations:extra:enabled", "false"); Assert.Throws<InvalidDataException>(() => document.Save());
    }
    [Fact]
    public void InternalFolderDefaultsResolveBesideTheIni()
    {
        using var fixture = new DesktopConfigFixture();
        var text = string.Join('\n', File.ReadAllLines(fixture.Path).Where(line => !line.TrimStart().StartsWith("work =") && !line.TrimStart().StartsWith("state =")));
        var options = OptionsLoader.LoadText(text, fixture.Path);
        Assert.Equal(System.IO.Path.Combine(fixture.Root, "runtime", "work"), options.Folders.Work);
        Assert.Equal(System.IO.Path.Combine(fixture.Root, "runtime", "state"), options.Folders.State);
    }
    [Fact]
    public void SavingDraftPreservesCommentsUnknownKeysDisabledDestinationsAndRelativePaths()
    {
        using var fixture = new DesktopConfigFixture();
        File.AppendAllText(fixture.Path, "\n; operator note\n[custom]\nkeep = untouched\n[destinations:spare]\nenabled = false\nname = Spare\n");
        var document = new IniDocument(fixture.Path); document.Set("workers:native", "2"); document.Set("folders:state", "relative-state");
        var options = document.Save(); var text = File.ReadAllText(fixture.Path);
        Assert.Contains("; operator note", text); Assert.Contains("keep = untouched", text); Assert.Contains("state = relative-state", text);
        Assert.Contains("spare", document.DestinationIds); Assert.Single(options.Destinations); Assert.Equal("false", document.Get("destinations:spare:enabled"));
        document.RemoveDestination("spare"); Assert.DoesNotContain("spare", document.DestinationIds);
        document.Set("destinations:spare:enabled", "false"); Assert.Contains("spare", document.DestinationIds);
        Assert.Equal(System.IO.Path.Combine(fixture.Root, "relative-state"), options.Folders.State); Assert.Equal(2, options.Workers.Native); Assert.False(document.IsDirty);
    }
    [Fact]
    public void ValidationAndExternalEditFailuresNeverOverwriteTheIni()
    {
        using var fixture = new DesktopConfigFixture(); var original = File.ReadAllText(fixture.Path);
        var invalid = new IniDocument(fixture.Path); invalid.Set("proxy:width", "641"); Assert.Throws<InvalidDataException>(() => invalid.Save()); Assert.Equal(original, File.ReadAllText(fixture.Path));
        var edited = new IniDocument(fixture.Path); edited.Set("workers:native", "3"); File.AppendAllText(fixture.Path, "\n; external edit\n");
        Assert.Throws<IOException>(() => edited.Save()); Assert.EndsWith("; external edit\n", File.ReadAllText(fixture.Path)); Assert.True(edited.IsDirty);
    }
    [Fact]
    public void AWriteFailureRetainsOriginalAndRemovesOnlyItsOwnTemporaryFile()
    {
        using var fixture = new DesktopConfigFixture(); var original = File.ReadAllText(fixture.Path);
        var document = new IniDocument(fixture.Path); document.Set("workers:native", "3");
        using (var locked = new FileStream(fixture.Path, FileMode.Open, FileAccess.Read, FileShare.Read)) Assert.ThrowsAny<IOException>(() => document.Save());
        Assert.Equal(original, File.ReadAllText(fixture.Path)); Assert.Empty(Directory.GetFiles(fixture.Root, "*.tmp"));
    }
    [Fact]
    public void CatalogCoversEveryTemplateSettingAndDestinationFields()
    {
        var template = File.ReadAllText(System.IO.Path.Combine(AppContext.BaseDirectory, "media-taxi.example.ini"));
        var fields = SettingsCatalog.Read(template); Assert.True(fields.Count > 50);
        Assert.Equal(fields.Count, fields.Select(f => f.FullKey).Distinct(StringComparer.OrdinalIgnoreCase).Count());
        Assert.Equal(10, fields.Select(f => f.Section.Split(':')[0]).Distinct().Count());
        foreach (var field in SettingsCatalog.Destination("spare")) Assert.Contains(fields, f => f.Section.StartsWith("destinations:", StringComparison.Ordinal) && f.Key == field.Key);
    }
    [Fact]
    public void AnimationSettingsSaveReloadAndRetainApprovedDefaultsWhenAbsent()
    {
        using var fixture = new DesktopConfigFixture();
        var document = new IniDocument(fixture.Path);
        var ui = OptionsLoader.Load(fixture.Path).Ui;
        Assert.True(ui.AnimationEnabled); Assert.Equal(4, ui.DurationSeconds); Assert.Equal(20, ui.IntervalSeconds);
        Assert.Equal(48, ui.TailLengthPx); Assert.Equal(1, ui.StartIntensity); Assert.Equal(25, ui.EndIntensity);
        document.Set("ui:animation_enabled", "false"); document.Set("ui:duration_seconds", "6.5"); document.Set("ui:interval_seconds", "32");
        document.Set("ui:tail_length_px", "80"); document.Set("ui:start_intensity", "2.5"); document.Set("ui:end_intensity", "18");
        document.Save(); ui = OptionsLoader.Load(fixture.Path).Ui;
        Assert.False(ui.AnimationEnabled); Assert.Equal(6.5, ui.DurationSeconds); Assert.Equal(32, ui.IntervalSeconds);
        Assert.Equal(80, ui.TailLengthPx); Assert.Equal(2.5, ui.StartIntensity); Assert.Equal(18, ui.EndIntensity);
        var missing = UiOptions.Load(new Microsoft.Extensions.Configuration.ConfigurationBuilder().Build());
        Assert.True(missing.AnimationEnabled); Assert.Equal(25, missing.EndIntensity);
    }
    [Theory]
    [InlineData("duration_seconds", "0")]
    [InlineData("duration_seconds", "NaN")]
    [InlineData("interval_seconds", "4")]
    [InlineData("tail_length_px", "81")]
    [InlineData("start_intensity", "-1")]
    [InlineData("end_intensity", "26")]
    [InlineData("animation_enabled", "yes")]
    public void InvalidAnimationSettingsDoNotOverwriteTheIni(string key, string value)
    {
        using var fixture = new DesktopConfigFixture(); var before = File.ReadAllText(fixture.Path);
        var document = new IniDocument(fixture.Path); document.Set("ui:" + key, value);
        Assert.Throws<InvalidDataException>(() => document.Save()); Assert.Equal(before, File.ReadAllText(fixture.Path));
    }
    [Fact]
    public void NewIniCanBeCreatedFromTemplateWithoutOverwritingAnExternalReplacement()
    {
        using var fixture = new DesktopConfigFixture(); var text = File.ReadAllText(fixture.Path); File.Delete(fixture.Path);
        var document = new IniDocument(fixture.Path, text); document.Save(); Assert.True(File.Exists(fixture.Path));
        var draft = new IniDocument(fixture.Path); draft.Set("workers:native", "4"); File.Delete(fixture.Path);
        Assert.Throws<IOException>(() => draft.Save()); Assert.False(File.Exists(fixture.Path));
    }
}

internal sealed class DesktopConfigFixture : IDisposable
{
    private readonly TemporaryFolder temporary = new();
    public string Root => temporary.Path;
    public string Path { get; }
    public DesktopConfigFixture()
    {
        Path = System.IO.Path.Combine(Root, "taxi.ini");
        File.Copy(System.IO.Path.Combine(AppContext.BaseDirectory, "media-taxi.example.ini"), Path);
        var draft = new IniDocument(Path);
        foreach (var name in new[] { "watch", "finished", "failed", "proxy", "work", "state", "target" }) Directory.CreateDirectory(System.IO.Path.Combine(Root, name));
        foreach (var name in new[] { "watch", "finished", "failed", "proxy", "work", "state" }) draft.Set("folders:" + name, name);
        foreach (var id in draft.DestinationIds.ToArray()) draft.RemoveDestination(id);
        foreach (var field in SettingsCatalog.Destination("test")) draft.Set(field.FullKey, field.Default);
        draft.Set("destinations:test:path", "target"); draft.Set("destinations:test:host", "127.0.0.1"); draft.Set("destinations:test:port", "1");
        draft.Set("web:listen", "http://127.0.0.1:0"); draft.Set("logging:file_enabled", "false"); draft.Set("logging:level", "None");
        draft.Set("cache:min_free_gib", "0"); draft.Set("timing:stability_seconds", "0.1"); draft.Set("timing:reconcile_seconds", "0.1"); draft.Save();
    }
    public void Dispose() => temporary.Dispose();
}
