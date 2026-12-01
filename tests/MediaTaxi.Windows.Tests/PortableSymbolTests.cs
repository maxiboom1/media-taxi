using System.Reflection.Metadata;

namespace MediaTaxi.Windows.Tests;

public sealed class PortableSymbolTests
{
    [Fact]
    public void ApplicationSymbolsUseStableSourcePathsWithoutDeveloperDirectories()
    {
        foreach (var name in new[] { "MediaTaxi", "MediaTaxi.Runtime", "MediaTaxi.Service" })
        {
            using var stream = File.OpenRead(Path.Combine(AppContext.BaseDirectory, name + ".pdb"));
            using var provider = MetadataReaderProvider.FromPortablePdbStream(stream);
            var reader = provider.GetMetadataReader(); var documents = reader.Documents.Select(h => reader.GetString(reader.GetDocument(h).Name)).ToArray();
            Assert.NotEmpty(documents);
            Assert.All(documents, path =>
            {
                Assert.DoesNotContain("C:\\Users\\", path, StringComparison.OrdinalIgnoreCase);
                Assert.DoesNotContain("Desktop/AMP Controller", path, StringComparison.OrdinalIgnoreCase);
                Assert.StartsWith("/_/MediaTaxi/", path.Replace('\\', '/'));
            });
        }
    }
}
