using System;
using System.IO;
using System.Text.Json;
using GamesByMalcs.Melvor2.Saves;
using Xunit;

namespace ForemanQueue;

/// <summary>The files between Foreman and the queue: which list a save gets, and what is left of it the next time.</summary>
public sealed class LinkTests : IDisposable
{
    private static readonly Guid Ann = Guid.NewGuid(), Bob = Guid.NewGuid();
    private readonly string _folder = Directory.CreateTempSubdirectory("foreman-link-").FullName;
    private string Sent => Path.Combine(_folder, "queue.json");

    public void Dispose() => Directory.Delete(_folder, true);

    private void Send(string id, Guid? character) => Link.Write(Sent, new Plan
    {
        Id = id, Title = id, Character = character?.ToString(), Start = true, KeepGoing = false, Steps = [new() { Skill = "Cooking", Row = "Fish", Name = "Fish", Stop = "gain", Item = "Fish", Amount = 1000 }],
    }, Json.Default.Plan);

    /// <summary>The game opened with this character's save, which it made just now (or so long ago).</summary>
    private (World World, Link Link) Open(Guid character, string name, TimeSpan ago = default, Link? link = null, World? world = null)
    {
        SaveManager.ActiveSaveId = character;
        var w = world ?? new World();
        var of = new World();
        of.Game.CharacterName = name;
        of.Game.LoadedSaveTimestamp = DateTime.UtcNow - ago;
        link ??= new Link(w.Runner, _folder);
        link.Loaded(of.Game);
        return (w, link);
    }

    // Sent for one character while another was being played: it was looked at, left alone, and never looked at again.
    [Fact]
    public void A_list_for_another_character_is_taken_once_that_one_is_played()
    {
        var (w, link) = Open(Bob, "Bob");
        Send("list", Ann);
        link.Look();
        Assert.Null(w.Runner.Current);
        link.Closed();
        Open(Ann, "Ann", link: link, world: w);
        Assert.Equal("list", w.Runner.Current?.Id);
        Assert.Equal("running", w.Runner.Status().State);
    }

    [Fact]
    public void And_it_is_not_started_on_the_next_character()
    {
        Send("list", Ann);
        var (w, link) = Open(Ann, "Ann");
        Assert.Equal("list", w.Runner.Current?.Id);
        link.Saved();
        link.Closed();
        Open(Bob, "Bob", link: link, world: w);
        link.Look();
        link.Saved();
        Assert.Null(w.Runner.Current);
        // Nor when the game only says a moment later whose save it is.
        link.Closed();
        SaveManager.ActiveSaveId = Ann;
        link.Look();
        link.Loaded(new World().Game);
        Assert.Null(w.Runner.Current);
    }

    // A virus scanner has the file open for a moment, or Foreman is halfway: that list was lost until it was sent again.
    [Fact]
    public void A_list_that_could_not_be_read_is_looked_at_again()
    {
        var (w, link) = Open(Ann, "Ann");
        Send("list", Ann);
        string whole = File.ReadAllText(Sent);
        var at = File.GetLastWriteTimeUtc(Sent);
        File.WriteAllText(Sent, whole[..50]);
        File.SetLastWriteTimeUtc(Sent, at);
        link.Look();
        Assert.Null(w.Runner.Current);
        File.WriteAllText(Sent, whole);
        File.SetLastWriteTimeUtc(Sent, at);
        link.Look();
        Assert.Equal("list", w.Runner.Current?.Id);
    }

    // Clear on the box: the list was back, and running, the next time the game was opened.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_list_you_cleared_stays_away(bool savedBefore)
    {
        Send("list", Ann);
        var (w, link) = Open(Ann, "Ann");
        if (savedBefore) link.Saved();
        w.Runner.Clear();
        link.Look();
        link.Saved();
        link.Saved();
        var (next, again) = Open(Ann, "Ann");
        again.Look();
        Assert.Null(next.Runner.Current);
        Assert.Equal("idle", next.Runner.Status().State);
        // A new one is taken as always, and comes back with its save.
        Send("other", Ann);
        again.Look();
        again.Saved();
        Assert.Equal("other", Open(Ann, "Ann").World.Runner.Current?.Id);
    }

    // Back at the game's menu, or closed from there, Foreman's first page no longer knew of a list at all.
    [Fact]
    public void Foreman_can_read_how_a_save_was_left()
    {
        Send("list", Ann);
        var (_, link) = Open(Ann, "Ann");
        link.Saved();
        link.Closed();
        link.Look();
        var left = Link.Read(Path.Combine(_folder, "status.json"), Json.Default.Status)!;
        Assert.Equal(("list", "running"), (left.PlanId, left.State));
    }

    [Fact]
    public void A_save_goes_on_with_its_list_and_an_older_one_waits_for_you()
    {
        Send("list", Ann);
        var (_, link) = Open(Ann, "Ann");
        link.Saved();
        Assert.Equal("running", Open(Ann, "Ann").World.Runner.Status().State);
        Assert.Equal("paused", Open(Ann, "Ann", TimeSpan.FromDays(1)).World.Runner.Status().State);
        Assert.NotEmpty(JsonDocument.Parse(File.ReadAllText(Path.Combine(_folder, "running-Ann.json"))).RootElement.EnumerateArray());
    }

    // Foreman clears the list by sending one with nothing in it, also while the game is closed.
    [Fact]
    public void Foreman_can_clear_the_list()
    {
        Send("list", Ann);
        var (w, link) = Open(Ann, "Ann");
        link.Saved();
        link.Closed();
        Link.Write(Sent, new Plan { Id = "nothing", Character = Ann.ToString() }, Json.Default.Plan);
        Open(Ann, "Ann", link: link, world: w);
        Assert.Null(w.Runner.Current);
        link.Saved();
        link.Closed();
        var (again, _) = Open(Ann, "Ann");
        Assert.Null(again.Runner.Current);
    }
}
