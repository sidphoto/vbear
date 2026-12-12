using VBear.Core.Studio;
using VBear.Data.Studio;

namespace VBear.Data.Tests;

public sealed class TempHome : IDisposable
{
    public string Path { get; } = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "vbear2-test-" + Guid.NewGuid().ToString("N"));
    public TempHome() => Directory.CreateDirectory(Path);
    public void Dispose() { try { Directory.Delete(Path, recursive: true); } catch (IOException) { } }
}

internal sealed class FixedClock(DateTimeOffset now) : TimeProvider
{
    public override DateTimeOffset GetUtcNow() => now;
}

public class StudioLayoutStoreTests
{
    private static readonly DateTimeOffset T = new(2026, 12, 12, 3, 4, 5, 678, TimeSpan.Zero);

    [Fact]
    public void Missing_file_gives_the_default_layout_and_writes_nothing()
    {
        using var home = new TempHome();
        var store = new StudioLayoutStore(home.Path);
        var layout = store.Load();
        Assert.Equal(DefaultStudioLayout.Create().Objects, layout.Objects);
        Assert.Empty(Directory.GetFileSystemEntries(home.Path));
    }

    [Fact]
    public void Save_then_load_returns_the_same_layout_and_leaves_no_temp_files()
    {
        using var home = new TempHome();
        var store = new StudioLayoutStore(home.Path);
        var moved = StudioLayoutValidator.Move(DefaultStudioLayout.Create(), "plant-1", 3, 11).Layout! with { Revision = 7 };
        store.Save(moved);

        Assert.Equal([StudioLayoutStore.FileName], Directory.GetFileSystemEntries(home.Path).Select(Path.GetFileName));
        var loaded = new StudioLayoutStore(home.Path).Load();
        Assert.Equal(7, loaded.Revision);
        Assert.Equal(moved.Objects, loaded.Objects);
    }

    [Fact]
    public void Save_replaces_an_existing_file_atomically_without_touching_the_old_one_when_the_new_one_is_invalid()
    {
        using var home = new TempHome();
        var store = new StudioLayoutStore(home.Path);
        store.Save(DefaultStudioLayout.Create());
        var before = File.ReadAllText(store.FilePath);

        var bad = DefaultStudioLayout.Create() with { Columns = 0 };
        Assert.Throws<ArgumentException>(() => store.Save(bad));
        Assert.Equal(before, File.ReadAllText(store.FilePath));
        Assert.Equal([StudioLayoutStore.FileName], Directory.GetFileSystemEntries(home.Path).Select(Path.GetFileName));
    }

    [Fact]
    public void Save_creates_the_home_folder_when_it_does_not_exist_yet()
    {
        using var home = new TempHome();
        var nested = Path.Combine(home.Path, "a", "b");
        new StudioLayoutStore(nested).Save(DefaultStudioLayout.Create());
        Assert.True(File.Exists(Path.Combine(nested, StudioLayoutStore.FileName)));
    }

    [Theory]
    [InlineData("{ this is not json")]
    [InlineData("")]
    [InlineData("{\"schemaVersion\":1,\"columns\":24,\"rows\":14,\"revision\":1,\"objects\":[{\"id\":\"x\",\"name\":\"x\",\"kind\":\"workstation\",\"behavior\":\"none\",\"assetId\":\"desk\",\"gridX\":30,\"gridY\":0,\"widthCells\":4,\"heightCells\":3,\"zIndex\":1,\"assignedBotId\":\"b\"}],\"waypoints\":[]}")]
    public void Corrupt_file_is_kept_under_a_dated_name_not_overwritten_and_default_is_used(string content)
    {
        using var home = new TempHome();
        var path = Path.Combine(home.Path, StudioLayoutStore.FileName);
        File.WriteAllText(path, content);
        var warnings = new List<string>();
        var store = new StudioLayoutStore(home.Path, new FixedClock(T), warnings.Add);

        var layout = store.Load();

        Assert.Equal(DefaultStudioLayout.Create().Objects, layout.Objects);
        Assert.False(File.Exists(path));
        var kept = Path.Combine(home.Path, $"{StudioLayoutStore.FileName}.corrupt-20261212T030405678Z");
        Assert.True(File.Exists(kept));
        Assert.Equal(content, File.ReadAllText(kept));
        var warning = Assert.Single(warnings);
        Assert.Contains("無法使用", warning);
        Assert.Contains("corrupt-20261212T030405678Z", warning);
    }

    [Fact]
    public void Two_corrupt_files_in_the_same_millisecond_do_not_overwrite_each_other()
    {
        using var home = new TempHome();
        var path = Path.Combine(home.Path, StudioLayoutStore.FileName);
        var store = new StudioLayoutStore(home.Path, new FixedClock(T));
        File.WriteAllText(path, "first-bad");
        store.Load();
        File.WriteAllText(path, "second-bad");
        store.Load();

        var kept = Directory.GetFiles(home.Path, "*.corrupt-*").Select(File.ReadAllText).Order().ToList();
        Assert.Equal(["first-bad", "second-bad"], kept);
    }

    [Fact]
    public void Service_move_saves_with_a_new_revision_and_survives_a_restart()
    {
        using var home = new TempHome();
        var first = new StudioLayoutService(new StudioLayoutStore(home.Path));
        var startRevision = first.Current.Revision;
        var result = first.Move("coffee-1", 15, 10);
        Assert.True(result.Succeeded);
        Assert.Equal(startRevision + 1, result.Layout!.Revision);

        var second = new StudioLayoutService(new StudioLayoutStore(home.Path));
        var coffee = second.Current.Objects.Single(o => o.Id == "coffee-1");
        Assert.Equal((15, 10), (coffee.GridX, coffee.GridY));
        Assert.Equal(startRevision + 1, second.Current.Revision);
    }

    [Fact]
    public void Service_rejected_move_changes_neither_memory_nor_disk()
    {
        using var home = new TempHome();
        var service = new StudioLayoutService(new StudioLayoutStore(home.Path));
        var before = service.Current;
        Assert.False(service.Move("coffee-1", 99, 99).Succeeded);
        Assert.True(service.Move("ghost", 1, 1).IsNotFound);
        Assert.Equal(before, service.Current);
        Assert.False(File.Exists(Path.Combine(home.Path, StudioLayoutStore.FileName)));
    }

    [Fact]
    public void Home_resolves_to_the_configured_folder_and_never_to_the_v1_folder_by_default()
    {
        using var home = new TempHome();
        Assert.Equal(home.Path, Vbear2Home.Resolve(home.Path));
        var fallback = Vbear2Home.Resolve(null);
        Assert.EndsWith(".vbear2", fallback);
        Assert.DoesNotContain(Path.DirectorySeparatorChar + ".vbear" + Path.DirectorySeparatorChar, fallback + Path.DirectorySeparatorChar);
    }
}
