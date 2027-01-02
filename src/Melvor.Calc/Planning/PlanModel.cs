namespace Melvor.Calc.Planning;

/// <summary>How a skill-level goal picks the action at each level.</summary>
public enum LevelMethod
{
    /// <summary>The calculators' "Fastest way to level N" (<see cref="IPlanRates.Route"/>), so both say the same; where there is none, like <see cref="SelfSufficient"/>.</summary>
    Fastest,
    /// <summary>The unlocked row with the most XP per hour, whatever its inputs take to get.</summary>
    XpPerHour,
    /// <summary>The unlocked row with the most XP per hour of total time, counting the hours to get its inputs from scratch.</summary>
    SelfSufficient,
    /// <summary>The fastest of the rows the user picked (that are unlocked at that level).</summary>
    Chosen,
}

/// <summary>One goal of a plan. Goals run in order; each starts from the XP and bank the previous ones left.</summary>
public abstract record PlanGoal(string Id)
{
    /// <summary>
    /// Item → the source to get it by, for the goal's item steps and the inputs it needs ("row:skill/rowId", "enemy:id"
    /// or <see cref="Planner.BuySource"/>); others take the fastest.
    /// </summary>
    public IReadOnlyDictionary<string, string>? Sources { get; init; }

    /// <summary>
    /// Calculator key → its calculator options for the goal's steps (e.g. hunting: "trap:&lt;type&gt;", "traps", "bait");
    /// skills not named use the calculator defaults.
    /// </summary>
    public IReadOnlyDictionary<string, IReadOnlyDictionary<string, string>>? Options { get; init; }

    /// <summary>This goal's own Overnight friendly / fight supplies as steps (a goal tab's override); null: the plan's.</summary>
    public bool? Overnight { get; init; }
    public bool? FightSupplies { get; init; }
}

/// <summary>
/// Reach <see cref="Target"/> in the calculator skill <see cref="Skill"/> ("smithing"). <see cref="UseBank"/>: inputs the
/// bank holds (as the plan left it) are used first and cost nothing when rows are scored; otherwise the goal is planned
/// from scratch, as if the bank were empty.
/// </summary>
public sealed record SkillLevelGoal(string Id, string Skill, int Target, LevelMethod Method, IReadOnlyList<string> Rows) : PlanGoal(Id)
{
    public bool UseBank { get; init; } = true;
}

/// <summary>
/// Do a calculator row <see cref="Count"/> times (crafts, cooks, catches… — its action count). With several
/// <see cref="Rows"/>, any of them counts (a Mastery "craft any Copper Gear weapon"): the one done fastest at each level.
/// </summary>
/// <see cref="UseBank"/>: as for <see cref="SkillLevelGoal.UseBank"/>.
public sealed record ActionGoal(string Id, string Skill, IReadOnlyList<string> Rows, double Count) : PlanGoal(Id)
{
    public bool UseBank { get; init; } = true;

    /// <summary><see cref="Count"/> is of the items made, not the actions (a brew makes several potions, a craft several runes).</summary>
    public bool Outputs { get; init; }

    /// <summary><see cref="Count"/> is of the steps completed, not the actions (a camo body or a shield takes several).</summary>
    public bool Steps { get; init; }

    /// <summary>How much of <see cref="Count"/> an hour of a row does.</summary>
    public double PerHour(PlanRow r) => Outputs ? r.OutputsPerHour : Steps ? r.ActionsPerHour * Math.Max(1, r.Steps) : r.ActionsPerHour;
}

/// <summary>
/// Have <see cref="Quantity"/> of an item (made ones stay in the bank). <see cref="UseBank"/>: what the bank (as the
/// plan left it) holds counts, for the item and its inputs; otherwise the goal is planned from scratch: every unit is
/// gained and its inputs are made too, as if the bank were empty.
/// </summary>
public sealed record ItemGoal(string Id, string ItemId, double Quantity, bool UseBank) : PlanGoal(Id)
{
    /// <summary>
    /// Only what this source gives counts (the start of its key: "row:cooking/", "passive:farm:", "enemy:"), as for a Mastery Guild
    /// task: the ones in the bank don't, and nor do stolen ones for a "cook" task. <see cref="UseBank"/> is then about the inputs alone.
    /// </summary>
    public string? From { get; init; }
}

