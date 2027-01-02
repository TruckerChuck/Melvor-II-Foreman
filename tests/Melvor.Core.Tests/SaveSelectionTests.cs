using Melvor.Core.Saves;
using Melvor.Host;

namespace Melvor.Core.Tests;

public sealed class SaveSelectionTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("melvor-saves-").FullName;
    private string Settings => Path.Combine(_dir, "settings.json");

    private string AddSave(string uuid, string character)
    {
        string path = Path.Combine(_dir, $"save_{uuid}.sav");
        File.WriteAllBytes(path, FormatTests.SyntheticSave(character));
        return path;
    }

    private IReadOnlyList<FileInfo> Files() =>
        new DirectoryInfo(_dir).GetFiles("save_*.sav").OrderBy(f => f.Name).ToList();

    [Fact]
    public void Several_saves_and_nothing_remembered_means_ask_the_user()
    {
        AddSave("aaa", "Alice");
        AddSave("bbb", "Bob");
        var sel = new SaveSelection(Files, Settings);
        Assert.Null(sel.SelectedId);
        Assert.Null(sel.SelectedPath());
    }

    [Fact]
    public void A_single_save_is_selected_and_remembered()
    {
        AddSave("aaa", "Alice");
        var sel = new SaveSelection(Files, Settings);
        Assert.Equal("aaa", sel.SelectedId);
        Assert.Equal("aaa", ToolSettings.Load(Settings).SelectedSaveId);
    }

    [Fact]
    public void Remembered_choice_wins_and_a_deleted_one_is_forgotten()
    {
        AddSave("aaa", "Alice");
        string bob = AddSave("bbb", "Bob");
        Assert.True(new SaveSelection(Files, Settings).Select("bbb"));

        var restarted = new SaveSelection(Files, Settings);
        Assert.Equal("bbb", restarted.SelectedId);
        Assert.Equal(bob, restarted.SelectedPath());

        File.Delete(bob);
        AddSave("ccc", "Carol");
        Assert.Null(new SaveSelection(Files, Settings).SelectedId); // two saves left, remembered one gone
    }

    [Fact]
    public void Selecting_an_unknown_save_is_rejected()
    {
        AddSave("aaa", "Alice");
        AddSave("bbb", "Bob");
        var sel = new SaveSelection(Files, Settings);
        Assert.False(sel.Select("zzz"));
        Assert.Null(sel.SelectedId);
    }

    [Fact]
    public void Catalog_reads_headers_and_lists_broken_saves_with_an_error()
    {
        AddSave("aaa", "Alice");
        File.WriteAllBytes(Path.Combine(_dir, "save_broken.sav"), [1, 2, 3]);
        var list = SaveCatalog.Describe(Files());
        Assert.Equal("Alice", list.Single(s => s.Id == "aaa").Header!.CharacterName);
        var broken = list.Single(s => s.Id == "broken");
        Assert.Null(broken.Header);
        Assert.NotNull(broken.Error);
    }

    public void Dispose() => Directory.Delete(_dir, recursive: true);
}

public sealed class SaveWatcherTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("melvor-watch-").FullName;

    [Fact]
    public void Brief_gaps_while_the_game_replaces_the_save_are_not_reported()
    {
        string path = Path.Combine(_dir, "save_aaa.sav");
        File.WriteAllBytes(path, FormatTests.SyntheticSave("Alice"));
        using var w = new SaveWatcher(() => path, TimeSpan.FromHours(1)); // we poll by hand
        SpinWait.SpinUntil(() => w.Current is not null, TimeSpan.FromSeconds(5));
        Assert.Equal("Alice", w.Current!.Header.CharacterName);

        File.Delete(path); // mid-replace
        w.Poll();
        w.Poll();
        Assert.Null(w.Error);
        Assert.Equal("Alice", w.Current!.Header.CharacterName);

        File.WriteAllBytes(path, FormatTests.SyntheticSave("Alice")); // swapped in again
        w.Poll();
        Assert.Null(w.Error);

        File.Delete(path); // now gone for good
        for (int i = 0; i < SaveWatcher.FailuresBeforeError; i++) w.Poll();
        Assert.NotNull(w.Error);
    }

    // Windows says "access denied" for a save the game is just swapping. Nobody caught it, and on the timer's thread that closes the app.
    [Fact]
    public void A_save_that_may_not_be_opened_is_reported_and_never_thrown()
    {
        string folder = Path.Combine(_dir, "save_aaa.sav");
        Directory.CreateDirectory(folder); // opening a folder as a file is the same refusal
        Assert.Throws<UnauthorizedAccessException>(() => Melvor.Core.Saves.SaveFile.Load(folder));
        string path = Path.Combine(_dir, "save_bbb.sav");
        File.WriteAllBytes(path, FormatTests.SyntheticSave("Alice"));
        string now = path;
        using var w = new SaveWatcher(() => now, TimeSpan.FromHours(1));
        SpinWait.SpinUntil(() => w.Current is not null, TimeSpan.FromSeconds(5));
        now = folder;
        w.Poll();
        Assert.NotNull(w.Error);
        now = path;
        w.Poll();
        Assert.Equal((null, "Alice"), (w.Error, w.Current!.Header.CharacterName));
    }

    [Fact]
    public void Selected_save_keeps_its_path_while_briefly_missing()
    {
        string a = Path.Combine(_dir, "save_aaa.sav");
        File.WriteAllBytes(a, FormatTests.SyntheticSave("Alice"));
        File.WriteAllBytes(Path.Combine(_dir, "save_bbb.sav"), FormatTests.SyntheticSave("Bob"));
        IReadOnlyList<FileInfo> Files() => new DirectoryInfo(_dir).GetFiles("save_*.sav");
        var sel = new SaveSelection(Files, Path.Combine(_dir, "settings.json"));
        Assert.True(sel.Select("aaa"));
        Assert.Equal(a, sel.SelectedPath());
        File.Delete(a);
        Assert.Equal(a, sel.SelectedPath());
    }

    public void Dispose() => Directory.Delete(_dir, recursive: true);
}
