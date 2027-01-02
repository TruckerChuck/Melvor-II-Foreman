using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace ForemanQueue;

/// <summary>
/// One thing to do: a skill's action, and when to stop. Stop: "xp" (the skill has Amount XP), "level" (it is level Amount), "gain" (Amount more
/// of Item in the bank than when the step began), "actions" (done Amount times) or "out" (until the game stops it: out of materials).
/// </summary>
public sealed class Step
{
    public string Skill { get; set; } = "";
    public string Row { get; set; } = "";
    public string Name { get; set; } = "";
    public string Stop { get; set; } = "out";
    public double Amount { get; set; }
    public string? Item { get; set; }
    /// <summary>For "xp" and "level": also make this many of Item, which a later step uses.</summary>
    public double Makes { get; set; }
    /// <summary>What the list says after the name ("until level 31").</summary>
    public string? Until { get; set; }
    public double Hours { get; set; }
    /// <summary>
    /// A fight, not a skill's action: "enemy" (Row: the monster, Area: where), "dungeon" or "slayer" (Row: the master). "actions" then counts kills,
    /// finished runs or finished tasks.
    /// </summary>
    public string? Fight { get; set; }
    public string? Area { get; set; }
    /// <summary>For a fight with "xp" or "level": the skill that is trained.</summary>
    public string? Trains { get; set; }
    /// <summary>For a master: the monsters you live through, and the ones that could kill you.</summary>
    public List<Named> Safe { get; set; } = [];
    public List<Named> Risky { get; set; } = [];
    /// <summary>For a fight: the set to put on before it (null: what the plan was made with).</summary>
    public Outfit? Set { get; set; }
    /// <summary>For a master: the set for each of its monsters, by id (one that isn't in it: Set).</summary>
    public Dictionary<string, Outfit>? Sets { get; set; }
    /// <summary>What to do when the plan is done, rather than a part of it.</summary>
    public bool Then { get; set; }
    /// <summary>The steps that get what this one uses (a fight: its food, arrows and runes): when it runs out, they do a little more.</summary>
    public List<int> Needs { get; set; } = [];
    /// <summary>The guild tasks it is for: the game says when they're done, not a count of its own.</summary>
    public List<string> Tasks { get; set; } = [];
    /// <summary>It is for them alone, and over as soon as they're done.</summary>
    public bool OnlyTasks { get; set; }
    /// <summary>So many in a row that do nothing for its guild tasks, and something is wrong (0: it can't be said).</summary>
    public int Tries { get; set; }
    /// <summary>For Hunting: only with the animal's bait, never without.</summary>
    public bool Bait { get; set; }
    /// <summary>For Hunting: the trap to use (null: trapless wherever it's unlocked, else the one you picked).</summary>
    public string? Trap { get; set; }
    /// <summary>The line of Foreman's list it belongs to. Steps of one line follow each other.</summary>
    public string? Group { get; set; }
    /// <summary>So many hours for all steps of its line together, and then on with the next line (0: as long as it takes).</summary>
    public double Limit { get; set; }
    /// <summary>For a skill: what to put on its toolbelt first.</summary>
    public List<Worn> Tools { get; set; } = [];
}

/// <summary>Stack: something that is used up, like arrows.</summary>
public sealed class Named
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public bool Stack { get; set; }
}

/// <summary>What to wear in a fight: every slot (Id null: nothing in it), the attack style for its weapon, and the spell.</summary>
public sealed class Outfit
{
    public List<Worn> Gear { get; set; } = [];
    public string? Stance { get; set; }
    public string? Spell { get; set; }
}

public sealed class Worn
{
    public string Slot { get; set; } = "";
    public string? Id { get; set; }
    public string Name { get; set; } = "";
    /// <summary>Used up, like arrows: all there are go on.</summary>
    public bool Stack { get; set; }
}

/// <summary>What Melvor II Foreman sends (queue.json). A new Id replaces the queue there is.</summary>
public sealed class Plan
{
    public int V { get; set; } = 1;
    public string Id { get; set; } = "";
    public string Title { get; set; } = "";
    /// <summary>The character it was made for (its save's id); another one leaves it alone.</summary>
    public string? Character { get; set; }
    public bool Start { get; set; }
    /// <summary>Done with everything: go on with the last step that still can, rather than stand idle.</summary>
    public bool KeepGoing { get; set; } = true;
    public List<Step> Steps { get; set; } = [];
    /// <summary>What you wore when the fights in it were found safe.</summary>
    public List<Named> Gear { get; set; } = [];
    /// <summary>The same as a set, to put it back on for a fight that has none of its own.</summary>
    public Outfit? Set { get; set; }
}

