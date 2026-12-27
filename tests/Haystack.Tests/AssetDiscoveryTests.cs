using Haystack.Core.IO;

namespace Haystack.Tests;

public sealed class AssetDiscoveryTests : IDisposable
{
    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), "HaystackTests_" + Guid.NewGuid().ToString("N"));

    public AssetDiscoveryTests()
    {
        Directory.CreateDirectory(_tempDir);
    }

    [Fact]
    public void Discover_FindsOnlyRawFiles_AndExtractsFilenameSequence()
    {
        File.WriteAllBytes(Path.Combine(_tempDir, "IMG_0001.CR3"), [1]);
        File.WriteAllBytes(Path.Combine(_tempDir, "IMG_0001.JPG"), [2]);
        File.WriteAllBytes(Path.Combine(_tempDir, "IMG_0042.cr2"), [3]);
        File.WriteAllBytes(Path.Combine(_tempDir, "IMG_0042.jpeg"), [4]);
        File.WriteAllBytes(Path.Combine(_tempDir, "IMG_0099.JPG"), [5]);
        File.WriteAllText(Path.Combine(_tempDir, "notes.txt"), "ignore me");

        var assets = AssetDiscovery.Discover(_tempDir);

        Assert.Equal(2, assets.Count);

        var a1 = assets.Single(a => a.BaseName == "IMG_0001");
        Assert.EndsWith(".CR3", a1.RawPath, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(1, a1.FilenameSequence);

        var a2 = assets.Single(a => a.BaseName == "IMG_0042");
        Assert.EndsWith(".cr2", a2.RawPath, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(42, a2.FilenameSequence);
    }

    [Fact]
    public void Discover_RespectsRecursiveFlag()
    {
        var sub = Path.Combine(_tempDir, "sub");
        Directory.CreateDirectory(sub);

        File.WriteAllBytes(Path.Combine(_tempDir, "IMG_0001.CR3"), [1]);
        File.WriteAllBytes(Path.Combine(sub, "IMG_0002.CR3"), [2]);

        var nonRec = AssetDiscovery.Discover(_tempDir, new DiscoveryOptions { Recursive = false });
        Assert.Single(nonRec);

        var rec = AssetDiscovery.Discover(_tempDir, new DiscoveryOptions { Recursive = true });
        Assert.Equal(2, rec.Count);
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
        {
            Directory.Delete(_tempDir, recursive: true);
        }
    }
}