/// <summary>
/// Reach <see cref="Target"/> in an Agility technique (entity id, "MelvorBase:Climbing"): course runs give technique XP
/// (<see cref="PlanRow.Progress"/>), picked by technique XP per hour of total time. <see cref="UseBank"/>: as for
/// <see cref="SkillLevelGoal.UseBank"/>.
/// </summary>
public sealed record TechniqueGoal(string Id, string Technique, int Target) : PlanGoal(Id)
{
    public bool UseBank { get; init; } = true;
}

/// <summary>
/// Plan-wide item lists. <see cref="Free"/> (whitelist): always available and unlimited: never made, bought or taken
/// from the bank, and costing nothing when a row is scored. <see cref="Banned"/> (blacklist): treated as nonexistent:
/// a row that spends one, or whose main product (its largest output) is one, is never used, and the planner never gets one.
/// </summary>
public sealed record PlanLists(IReadOnlySet<string> Free, IReadOnlySet<string> Banned)
{
    public static readonly PlanLists None = new(new HashSet<string>(), new HashSet<string>());

    /// <summary>Whether a row spends a banned item or makes one as its main product (byproducts don't count).</summary>
    public bool Bans(PlanRow row) =>
        Banned.Count > 0 && (row.Costs.Keys.Any(Banned.Contains)
            || row.Gives.Where(kv => kv.Value > 0).OrderByDescending(kv => kv.Value).Select(kv => kv.Key).FirstOrDefault() is { } main && Banned.Contains(main));
}

/// <summary>
/// A way to get an item: its key (see <see cref="ItemGoal.Sources"/>), name, the skill (rows), items per hour now
/// (+∞ for shop, openables and upgrades: no time of their own), usable now. <see cref="HoursPerUnit"/>: hours per item
/// with its inputs got from scratch (what the planner compares; null when unknown); <see cref="Note"/>: why it isn't
/// usable, or a warning (rare drop). <see cref="Untried"/>: a fight that what you wear can't win, and other gear wasn't looked
/// for (it takes seconds): it is once you choose it.
/// </summary>
public sealed record PlanSourceOption(string Key, string Name, string? Skill, double PerHour, bool Available, double? HoursPerUnit = null,
    string? Note = null, IReadOnlyDictionary<string, double>? Takes = null, bool Untried = false);

/// <summary>
/// A way to get items that takes no time of its own: a shop purchase (<see cref="Shop"/>), opening an openable
/// (<see cref="Open"/>) or an item upgrade (<see cref="Upgrade"/>). Per use: <see cref="Gives"/> (expected),
/// <see cref="Costs"/> (items; an openable spends itself) and <see cref="Currencies"/> (only GP is planned, as free).
/// <see cref="MaxUses"/>: uses left under a buy limit (null: no limit); <see cref="Chances"/>: chance one use gives any of an item.
/// </summary>
public sealed record PlanRecipe(string Key, string Kind, string Name, IReadOnlyDictionary<string, double> Gives, IReadOnlyDictionary<string, double> Costs,
    IReadOnlyDictionary<string, double> Currencies, bool Available, string? Why, double? MaxUses, IReadOnlyDictionary<string, double> Chances)
{
    public const string Shop = "shop", Open = "open", Upgrade = "upgrade";
}

/// <summary>
/// Train combat skills (entities) until each of <see cref="Skills"/> reaches <see cref="Target"/>.
/// <see cref="XpPerHour"/>: XP per hour per skill from a training spot already computed (Combat sim → Training);
/// null: the planner asks the training search.
/// </summary>
public sealed record CombatLevelGoal(string Id, IReadOnlyList<string> Skills, int Target, IReadOnlyDictionary<string, double>? XpPerHour,
    string? Label) : PlanGoal(Id);

