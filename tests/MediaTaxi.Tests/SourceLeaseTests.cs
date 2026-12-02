using MediaTaxi.Storage;

namespace MediaTaxi.Tests;

public sealed class SourceLeaseTests
{
    [Fact]
    public void MoveLeaseRenamesTheSameObjectWithoutOpeningAReplacementPath()
    {
        using var temp = new TemporaryFolder(); var source = Path.Combine(temp.Path, "source"); var target = Path.Combine(temp.Path, "target");
        File.WriteAllText(source, "original media"); var identity = SourceFileLease.Capture(source);
        using (var lease = SourceFileLease.Move(source, identity))
        {
            Assert.Throws<IOException>(() => File.Move(source, source + ".aside"));
            Assert.Throws<IOException>(() => File.WriteAllText(source, "replacement"));
            var moved = lease.Rename(target);
            Assert.True(identity.SameFile(moved)); Assert.Equal(identity.Size, moved.Size);
            Assert.Equal(moved, SourceFileLease.Capture(target));
        }
        Assert.False(File.Exists(source)); Assert.Equal("original media", File.ReadAllText(target));
    }
    [Fact]
    public void SameMetadataReplacementHasDifferentIdentityAndCannotAcquireOldMoveLease()
    {
        using var temp = new TemporaryFolder(); var source = Path.Combine(temp.Path, "source");
        File.WriteAllText(source, "original"); var before = SourceFileLease.Capture(source);
        File.Move(source, source + ".aside"); File.WriteAllText(source, "replaced");
        File.SetCreationTimeUtc(source, before.CreatedUtc.UtcDateTime); File.SetLastWriteTimeUtc(source, before.WriteUtc.UtcDateTime);
        var after = SourceFileLease.Capture(source);
        Assert.Equal(before.Size, after.Size); Assert.Equal(before.WriteUtc, after.WriteUtc); Assert.False(before.SameFile(after));
        Assert.Throws<SourceGenerationChangedException>(() => SourceFileLease.Move(source, before));
        Assert.Equal("replaced", File.ReadAllText(source)); Assert.Equal("original", File.ReadAllText(source + ".aside"));
    }
    [Fact]
    public async Task ExistingTargetIsNeverOverwrittenAndResumeDeletesOnlyTheLeasedSource()
    {
        using var temp = new TemporaryFolder(); var source = Path.Combine(temp.Path, "source"); var target = Path.Combine(temp.Path, "target");
        File.WriteAllText(source, "media"); File.WriteAllText(target, "media");
        using (var lease = SourceFileLease.Move(source))
            await Assert.ThrowsAsync<IOException>(() => VerifiedSourceMove.MoveAsync(lease, target, Guid.NewGuid().ToString("N"), null, false, _ => { }, default));
        var expected = SourceFileLease.Capture(target);
        using (var lease = SourceFileLease.Move(source))
        { using var receipt = await VerifiedSourceMove.MoveAsync(lease, target, Guid.NewGuid().ToString("N"), expected, true, _ => { }, default); }
        Assert.False(File.Exists(source)); Assert.Equal("media", File.ReadAllText(target));
    }
    [Fact]
    public async Task VerifiedCopyKeepsTargetLockedUntilCompletionAndRecoversPreparedPartial()
    {
        using var temp = new TemporaryFolder(); var source = Path.Combine(temp.Path, "source"); var target = Path.Combine(temp.Path, "target");
        File.WriteAllText(source, "source bytes"); var id = Guid.NewGuid().ToString("N"); MediaTaxi.Domain.SourceGeneration? prepared = null;
        using (var lease = SourceFileLease.Move(source))
            await Assert.ThrowsAsync<InvalidOperationException>(() => VerifiedSourceMove.CopyAcrossVolumesAsync(lease, target, id, null,
                identity => { prepared = identity; throw new InvalidOperationException("simulated crash before target rename"); }, default));
        Assert.True(File.Exists(source)); Assert.False(File.Exists(target)); Assert.NotNull(prepared);
        using (var lease = SourceFileLease.Move(source))
        {
            using var receipt = await VerifiedSourceMove.CopyAcrossVolumesAsync(lease, target, id, prepared, _ => { }, default);
            Assert.Throws<IOException>(() => File.Move(target, target + ".replacement"));
            Assert.Equal(prepared, receipt.Target);
        }
        Assert.False(File.Exists(source)); Assert.Equal("source bytes", File.ReadAllText(target));
    }
}