/// <summary>Where the queue has got to.</summary>
public sealed class Progress
{
    public string PlanId { get; set; } = "";
    public bool Running { get; set; }
    public int At { get; set; }
    /// <summary>You died in this plan: what can hurt is left out from then on, until you press Start again.</summary>
    public bool Died { get; set; }
    /// <summary>The queue put a set on in this plan, so what you wear isn't what it was made with.</summary>
    public bool Dressed { get; set; }
    /// <summary>The animal the queue turned the bait on for: off again when that step is over.</summary>
    public string? Baited { get; set; }
    /// <summary>What it is doing: the step at At, and on top of it what that one ran out of. The last is the one at hand.</summary>
    public List<Job> Jobs { get; set; } = [];
    /// <summary>How each step before At ended (null: reached; else why not).</summary>
    public List<string?> Ended { get; set; } = [];
    /// <summary>When each of them ended, by the game's time: in the time away, that is when it would have been.</summary>
    public List<DateTime> Times { get; set; } = [];
    public DateTime? Began { get; set; }
    /// <summary>The line of the list it is on, and the time that took so far, in milliseconds.</summary>
    public string? Group { get; set; }
    public double Spent { get; set; }
    /// <summary>What didn't go the way the list says, but didn't stop anything either.</summary>
    public List<string> Notes { get; set; } = [];
    /// <summary>The save this belongs to.</summary>
    public DateTime Saved { get; set; }
    public Progress Copy()
    {
        var copy = (Progress)MemberwiseClone();
        (copy.Jobs, copy.Ended, copy.Times, copy.Notes) = ([.. Jobs.Select(j => j.Copy())], [.. Ended], [.. Times], [.. Notes]);
        return copy;
    }
}

/// <summary>A step being done, wholly or (Part) a little more of it for a later one.</summary>
public sealed class Job
{
    public int Step { get; set; }
    public double Part { get; set; } = 1;
    /// <summary>It has begun: the bank's Item and the skill's XP then, and how often it was done since.</summary>
    public bool Begun { get; set; }
    public double Had { get; set; }
    public double Xp { get; set; }
    public int Actions { get; set; }
    /// <summary>A fight that ran out of something: what was made of it is put on before it goes on.</summary>
    public bool Refill { get; set; }
    /// <summary>How many actions it had done when it last ran out (-1: it never did).</summary>
    public double Stuck { get; set; } = -1;
    /// <summary>How far each of its guild tasks was when it began; how far they got in all, and after how many actions that was.</summary>
    public List<double> From { get; set; } = [];
    public double Seen { get; set; }
    public int SeenAt { get; set; }
    public Job Copy() => (Job)MemberwiseClone();
}

/// <summary>What the panel and Melvor II Foreman show (status.json).</summary>
public sealed class Status
{
    public int V { get; set; } = 1;
    public string Mod { get; set; } = "";
    public string Game { get; set; } = "";
    public string? Character { get; set; }
    public string? PlanId { get; set; }
    public string Title { get; set; } = "";
    public string State { get; set; } = "idle"; // idle | running | paused | done
    public string Text { get; set; } = "";
    public int At { get; set; }
    /// <summary>The plan's steps, without what comes when it's done.</summary>
    public int Count { get; set; }
    /// <summary>The plan is done, and this is what it goes on with.</summary>
    public string? Then { get; set; }
    /// <summary>0 to 1: the current step.</summary>
    public double Share { get; set; }
    public List<string?> Ended { get; set; } = [];
    /// <summary>When the list began, when each of those steps ended, and what didn't go as the list says.</summary>
    public DateTime? Began { get; set; }
    public List<DateTime> Times { get; set; } = [];
    public List<string> Notes { get; set; } = [];
    public DateTime Written { get; set; }
}

/// <summary>Where the player put the box, and whether it is folded (panel.json).</summary>
public sealed class Place
{
    public float X { get; set; } = 24;
    public float Y { get; set; } = 96;
    public bool Folded { get; set; }
}

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, WriteIndented = true, PropertyNameCaseInsensitive = true)]
[JsonSerializable(typeof(Plan)), JsonSerializable(typeof(Status)), JsonSerializable(typeof(List<Progress>)), JsonSerializable(typeof(Place))]
internal sealed partial class Json : JsonSerializerContext;