/// <summary>
/// A combat mastery task's goal: <see cref="Count"/> kills (or, <see cref="Damage"/>, that much damage dealt) on any of
/// <see cref="Enemies"/>, with the task's combat style (<see cref="Style"/>, an id like "MelvorBase:Ranged") and attack stance
/// (<see cref="Stance"/>) when it names them. The planner fights the eligible enemy that gets it done soonest.
/// <see cref="MinHit"/>: <see cref="Count"/> counts hits that deal at least this much damage (a Strength "single hit" task).
/// <see cref="Evades"/>: <see cref="Count"/> counts enemy hits that miss the player (a Defence "evade attacks" task).
/// Several of these run as shared fights when one enemy, style and stance advances them together (<see cref="CombatSchedule"/>).
/// </summary>
public sealed record KillGoal(string Id, IReadOnlyList<string> Enemies, double Count, string? Style, string? Stance, bool Damage,
    string? Label) : PlanGoal(Id)
{
    public int? MinHit { get; init; }
    public bool Evades { get; init; }

    /// <summary>"kills", "damage", "hits" (≥ <see cref="MinHit"/>) or "evades".</summary>
    public string Measure => Evades ? "evades" : MinHit is not null ? "hits" : Damage ? "damage" : "kills";
}

/// <summary>A checklist line with no time (equip X, a condition the planner can't model).</summary>
public sealed record NoteGoal(string Id, string Text) : PlanGoal(Id);

/// <summary>
/// A calculator row at given levels: XP per hour to its skill, actions per hour, items gained and spent per hour
/// (item id → per hour).
/// </summary>
/// <see cref="Variant"/>: the same row with a different setup (<see cref="NoPotion"/>: the toolbelt's consumables — potions, tools — taken
/// off); null: as set up in the save, its toolbelt consumables (potions) counted in <see cref="Costs"/>.
/// <see cref="Lanes"/>: passive lanes (<see cref="PlanPassive.Lane"/>) the row keeps busy while it runs — a Farming or Ranching
/// level goal's plots and pastures, so item steps can't also count on them meanwhile.
/// <see cref="Progress"/>: XP per hour to things other than the skill — Agility techniques (technique entity id → raw XP / h).
/// <see cref="Earns"/>: currencies the action earns per hour (Firemaking's prayer points, Thieving's GP): shown as made,
/// never planned with (not in <see cref="Gives"/>, so they don't steer picks or the blacklist).
public sealed record PlanRow(string RowId, string Name, bool Unlocked, int LevelRequired, double XpPerHour, double ActionsPerHour,
    IReadOnlyDictionary<string, double> Gives, IReadOnlyDictionary<string, double> Costs, string? Variant = null,
    IReadOnlyList<string>? Lanes = null, IReadOnlyDictionary<string, double>? Progress = null,
    IReadOnlyDictionary<string, double>? Earns = null)
{
    public const string NoPotion = "nopotion";

    /// <summary>Of what the action makes most of, how many an hour (its actions when it makes nothing).</summary>
    public double OutputsPerHour => Gives.Count > 0 ? Gives.Values.Max() : ActionsPerHour;

    /// <summary>Steps one action takes on average (a craft of several steps).</summary>
    public double Steps { get; init; } = 1;

    /// <summary>How often an action keeps its ingredients (0 to 1), already counted in <see cref="Costs"/>.</summary>
    public double Kept { get; init; }
}

