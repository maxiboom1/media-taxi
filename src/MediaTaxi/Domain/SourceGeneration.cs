namespace MediaTaxi.Domain;

/// <summary>Identity and immutable media metadata captured from an open file, never its pathname alone.</summary>
public sealed record SourceGeneration(string Volume, string FileId, long Size, DateTimeOffset WriteUtc, DateTimeOffset CreatedUtc)
{
    public bool SameFile(SourceGeneration other) => Volume == other.Volume && FileId == other.FileId;
}
