using WindowScatter;
using Xunit;

public sealed class DesktopAliasTests : IDisposable
{
    private readonly DirectoryInfo root = Directory.CreateTempSubdirectory("AmonLabelFixture-");
    private readonly Guid[] ids = Enumerable.Range(0, 7).Select(_ => Guid.NewGuid()).ToArray();
    private DesktopAliasStore Store => new(root.FullName);
    private DesktopSnapshot List => new(ids, ids[0], "list");

    [Fact]
    public void ScenesAndAliasesSurviveReorderAndTheFirstSixDoNotRepeat()
    {
        var catalog = Store.Read(List);
        Assert.Equal(6, ids.Take(6).Select(id => catalog[id].Scene).Distinct().Count());
        var saved = Store.Save(List, ids[1], catalog[ids[1]], "  Cafe\u0301  ");
        var after = Store.Read(new(ids.Reverse().ToArray(), ids[2], "external"));
        Assert.Equal("Café", after[ids[1]].Alias);
        Assert.All(ids, id => Assert.Equal(catalog[id].Scene, after[id].Scene));
        Assert.Equal(saved[ids[1]], after[ids[1]]);
    }

    [Fact]
    public void ChangedOrMissingSourceNeverOverwritesAnotherWriterOrDesktop()
    {
        var before = Store.Read(List);
        var changed = Store.Save(List, ids[0], before[ids[0]], "External");
        Assert.Throws<InvalidOperationException>(() => Store.Save(List, ids[0], before[ids[0]], "Stale"));
        Assert.Throws<InvalidOperationException>(() => Store.Save(new(ids[1..], ids[1], "removed"), ids[0], changed[ids[0]], "Moved"));
        Assert.Equal("External", Store.Read(List)[ids[0]].Alias);
    }

    [Fact]
    public void ExternalActiveChangeMaySaveTheOriginButRemovalReorderAndInternalStalenessMayNot()
    {
        var before = List;
        var switched = before with { Active = ids[1], Epoch = "external" };
        Assert.True(DesktopLabel.MatchesEdit(ids[0], before, switched, external: true));
        Assert.False(DesktopLabel.MatchesEdit(ids[0], before, switched, external: false));
        Assert.False(DesktopLabel.MatchesEdit(ids[0], before, switched with { Ordered = ids[1..] }, true));
        Assert.False(DesktopLabel.MatchesEdit(ids[0], before, switched with { Ordered = ids.Reverse().ToArray() }, true));
        Assert.False(DesktopLabel.MatchesEdit(ids[0], before, null, true));
    }

    [Fact]
    public void MembershipAliasSurvivesExternalSwitchOnlyForItsRecheckedListAndOriginalRevision()
    {
        var source = List;
        var label = Store.Read(source)[source.Active];
        var target = source with { Active = ids[1], Epoch = "changed" };
        var location = new DesktopSurfaceLocation(null, true);
        Assert.True(DesktopLabel.MatchesEdit(source.Active, source, target, external: true));
        Assert.True(DesktopLabel.ConfirmsExternalRead(source, target, target, location));
        Assert.False(DesktopLabel.ConfirmsExternalRead(source, target, source, location));
        Assert.False(DesktopLabel.ConfirmsExternalRead(source, target, target, default));
        Assert.False(DesktopLabel.ConfirmsExternalRead(source, target, target, new(ids[2])));
        Store.Save(target, source.Active, label, "Workspace");
        Assert.Throws<InvalidOperationException>(() => Store.Save(target, source.Active, label, "Old draft"));
        Assert.Equal("Workspace", Store.Read(target)[source.Active].Alias);
        Assert.Null(Store.Read(target)[target.Active].Alias);
    }

    [Fact]
    public void CancelledOrUnwritableSaveKeepsTheOriginalRevision()
    {
        var original = Store.Read(List)[ids[0]];
        Assert.Throws<OperationCanceledException>(() => Store.Save(List, ids[0], original, "Later", new CancellationToken(true)));
        using (File.Open(Path.Combine(root.FullName, "desktop-labels.sqlite"), FileMode.Open, FileAccess.Read, FileShare.None))
            Assert.ThrowsAny<IOException>(() => Store.Save(List, ids[0], original, "Blocked"));
        Assert.Equal(original, Store.Read(List)[ids[0]]);
    }

    [Fact]
    public void DuplicateNormalizedFallbackAndInvalidNamesNeverCommit()
    {
        var before = Store.Read(List);
        Store.Save(List, ids[1], before[ids[1]], "Café");
        foreach (string value in new[] { "", " \t", "CAFÉ", "Cafe\u0301", "Desktop 3", "a\u202eb", new string('a', 41) })
            Assert.Throws<ArgumentException>(() => Store.Save(List, ids[0], before[ids[0]], value));
        string forty = string.Concat(Enumerable.Repeat("👩‍🔬", 40));
        Assert.Equal(forty, Store.Save(List, ids[0], before[ids[0]], forty)[ids[0]].Alias);
    }
    public void Dispose() => root.Delete(true);
}