/// <summary>
/// A passive producer of an item that runs alongside the plan: a Farming category's plots growing one recipe, or a
/// pasture of the save's animals. <see cref="Lane"/>: what it occupies ("farm:category" is shared by the category's recipes;
/// a pasture's products each have their own, since they come together). Rates are per hour of the lane with every plot
/// or animal it has: <see cref="Gives"/>, <see cref="Costs"/> (seeds, compost, animal food) and <see cref="XpPerHour"/> to
/// <see cref="Skill"/> (an entity). <see cref="Available"/> false: a hint only (<see cref="Note"/>: what it would take).
/// </summary>
public sealed record PlanPassive(string Key, string Lane, string LaneName, string Name, string Kind, string Skill, bool Available,
    IReadOnlyDictionary<string, double> Gives, IReadOnlyDictionary<string, double> Costs, double XpPerHour, string? Note = null)
{
    public const string Farm = "farm", Ranch = "ranch";
}

/// <summary>
/// What a passive lane did over the plan: hours of growing or production the plan used, the items it gave and took,
/// XP, and the hours steps waited on it.
/// </summary>
public sealed record PlanPassiveReport(string Lane, string Name, string Kind, double Hours, double Waited,
    IReadOnlyDictionary<string, double> Gave, IReadOnlyDictionary<string, double> Took, IReadOnlyDictionary<string, double> Xp);

/// <summary>
/// A training spot: XP per hour per skill, and a key the caller can show the spot (enemy, loadout) by. <see cref="Gives"/>:
/// its drops per hour; <see cref="Costs"/>: what it uses per hour (ammo, runes, potions); <see cref="FoodHp"/>: its food
/// (the planner picks which); null: unknown.
/// </summary>
public sealed record PlanCombatSpot(IReadOnlyDictionary<string, double> XpPerHour, string Key,
    IReadOnlyDictionary<string, double>? Gives = null, IReadOnlyDictionary<string, double>? Costs = null, PlanFoodNeed? FoodHp = null)
{
    /// <summary>
    /// The same spot with a loadout whose consumables (ammo, runes, potions) the bank has for at least an hour; null when the
    /// spot's own already are, or none was found. The planner takes the one faster in total time (supplies made counted).
    /// </summary>
    public PlanCombatSpot? Stocked { get; init; }
}

/// <summary>
/// An enemy that drops an item, fought with the current gear: kills, XP per skill, every drop and what the fight uses
/// (food, ammo, runes) per hour.
/// </summary>
/// <see cref="Loadout"/>: a key the caller can show the loadout by when the rates come from a searched best loadout
/// (else the current gear).
/// <see cref="Hitpoints"/>: the enemy's max HP (the damage one kill deals), 0 when unknown.
/// <see cref="BigHitsPerHour"/>: hits per hour of at least the task's minimum damage (single-hit tasks only).
/// <see cref="FoodHp"/>: food per hour, as HP eaten (see <see cref="PlanFoodNeed"/>); not in <see cref="Costs"/>: the planner picks the food.
public sealed record PlanCombatSource(string EnemyId, string Name, double KillsPerHour, IReadOnlyDictionary<string, double> XpPerHour,
    IReadOnlyDictionary<string, double> Gives, IReadOnlyDictionary<string, double> Costs, string? Loadout = null, double Hitpoints = 0,
    double BigHitsPerHour = 0, PlanFoodNeed? FoodHp = null)
{
    /// <summary>Enemy hits that missed the player per hour (an "evade attacks" task's measure).</summary>
    public double EvadesPerHour { get; init; }

    /// <summary>
    /// The same enemy with a loadout whose consumables (ammo, runes, potions) the bank has for at least an hour; null when this
    /// one's already are, or none was found. The planner takes the one faster in total time (supplies made counted).
    /// </summary>
    public PlanCombatSource? Stocked { get; init; }

    /// <summary>This is such a stocked variant: its loadout leaves out consumables the bank was short of.</summary>
    public bool BankSupplies { get; init; }

    /// <summary>The loadout was looked for because what you wear can't win the fight.</summary>
    public bool WornCannot { get; init; }

    /// <summary>How it gives its items: how often, and how many at once (null, or an item that isn't there: only the rate is known).</summary>
    public IReadOnlyDictionary<string, DropOdds>? Odds { get; init; }

    /// <summary>Hours until it has given this many, on average. Few of something that drops several at once take longer than the rate says.</summary>
    public double HoursFor(string itemId, double need)
    {
        double rate = Gives.GetValueOrDefault(itemId);
        if (!(rate > 0)) return double.PositiveInfinity;
        return Odds?.GetValueOrDefault(itemId) is { } odds && KillsPerHour > 0 ? odds.Kills(need, rate / KillsPerHour) / KillsPerHour : need / rate;
    }
}

