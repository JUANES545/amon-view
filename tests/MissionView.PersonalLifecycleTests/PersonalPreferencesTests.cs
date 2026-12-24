using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using WindowScatter;
using Xunit;

public sealed class PersonalPreferencesTests : IDisposable
{
    private readonly DirectoryInfo root = Directory.CreateTempSubdirectory("AmonPreviewFixture-");
    private string Stable => Path.Combine(root.FullName, "MissionView", "settings.json");
    private string Preview => Path.Combine(root.FullName, "MissionView", "RustPersonalPreview", "settings.json");
    private JsonSettingsStore Store => new(root.FullName);

    [Fact]
    public void SeedUsesTheStableSerializerBytesWithoutChangingTheBomEncodedSource()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Stable)!);
        File.WriteAllText(Stable, """{"RunOnStartup":true,"InstallUpdatesAutomatically":true}""", Encoding.Unicode);
        byte[] source = File.ReadAllBytes(Stable);
        var settings = Store.Load();
        var expected = new AppSettings { Hotkey = "Win+W", RunOnStartup = true, InstallUpdatesAutomatically = true,
            EnableVirtualDesktopStrip = false, ShowLiveDesktopCardPreviews = false, ShowOtherDesktopPreviews = false,
            ShowAssignedDesktopWallpapers = false, InteractiveDesktopIcons = false };
        var options = new JsonSerializerOptions { WriteIndented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
        Assert.Equal(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(expected, options)), File.ReadAllBytes(Preview));
        using (File.Open(Stable, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            settings.HotCornerDelay++;
            Store.Save(settings);
            Assert.Equal(settings.HotCornerDelay, Store.Load().HotCornerDelay);
            byte[] valid = File.ReadAllBytes(Preview);
            settings.BackgroundDimming = double.NaN;
            Assert.Throws<InvalidDataException>(() => Store.Save(settings));
            Assert.Equal(valid, File.ReadAllBytes(Preview));
        }
        Assert.Equal(source, File.ReadAllBytes(Stable));
    }

    [Fact]
    public void ACorruptProfileDoesNotFallBackOrCreateDefaults()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Stable)!);
        File.WriteAllText(Stable, "{");
        Assert.ThrowsAny<JsonException>(() => Store.Load());
        Assert.False(File.Exists(Preview));
        Directory.CreateDirectory(Path.GetDirectoryName(Preview)!);
        File.WriteAllText(Stable, "{}");
        File.WriteAllText(Preview, "{");
        Assert.ThrowsAny<JsonException>(() => Store.Load());
        Assert.Equal("{", File.ReadAllText(Preview));
        Assert.Equal("{}", File.ReadAllText(Stable));
    }

    [Fact]
    public void LockedTargetPreventsReplacementAndCleansUpTemporaryFile()
    {
        var settings = Store.Load();
        Assert.Equal("Win+W", settings.Hotkey);
        var prior = File.ReadAllBytes(Preview);
        settings.HotCornerDelay++;
        using (File.Open(Preview, FileMode.Open, FileAccess.Read, FileShare.Read))
            Assert.Throws<IOException>(() => Store.Save(settings));
        Assert.Equal(prior, File.ReadAllBytes(Preview));
        Assert.Empty(Directory.GetFiles(Path.GetDirectoryName(Preview)!, "*.tmp"));
        Assert.False(File.Exists(Stable));
    }

    [Fact, Trait("Requires", "WindowsSymbolicLinks")]
    public void RedirectingThePreviewDirectoryToStableIsRefused()
    {
        var parent = Directory.CreateDirectory(Path.GetDirectoryName(Stable)!);
        File.WriteAllText(Stable, "{}");
        var link = Directory.CreateSymbolicLink(Path.GetDirectoryName(Preview)!, parent.FullName);
        try
        {
            Assert.Throws<IOException>(() => Store.Load());
            Assert.Throws<IOException>(() => Store.Save(new AppSettings()));
            Assert.Equal("{}", File.ReadAllText(Stable));
        }
        finally { link.Delete(); }
    }

    public void Dispose() => root.Delete(recursive: true);
}
