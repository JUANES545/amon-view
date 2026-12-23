#if AMON_PRODUCTION
using System.Text;
using System.Text.Json;
using WindowScatter;
using Xunit;

public sealed class ProductionPreferencesTests : IDisposable
{
    private readonly DirectoryInfo root = Directory.CreateTempSubdirectory("AmonProfileFixture-");
    private string Canonical => Path.Combine(root.FullName, "MissionView", "settings.json");
    private string Old => Path.Combine(root.FullName, "MissionView", "RustPersonalPreview", "settings.json");
    private JsonSettingsStore Store => new(root.FullName);

    [Fact]
    public void ReadOnlySessionNeverSeedsMigratesOrOverwritesTheProfile()
    {
        var readOnly = new JsonSettingsStore(root.FullName, readOnly: true);
        Assert.Equal("Win+W", readOnly.Load().Hotkey);
        Assert.False(Directory.Exists(Path.GetDirectoryName(Canonical)));
        Directory.CreateDirectory(Path.GetDirectoryName(Old)!);
        File.WriteAllText(Old, """{"Hotkey":"Ctrl+F12"}""");
        Assert.Throws<IOException>(() => readOnly.Load());
        Assert.False(File.Exists(Canonical));
        File.WriteAllText(Canonical, """{"Hotkey":"F13","InteractiveDesktopIcons":true}""");
        byte[] before = File.ReadAllBytes(Canonical);
        var settings = readOnly.Load();
        Assert.Equal("F13", settings.Hotkey);
        settings.InteractiveDesktopIcons = false;
        Assert.Throws<UnauthorizedAccessException>(() => readOnly.Save(settings));
        Assert.Equal(before, File.ReadAllBytes(Canonical));
    }

    [Fact]
    public void FreshProductionProfileUsesWinWButUpdatingKeepsTheSavedTaskViewBinding()
    {
        Assert.Equal("Win+W", Store.Load().Hotkey);
        File.WriteAllText(Canonical, """{"Hotkey":"Win+Tab","EnableVirtualDesktopStrip":true,"ShowLiveDesktopCardPreviews":true}""");
        var original = File.ReadAllBytes(Canonical);
        var updated = Store.Load();
        Assert.Equal("Win+Tab", updated.Hotkey);
        Assert.True(updated.EnableVirtualDesktopStrip);
        Assert.True(updated.ShowLiveDesktopCardPreviews);
        Assert.False(updated.ShowOtherDesktopPreviews);
        Assert.False(updated.InteractiveDesktopIcons);
        Assert.Equal(original, File.ReadAllBytes(Canonical));
        updated.InteractiveDesktopIcons = true;
        updated.ShowOtherDesktopPreviews = true;
        Store.Save(updated);
        Assert.True(Store.Load().InteractiveDesktopIcons);
        Assert.True(Store.Load().ShowOtherDesktopPreviews);
    }

    [Theory]
    [InlineData("F13", "Shift+F13")]
    [InlineData("Alt+Tab", "Alt+Shift+Tab")]
    [InlineData("Win+Tab", "Win+Shift+Tab")]
    public void ExistingProfilesKeepTheirShortcutsWithoutRewritingTheFile(string hotkey, string derived)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Canonical)!);
        File.WriteAllText(Canonical, JsonSerializer.Serialize(new { Hotkey = hotkey }));
        byte[] before = File.ReadAllBytes(Canonical);
        var saved = Store.Load();
        Assert.Equal(hotkey, saved.Hotkey);
        Assert.Null(saved.AppExposeHotkey);
        var pair = OverviewShortcutPair.Parse(saved.Hotkey, saved.AppExposeHotkey);
        Assert.Equal(OverviewHotkey.Parse(derived), pair.AppExpose);
        Assert.Equal(before, File.ReadAllBytes(Canonical));
    }

    [Theory]
    [InlineData("Ctrl+F12")]
    [InlineData("F13")]
    public void ImportKeepsTheOldFileAndDoesNotTransferPermissionForSystemActions(string hotkey)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Old)!);
        File.WriteAllText(Old, JsonSerializer.Serialize(new { Hotkey = hotkey, RunOnStartup = true,
            InstallUpdatesAutomatically = true, InteractiveDesktopIcons = true }), Encoding.Unicode);
        byte[] before = File.ReadAllBytes(Old);
        var imported = Store.Load();
        Assert.Equal(hotkey, imported.Hotkey);
        Assert.False(imported.RunOnStartup);
        Assert.False(imported.InstallUpdatesAutomatically);
        Assert.False(imported.InteractiveDesktopIcons);
        Assert.Equal(before, File.ReadAllBytes(Old));
        File.WriteAllText(Old, "{");
        Assert.Equal(imported.Hotkey, Store.Load().Hotkey);
    }

    [Fact]
    public void ExistingCanonicalProfileWinsWithoutRewriteAndCorruptionDoesNotCauseFallback()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Old)!);
        File.WriteAllText(Old, "{}");
        File.WriteAllText(Canonical, """{"Hotkey":"Win+F12","RunOnStartup":true}""", Encoding.Unicode);
        byte[] before = File.ReadAllBytes(Canonical);
        var current = Store.Load();
        Assert.True(current.RunOnStartup);
        Assert.Equal("Win+F12", current.Hotkey);
        Assert.Equal(before, File.ReadAllBytes(Canonical));
        File.WriteAllText(Canonical, "{");
        Assert.ThrowsAny<JsonException>(() => Store.Load());
        Assert.Equal("{", File.ReadAllText(Canonical));
        Assert.Equal("{}", File.ReadAllText(Old));
    }

    public void Dispose() => root.Delete(true);
}
#endif