/// <summary>
/// A fight's food: <see cref="PerHour"/> HP a hour from food (eaten items × <see cref="PlanFood.Hp"/>), and the food it was
/// simulated with (<see cref="Food"/>, worth <see cref="FoodItemHp"/> per item: the fallback when no other can be had).
/// </summary>
public sealed record PlanFoodNeed(double PerHour, string? Food, double FoodItemHp);

/// <summary>A combat food: HP one eaten item is worth (heal per food ÷ (1 − preservation chance)).</summary>
public sealed record PlanFood(string ItemId, double Hp);

/// <summary>A calculator row that produces an item.</summary>
public sealed record PlanProducer(string Skill, string RowId);

/// <summary>A stretch of a way to a level: the row to do until the skill has <see cref="ToXp"/>.</summary>
public sealed record PlanLeg(string RowId, double ToXp);

/// <summary>What the planner needs from the calculators and the rest of the tool.</summary>
public interface IPlanRates
{
    /// <summary>Display names, for step titles.</summary>
    string ItemName(string itemId);
    string SkillName(string skillKeyOrEntity);

    /// <summary>The skill entity ("MelvorBase:Smithing") of a calculator key, or null when unknown.</summary>
    string? SkillEntity(string skillKey);

    /// <summary>The skill's rows for a player with this XP (skill entity → XP): levels and unlocks follow it.</summary>
    IReadOnlyList<PlanRow> Rows(string skillKey, IReadOnlyDictionary<string, double> xp, IReadOnlyDictionary<string, string>? options = null);

    /// <summary>
    /// The fastest way to a level from this XP and bank, with the time to get what the bank is short of: which row, and the XP each
    /// stretch stops at (empty: none known; it may end short of the level).
    /// </summary>
    IReadOnlyList<PlanLeg> Route(string skillKey, double xp, int to, IReadOnlyDictionary<string, double> bank) => [];

    /// <summary>Calculator rows that give this item.</summary>
    IReadOnlyList<PlanProducer> Producers(string itemId);

    /// <summary>Hours to get one of this item from scratch by the fastest available way, or null when unknown.</summary>
    double? UnitHours(string itemId);

    /// <summary>Shop purchases, openables and upgrades that give the item, checked against a player with this XP.</summary>
    IReadOnlyList<PlanRecipe> Recipes(string itemId, IReadOnlyDictionary<string, double> xp) => [];

    /// <summary>
    /// XP per hour per skill at the best training spot for these combat skills, or null when none.
    /// <paramref name="progress"/> gets the search's (phase, done, total) while it runs.
    /// </summary>
    /// <summary>
    /// Enemies (in areas you can enter) that drop the item, with their rates (0 when your gear kills none), those likeliest to
    /// give it soon in other gear first; empty when none does.
    /// </summary>
    IReadOnlyList<PlanCombatSource> CombatSources(string itemId, Action<string, int, int>? progress, CancellationToken cancel);

    /// <summary>One of those with the best loadout you own for it (0 kills when none wins); null when it can't be looked for. A search takes seconds.</summary>
    PlanCombatSource? BestFight(string enemyId, Action<string, int, int>? progress, CancellationToken cancel) => null;
    /// <summary>
    /// The likeliest of these enemies (in areas you can enter) for a kill or damage task, each with the best loadout you own
    /// for the style and stance given (null: any). Only a few are searched (each search takes seconds).
    /// <paramref name="minHit"/>: a single-hit task: loadouts ranked by hits of at least that damage per hour.
    /// </summary>
    IReadOnlyList<PlanCombatSource> TaskFights(IReadOnlyList<string> enemies, string? style, string? stance, bool damage,
        Action<string, int, int>? progress, CancellationToken cancel, int? minHit = null) => [];

    /// <summary>
    /// Passive producers of the item at the plan's levels (<paramref name="xp"/>): Farming recipes on the plots the plan may
    /// use, the save's pastures; unavailable ones carry a hint (another animal in one pasture…).
    /// </summary>
    IReadOnlyList<PlanPassive> Passives(string itemId, IReadOnlyDictionary<string, double> xp) => [];

    /// <summary>Every combat food, with the HP one eaten item is worth (for picking what a fight eats).</summary>
    IReadOnlyList<PlanFood> Foods() => [];

    /// <summary>An Agility technique's name and level cap (null: unknown technique).</summary>
    (string Name, int Cap)? Technique(string techniqueId) => null;

    PlanCombatSpot? CombatXpPerHour(IReadOnlyList<string> skills, IReadOnlyDictionary<string, double> xp,
        Action<string, int, int>? progress, CancellationToken cancel);
}

/// <summary>
/// A stretch of one row between two levels. <see cref="BankInputs"/>: true when its inputs all came from the bank, false
/// when some were got for it (sub-steps), null when the row spends nothing. <see cref="Variant"/>: <see cref="PlanRow.Variant"/>.
/// <see cref="Gives"/> / <see cref="Costs"/>: what the stretch makes and spends (item id → quantity). <see cref="Reason"/>: why
/// the plan switched to it from the stretch before (null for the first, or when unknown).
/// </summary>
public sealed record PlanSegment(string Skill, string RowId, string Name, int FromLevel, int ToLevel, double XpPerHour, double Hours, double Actions,
    bool? BankInputs = null, string? Variant = null, IReadOnlyDictionary<string, double>? Gives = null, IReadOnlyDictionary<string, double>? Costs = null,
    string? Reason = null)
{
    /// <summary>The level its row opens at.</summary>
    public int LevelRequired { get; init; }

    /// <summary>The skill's XP when it ends (it can be part way through a level).</summary>
    public double ToXp { get; init; }

    /// <summary><see cref="PlanRow.Kept"/>.</summary>
    public double Kept { get; init; }

    /// <summary>Two quantity maps added up (null: none).</summary>
    public static IReadOnlyDictionary<string, double>? Plus(IReadOnlyDictionary<string, double>? a, IReadOnlyDictionary<string, double>? b)
    {
        if (a is null) return b;
        if (b is null) return a;
        var sum = new Dictionary<string, double>(a, StringComparer.Ordinal);
        foreach (var (k, v) in b) sum[k] = sum.GetValueOrDefault(k) + v;
        return sum;
    }
}

/// <summary>A skill's level before and after a step, and its XP when the step starts.</summary>
public sealed record PlanSkillChange(string Skill, int FromLevel, int ToLevel, double XpGained, double StartXp = 0);

/// <summary>
/// One goal worked out. <see cref="Missing"/>: inputs the bank didn't have (item → quantity); <see cref="Children"/>:
/// the steps an item goal needed first (its inputs). <see cref="Reached"/>: false when it got stuck (Notes say why).
/// </summary>
public sealed class PlanStep
{
    public required string GoalId { get; init; }
    public required string Title { get; set; }
    /// <summary>What the step is about, for links: an item (item goals), a calculator row (skill + row), a skill.</summary>
    public string? ItemId { get; init; }
    public string? Skill { get; init; }
    public string? RowId { get; init; }
    /// <summary>The training spot a combat goal used (<see cref="PlanCombatSpot.Key"/>), when the planner searched one.</summary>
    public string? CombatSpot { get; set; }
    /// <summary>The enemy an item step fights for its drops, and how many kills.</summary>
    public string? Enemy { get; set; }
    public double Kills { get; set; }
    /// <summary>The fight's searched best loadout (<see cref="PlanCombatSource.Loadout"/>); null: current gear.</summary>
    public string? FightLoadout { get; set; }
    /// <summary>Every enemy you can reach that drops the item (whether or not the step fights it).</summary>
    public List<string> DroppedBy { get; } = [];
    /// <summary>An item step's source (<see cref="ItemGoal.Sources"/> key) and every option, available first, fastest first.</summary>
    public string? Source { get; set; }
    public List<PlanSourceOption> Sources { get; } = [];
    public double Hours { get; set; }
    /// <summary>Of <see cref="Hours"/>: waiting on passive lanes (plots, pastures) to produce what the step needs.</summary>
    public double Wait { get; set; }
    /// <summary>A passive lane the step took its item from (<see cref="PlanPassive.Lane"/>).</summary>
    public string? Lane { get; set; }
    public bool Reached { get; set; } = true;
    public List<PlanSegment> Segments { get; } = [];
    public List<PlanSkillChange> Skills { get; } = [];
    public Dictionary<string, double> Consumed { get; } = new(StringComparer.Ordinal);
    public Dictionary<string, double> Produced { get; } = new(StringComparer.Ordinal);
    public Dictionary<string, double> Missing { get; } = new(StringComparer.Ordinal);
    public Dictionary<string, double> FromBank { get; } = new(StringComparer.Ordinal);
    /// <summary>Whitelisted items the step used (<see cref="PlanLists.Free"/>): not in <see cref="Consumed"/>, never missing.</summary>
    public Dictionary<string, double> Free { get; } = new(StringComparer.Ordinal);
    /// <summary>Currencies spent (shop purchases: GP), currency id → amount.</summary>
    public Dictionary<string, double> Currencies { get; } = new(StringComparer.Ordinal);
    /// <summary>An item step's quantity (its title's number).</summary>
    public double Quantity { get; set; }
    /// <summary>
    /// A fight shared by several combat goals (<see cref="CombatSchedule"/>): goal id → what this fight advances of it, in
    /// that goal's measure. Its hours are on the first of those goals in plan order; the others' steps have none.
    /// </summary>
    public Dictionary<string, double> Advances { get; } = new(StringComparer.Ordinal);
    public List<string> Notes { get; } = [];
    public List<PlanStep> Children { get; } = [];

    /// <summary>This step's hours with its children's.</summary>
    public double TotalHours => Hours + Children.Sum(c => c.TotalHours);
}

/// <summary>
/// A whole plan: the steps in order, total hours, each skill's level change over the plan, the shopping list
/// (inputs no step could make, with the hours to get each from scratch when known), the bank change and the whitelisted
/// items used (<see cref="PlanLists.Free"/>).
/// </summary>
public sealed record PlanResult(IReadOnlyList<PlanStep> Steps, double TotalHours, IReadOnlyList<PlanSkillChange> Skills,
    IReadOnlyList<PlanShoppingLine> Shopping, IReadOnlyDictionary<string, double> BankChange, IReadOnlyList<string> Notes,
    IReadOnlyDictionary<string, double>? Free = null, IReadOnlyDictionary<string, double>? Currencies = null,
    IReadOnlyList<PlanPassiveReport>? Passive = null, IReadOnlyList<PlanSkillChange>? Techniques = null);

public sealed record PlanShoppingLine(string ItemId, double Quantity, double? UnitHours);

/// <summary>
/// How far a plan run is: goals done of all, and inside the current goal a long search's phase ("training"…) and its
/// done/total (Phase "planning" with 0/0 between searches).
/// </summary>
public sealed record PlanProgress(int GoalsDone, int Goals, string Phase, int Done, int Total)
{
    /// <summary>The whole run's share done (0–1): goals done plus the current goal's inner share.</summary>
    public double Fraction => Goals == 0 ? 1 : Math.Min(1, (GoalsDone + (Total > 0 ? (double)Done / Total : 0)) / Goals);
}
