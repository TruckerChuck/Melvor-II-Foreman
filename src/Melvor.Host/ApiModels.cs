namespace Melvor.Host;

// Wire models. Must match ui/src/api/types.ts (serialized camelCase).

public sealed record ObjectRefDto(string Id, string Type, string Name, string? Icon);

public sealed record PriceDto(ObjectRefDto Currency, double Amount);

public sealed record ItemSummaryDto(
    string Id, string Type, string Name, string? Icon, string Category,
    PriceDto? SellsFor, long? Owned, bool? Found, IReadOnlyList<string> Tags,
    /// <summary>Where the item is obtained (skills, Combat, Bank, Shop, Quests), best first; never "used in".</summary>
    IReadOnlyList<string> ObtainedFrom,
    /// <summary>For pets: how the pet is obtained ("Per Woodcutting XP gained").</summary>
    string? PetHow = null,
    /// <summary>Structured attributes for the Items tab's advanced search (null for pets).</summary>
    ItemFacetsDto? Facets = null);

/// <summary>
/// What the advanced item search filters and sorts on, read straight from the item's capabilities.
/// Game-data only (no save): healing is the base value.
/// </summary>
public sealed record ItemFacetsDto(
    EquipFacetDto? Equip, ToolbeltFacetDto? Toolbelt, FoodFacetDto? Food,
    IReadOnlyList<LevelReqDto> Requires, IReadOnlyList<EffectFacetDto> Effects,
    /// <summary>Lowest skill level of any recipe that makes the item (crafting/gathering), per skill.</summary>
    IReadOnlyList<LevelReqDto> Makes,
    /// <summary>What the item's bonuses change (equipment, toolbelt, food), by label.</summary>
    IReadOnlyList<ModifierFacetDto> Modifiers);

/// <summary>A modifier on the item, by what it changes ("Turn interval"); Key is the lower-cased label.</summary>
public sealed record ModifierFacetDto(string Key, string Name);

/// <summary>An id with its display name (and icon), for filter options.</summary>
public sealed record NamedDto(string Id, string Name, string? Icon = null);

/// <summary>Equipment: slot type, 2-handed, weapon type/damage type/elements, and stat values by stat id.</summary>
public sealed record EquipFacetDto(
    NamedDto Slot, bool TwoHanded, NamedDto? WeaponType, NamedDto? DamageType, IReadOnlyList<NamedDto> Elements,
    string? AmmoType, IReadOnlyDictionary<string, double> Stats);

/// <summary>Toolbelt: the slot type it fits, that type's category (Potion, Tool, Helmet…), and the skills with such a slot.</summary>
public sealed record ToolbeltFacetDto(NamedDto SlotType, NamedDto? Category, IReadOnlyList<NamedDto> Skills);

/// <summary>Food: base healing, and where its bonus applies (Combat, Thieving, Agility) if it has one.</summary>
public sealed record FoodFacetDto(double BaseHealing, bool HasBonus, string? BonusIn);

/// <summary>An equipment stat the advanced search can filter/sort on (GET /api/item-stats).</summary>
/// <summary>Scale: shown value = raw × Scale (intervals in ms → seconds); Unit is shown after it ("s", "%", or empty).</summary>
public sealed record StatInfoDto(string Id, string Name, string Category, double Scale = 1, string Unit = "");

/// <summary>A skill level needed to equip the item (equipment or toolbelt).</summary>
public sealed record LevelReqDto(string SkillId, string Skill, int Level);

/// <summary>A combat effect the item names. Applies: it inflicts/grants it (on-hit, special attack), else it only modifies it (avoidance…).</summary>
public sealed record EffectFacetDto(string Id, string Name, string? Icon, bool Applies);

/// <summary>Bank tag (mostly skills) with its icon, for the item filter chips.</summary>
public sealed record TagDto(string Id, string Name, string Icon, int Count);

/// <summary>A readable effect line and the combat effects it names (icon + hover in the UI).</summary>
public sealed record EffectLineDto(string Text, IReadOnlyList<EffectRefDto> Refs);

public sealed record EffectRefDto(string Id, string Name, string? Icon, string Description, bool Positive);

public sealed record IndexEdgeDto(
    string Role, ObjectRefDto Source, ObjectRefDto Target, ObjectRefDto? Skill,
    double? Quantity, double? QuantityMax, double? Chance, string? Requirement,
    IReadOnlyList<InputDto>? Inputs, string? Unavailable,
    IReadOnlyList<IReadOnlyList<string>>? Locations,
    /// <summary>Item to open on Ctrl+click: the source itself if it's an item, else what the action makes.</summary>
    string? Jump);

public sealed record StatDto(string Id, string Name, string Category, double Value, string Text);

/// <summary>Equipment capability of an item: slot, requirements, stats, effects, special attacks.</summary>
public sealed record EquipmentDto(
    string Slot, string SlotName, IReadOnlyList<string> OccupiesSlots, string? Requirement,
    IReadOnlyList<StatDto> Stats, IReadOnlyList<EffectLineDto> Effects, IReadOnlyList<AttackDto> Attacks, string? AmmoType);

/// <summary>Toolbelt capability: slot, requirement, bonuses while equipped, and when a stackable item gets used up.</summary>
public sealed record ToolbeltDto(string Slot, string SlotName, string? Requirement, IReadOnlyList<EffectLineDto> Effects,
    bool Stackable, IReadOnlyList<string> UsedUp);

public sealed record AttackDto(string Id, string Name, double? Chance, IReadOnlyList<EffectLineDto> Lines);

/// <summary>LootFound of LootTotal: the different items it drops and how many the save has found (both null without a save, or when it never drops any).</summary>
public sealed record EnemySummaryDto(
    string Id, string Name, string? Icon, int Hitpoints, int CombatLevel,
    IReadOnlyList<string> Areas, IReadOnlyList<string> AttackStyles, int DropCount, int? LootFound = null, int? LootTotal = null);

public sealed record LevelDto(string Skill, int Level);

/// <summary>Found: whether the save has ever had the item (null: a currency, or no save).</summary>
public sealed record DropDto(ObjectRefDto Ref, double? Min, double? Max, double? Chance, bool Fixed, bool? Found = null);

/// <summary>An enemy drop the save has never found; Chance per kill (null: every kill).</summary>
public sealed record UnfoundDropDto(ObjectRefDto Item, double? Chance);

/// <summary>An enemy a mastery task can be done on, with the loot it drops that the save never found (null: no save).</summary>
public sealed record EligibleEnemyDto(
    string Id, string Name, string? Icon, int CombatLevel, int Hp, IReadOnlyList<string> Areas, IReadOnlyList<string> Styles, bool DungeonOnly,
    IReadOnlyList<UnfoundDropDto>? Unfound);

public sealed record PassiveDto(string Name, IReadOnlyList<EffectLineDto> Lines);

/// <summary>A combat area or dungeon. Dungeons: waves in order (last = boss), rewards on completion.</summary>
public sealed record AreaDto(
    string Id, string Kind, string Name, string Category, string? Difficulty, string? Requirement,
    IReadOnlyList<EffectLineDto> Effects, IReadOnlyList<AreaEnemyDto> Enemies,
    IReadOnlyList<WaveDto>? Waves, IReadOnlyList<DropDto>? Rewards);

public sealed record AreaEnemyDto(string Id, string Name, string? Icon, int CombatLevel, int Hitpoints);

public sealed record WaveDto(int Count, IReadOnlyList<WaveEnemyDto> Enemies, bool Boss);

public sealed record WaveEnemyDto(AreaEnemyDto Enemy, double Weight);

public sealed record EnemyDetailDto(
    string Id, string Name, string? Icon, int CombatLevel, IReadOnlyList<LevelDto> Levels,
    IReadOnlyList<StatDto> Stats, string? DamageType, string? Element, IReadOnlyList<string> AttackStyles,
    IReadOnlyList<AttackDto> Attacks, IReadOnlyList<PassiveDto> Passives, IReadOnlyList<DropDto> Drops,
    IReadOnlyList<IReadOnlyList<string>> Locations, string? Requirement,
    /// <summary>Set when its drops can't happen (only fought in dungeons).</summary>
    string? NoLoot,
    IReadOnlyList<string> Dungeons);

/// <summary>An equipment slot. Locked: what the save still needs to unlock it ("Crafting level 150"); null when open or no save.</summary>
public sealed record SlotDto(string Id, string Name, string FitsType, int X, int Y, string? Locked = null);

public sealed record EquippedDto(string Slot, ItemSummaryDto Item, int Quantity, bool Occupied);

public sealed record EquippableDto(ItemSummaryDto Item, string Type, IReadOnlyList<string> OccupiesSlots, IReadOnlyList<StatDto> Stats);

public sealed record EquipmentStateDto(
    IReadOnlyList<SlotDto> Slots, IReadOnlyList<EquippedDto> Equipped, IReadOnlyList<EquippableDto> Equippable,
    IReadOnlyDictionary<string, IReadOnlyList<EquippedDto>> Loadouts);

/// <summary>One thing an action consumes (item or currency). Cost: perAction | oneTime | upkeep.</summary>
public sealed record InputDto(ObjectRefDto Ref, double? Quantity, string Cost);

/// <summary>
/// Acquisition tree node (ui/src/api/types.ts AcquisitionNode). Kind: item | action | cycle |
/// seeAbove | more. Fields not used by a kind are omitted.
/// </summary>
public sealed record TreeNodeDto(
    string Kind, string Key, ObjectRefDto? Ref,
    double? Quantity, long? Owned, bool? Satisfied, string? Cost,
    ObjectRefDto? Skill, string? Requirement, double? Times, bool? Approximate, bool? Once,
    int? Hidden, string? Reason,
    IReadOnlyList<TreeNodeDto>? Children,
    IReadOnlyList<string>? Location, string? Item,
    TreePersonalDto? Personal = null);

/// <summary>
/// Phase 2 numbers on a tree node, from the calculators with the save's modifiers. Actions: rate of the
/// parent item, hours for the amount needed, availability, the calculator row. Both kinds: total hours
/// including inputs along the fastest available way (Partial: some inputs have no rate yet).
/// </summary>
public sealed record TreePersonalDto(
    double? PerHour, double? Hours, double? TotalHours, bool? Partial, bool? Available, bool? Best,
    string? CalcSkill, string? CalcRow,
    /// <summary>Available only after finishing quests you can complete from here (not yet done).</summary>
    bool? Quest = null);

/// <summary>A pet: how it is obtained and the bonuses it gives.</summary>
public sealed record PetInfoDto(string? How, IReadOnlyList<EffectLineDto> Effects);

public sealed record ItemDetailDto(
    string Id, string Type, string Name, string? Icon, string Category,
    PriceDto? SellsFor, long? Owned, bool? Found, string? Description,
    IReadOnlyList<IndexEdgeDto> Sources, IReadOnlyList<IndexEdgeDto> Uses, int? CycleGroup,
    EquipmentDto? Equipment,
    /// <summary>Skill/combat toolbelt items: the slot they fit and their bonuses while equipped.</summary>
    ToolbeltDto? Toolbelt,
    /// <summary>Openable items (chests, geodes…): what one opening gives (one table roll + guaranteed items).</summary>
    IReadOnlyList<DropDto>? Contents,
    /// <summary>Set for pets (type "Pet"): what the pet does and how it is obtained.</summary>
    PetInfoDto? Pet = null,
    /// <summary>Food items: healing and the bonuses while it is the selected food.</summary>
    FoodDto? Food = null,
    /// <summary>The quests that want it, also through what only a quest has you make (null: none do).</summary>
    IReadOnlyList<ItemQuestDto>? Quests = null);

/// <summary>
/// Food capability: base healing, HP per food eaten in combat with the save's bonuses (null without a save),
/// and the bonuses it gives while selected as food in <see cref="EffectsIn"/> (Combat, Thieving or Agility).
/// </summary>
public sealed record FoodDto(double BaseHealing, int? Healing, string? EffectsIn, IReadOnlyList<EffectLineDto> Effects);

public sealed record SyncStatusDto(
    string GameVersion, string? SaveReadAt, string? CharacterName, string State, string? Message, string? SaveId,
    string? ActiveSkill = null, string? ActiveAction = null, string? ActiveActionIcon = null, string? AppVersion = null,
    string? CombatStyle = null);

/// <summary>
/// GET /api/update: the running version against GitHub's latest release. <c>Enabled</c> is false for builds not
/// made from a release tag (no check is made). <c>CanAutoUpdate</c>: a newer release with a verifiable exe, and an
/// app that can run the updater.
/// </summary>
public sealed record UpdateInfoDto(
    string Current, bool Enabled, string? Latest, bool Available, string? Notes, string ReleaseUrl, string? PublishedAt,
    bool CanAutoUpdate, string? Error, string? InstallMode = null);

/// <summary>An in-app update (Linux): <c>idle</c>, <c>downloading</c>, <c>verifying</c>, <c>installing</c>, <c>restarting</c> or <c>failed</c>.</summary>
public sealed record UpdateProgressDto(string Phase, long Done, long Total, string? Error);

public sealed record SaveSummaryDto(
    string Id, string? CharacterName, string? Gamemode, string? SavedAt, string FileModifiedAt,
    int? TotalLevel, long? Gp, bool? IsDemo, int? Version, string? ActiveAction, string? ActiveSkill,
    string? Error);

public sealed record SaveListDto(string? SelectedId, IReadOnlyList<SaveSummaryDto> Saves);

public sealed record SelectSaveRequest(string Id);

/// <summary>
/// GET/PUT /api/paths: the game and save folders in use. *Custom: the player's own (null: automatic).
/// GameDirInUse: the folder the running app loaded its data from (null in setup mode); RestartNeeded when the
/// effective game folder differs from it. SaveCount: saves found in SaveDir.
/// </summary>
public sealed record GamePathsDto(
    string? GameDir, string? GameDirCustom, string? GameDirDetected, string? GameDirInUse, bool GameDirFound,
    string SaveDir, string? SaveDirCustom, string SaveDirDefault, int SaveCount,
    bool RestartNeeded, bool CanRestart, bool CanBrowse, string? Problem);

/// <summary>PUT /api/paths: null or blank means "find it automatically".</summary>
public sealed record GamePathsRequest(string? GameDir, string? SaveDir);

/// <summary>POST /api/paths/browse: which folder to ask for, and where the dialog starts.</summary>
public sealed record BrowseFolderRequest(string Kind, string? Start);

/// <summary>The picked folder; null when the dialog was cancelled.</summary>
public sealed record BrowseFolderDto(string? Path);

// ---------- Quests ----------

/// <summary>
/// One goal or requirement as "Before [chip ×Quantity] After"; Ref is null for plain text (Before only).
/// Or: joined to the previous part with "or" instead of "and". Jump: the item a non-item chip opens (a recipe's product).
/// </summary>
public sealed record QuestPartDto(string? Before, ObjectRefDto? Ref, double? Quantity, string? After, bool Or = false, string? Jump = null);

public sealed record QuestStepDto(string Id, string Description, string State, IReadOnlyList<QuestPartDto> Goals);

public sealed record QuestDto(
    string Id, string Name, string? Icon, string Category, string? Description, string State,
    string? Requirement, IReadOnlyList<QuestPartDto> Requirements, bool Completable, string? Blocker, IReadOnlyList<QuestStepDto> Steps);

// ---------- Live & Stats ----------

public sealed record LivePetDto(
    string Id, string Name, string? Icon, bool Obtained, double? ChancePerHour,
    /// <summary>Cumulative odds at the player's current total XP in the pet's skill: 1 − e^(−X/ScaleFactor).</summary>
    double? ChanceHave,
    /// <summary>Cumulative odds of still being dry: e^(−X/ScaleFactor).</summary>
    double? ChanceMissing,
    IReadOnlyList<EffectLineDto> Effects);

public sealed record LiveDto(
    string? EntityId, string EntityName, string? EntityIcon,
    string? ActionId, string? ActionName, string? ActionIcon, string Kind,
    string? Skill, int Level, double Xp, double? XpPerHour, double? HoursToNextLevel,
    string? ActivityNote, IReadOnlyList<ObjectRefDto> Loadout, IReadOnlyList<LivePetDto> Pets,
    CalcRowDto? Activity, IReadOnlyList<LiveOpenableDto> Openables,
    /// <summary>Combat: XP per hour for each skill the fight trains (Attack, Hitpoints, Prayer…), with levels and time to next.</summary>
    IReadOnlyList<LiveSkillXpDto>? SkillXp = null,
    /// <summary>Every skill's aurora with its save state (active / held first). Display only.</summary>
    IReadOnlyList<LiveAuroraDto>? Auroras = null,
    /// <summary>When the save file was last written (UTC, file time; the header timestamp is local time); the trained skill's aurora timer counts down from here.</summary>
    DateTime? SavedAt = null);

/// <summary>
/// A skill's aurora (RareBonusesEvent): Status "active" (bonuses on, a charge per minute of skilling), "held"
/// (rolled, waiting for the player to activate it) or "none". SecondsLeft: skilling time the held charges last;
/// SecondsToRoll: until the skill's 60 s timer next fires (it only runs while that skill is trained).
/// </summary>
public sealed record LiveAuroraDto(
    string Id, string Name, string? Icon, string Skill, string SkillName, string? SkillIcon,
    bool Unlocked, string? Requirement, string Status, int ChargesLeft, int Charges,
    double? SecondsLeft, double? SecondsToRoll, double ChancePerRoll, bool Training, IReadOnlyList<EffectLineDto> Bonuses);

/// <summary>One skill a combat fight trains: current level/XP, XP per hour and hours to the next level.</summary>
public sealed record LiveSkillXpDto(string Entity, string Name, string? Icon, int Level, double Xp, double XpPerHour, double? HoursToNextLevel);

/// <summary>An openable item with how many the player has opened (BankItemOpened statistic).</summary>
public sealed record LiveOpenableDto(
    string Id, string Name, string? Icon, double Opened, long Owned, IReadOnlyList<LiveOpenableDropDto> Drops);

/// <param name="Chance">Per opening (weight share of one table roll); null for AlwaysDrops (every opening).</param>
/// <param name="Found">Whether the game counts the item as found; null for non-item drops (currency).</param>
/// <param name="Expected">Expected quantity received over all openings so far.</param>
/// <param name="ChanceHave">Odds of having seen it at least once in that many openings: 1 − (1 − p)^n.</param>
/// <param name="ChanceMissing">Odds of still being dry: (1 − p)^n.</param>
public sealed record LiveOpenableDropDto(
    ObjectRefDto Ref, double? Min, double? Max, double? Chance, bool Fixed, bool? Found,
    double Expected, double ChanceHave, double ChanceMissing);

// ---------- Astrology nodes ----------

/// <summary>A node unlock requirement: readable label, met, and current/target for levels.</summary>
public sealed record AstroRequirementDto(string Label, bool? Met, double? Current, double? Target, bool Or);

/// <summary>
/// One astrology node. Group: minor path letter ("A".."D") or "Major". HoursToPoint: 0 when a free
/// point of this kind exists, else hours of studying until the next; null when none can come or the
/// rate is unknown. MinorNodesNeeded: major nodes only, minor nodes still to take first.
/// </summary>
public sealed record AstroNodeDto(
    string Id, string Name, string Kind, string Group, bool Taken, bool? RequirementsMet,
    IReadOnlyList<AstroRequirementDto> Requirements, IReadOnlyList<EffectLineDto> Effects, string? Description,
    double? HoursToPoint, int MinorNodesNeeded);

/// <summary>A constellation with its free node points (Ready: a point can be spent now; Blocked: points wait on requirements).</summary>
public sealed record AstroConstellationDto(
    string Id, string Name, string? Icon, int LevelRequired, bool Unlocked,
    double Knowledge, double KnowledgePerHour, double? KnowledgeToNextNode, double? HoursToNextNode,
    int MinorTaken, int MinorTotal, int MajorTaken, int MajorTotal, int MinorPoints, int MajorPoints,
    bool Ready, bool Blocked, IReadOnlyList<AstroNodeDto> Nodes,
    /// <summary>Minor node points not received yet: threshold, knowledge left, hours at the current rate.</summary>
    IReadOnlyList<AstroPointEtaDto> Upcoming);

/// <summary>A node point still to come: the Point-th knowledge threshold; MajorPoint when it also opens a major point.</summary>
public sealed record AstroPointEtaDto(int Point, double Start, double Knowledge, double Remaining, double? Hours, int? MajorPoint);

// ---------- Food ----------

/// <summary>
/// A combat food: Heal (HP one eaten item heals with the save's modifiers), Preservation (chance an eaten item is kept), Hp
/// (what one item is worth: Heal ÷ (1 − Preservation)), UnitHours (hours to make one from scratch along its fastest chain;
/// null: can't be made at the save's levels; 0: takes no time, e.g. bought with GP), HpPerHour (Hp ÷ UnitHours) and Chain
/// (that chain's steps, raw materials first). Bank: from the bank; BankCraft: the same with nothing planted, grown or ranched
/// (Farming and Ranching left out: crops and animal goods are the bank's stock only).
/// </summary>
public sealed record FoodRowDto(ObjectRefDto Item, int Heal, double Preservation, double Hp, double? UnitHours, double? HpPerHour,
    IReadOnlyList<FoodStepDto> Chain, FoodBankDto? Bank = null, FoodBankDto? BankCraft = null);

/// <summary>
/// A food from the bank (null without a save): InBank (already cooked), CanMake (more that the bank's ingredients make —
/// processing only, nothing gathered), Hours (processing time for those), HpPerHour (their HP ÷ Hours), Uses (bank items they
/// take) and LimitedBy (the item that runs out first, or can't be got from the bank at all; null when the food itself can't be made).
/// </summary>
public sealed record FoodBankDto(long InBank, long CanMake, double Hours, double? HpPerHour, IReadOnlyList<FoodUseDto> Uses, ObjectRefDto? LimitedBy);

/// <summary>A bank item a food's batch takes: how many, and how many the bank has.</summary>
public sealed record FoodUseDto(ObjectRefDto Item, double Quantity, long InBank);

/// <summary>One step of a food's chain: the item it makes, the skill (or Shop, Openables…) and action, how many one food takes, and the hours they take there.</summary>
public sealed record FoodStepDto(ObjectRefDto Item, string Group, string? GroupIcon, string Action, double Quantity, double Hours);

/// <summary>The Food list and the sources its chains were worked out with.</summary>
public sealed record FoodListDto(IReadOnlyList<FoodRowDto> Rows, IReadOnlyList<FoodSourceDto>? Sources = null);

/// <summary>
/// POST /api/food: the player's source list (Food → Sources), item id → source key (a group id such as
/// MelvorBase:Cooking or group:Shop, a way key way:&lt;SourceType&gt;|&lt;SourceId&gt;, "free", "none", or several joined by " &gt; ");
/// items not on it take their fastest way. Null: the default list (GET /api/food/sources/defaults).
/// </summary>
/// Groups: quick toggles for the Full chain only (From bank keeps the list): skill (MelvorBase:Farming, MelvorBase:Ranching)
/// → "fastest" / "free" / "none", over every cooking ingredient that comes from that skill.
public sealed record FoodRequestDto(IReadOnlyDictionary<string, string>? Sources, IReadOnlyDictionary<string, string>? Groups = null);

/// <summary>
/// An item of the foods' chains that can be got more than one way, or on the source list: UsedBy (foods whose chain has
/// it), Options (its ways, each skill's fastest first then that skill's single actions, then Free), Preset (its source on
/// the default list, null: fastest), Choice (its source on the list in effect, null: fastest), Used (the way taken, a way key; null: no way available), UsedGroup (its group
/// id, an option's Key), UsedName (its action), UnitHours (one unit that way) and Fallback (the chosen source has no available
/// way, so the fastest was taken). Used… are the Full chain's; Toggled: the skill whose quick toggle overrides the list here.
/// </summary>
public sealed record FoodSourceDto(ObjectRefDto Item, int UsedBy, IReadOnlyList<FoodSourceOptionDto> Options, string? Preset,
    string? Choice, string? Used, string? UsedGroup, string? UsedName, double? UnitHours, bool Fallback, string? Toggled = null);

/// <summary>
/// One source of an item: Key (group id or way key), Label, Group (the skill or place) and its icon, Way (a single action,
/// not a whole skill) and UnitHours (hours for one unit that way with every other item's source applied; null: not available).
/// </summary>
public sealed record FoodSourceOptionDto(string Key, string Label, string Group, string? GroupIcon, bool Way, double? UnitHours);

// ---------- Money making ----------

/// <param name="Target">What the row is: the enemy for combat, else the main item it sells (for the jump chip).</param>
/// <param name="Sells">Each sold item with its amount and GP per hour (final action), most GP first.</param>
public sealed record MoneyRowDto(string Id, string Name, string? Icon, string Skill, string SkillIcon, string? Detail,
    double RawGp, double SellGp, double ChainGp, ObjectRefDto? Target, IReadOnlyList<MoneyItemDto> Sells,
    /// <summary>"deadly": it can kill you when left running (see CalcRowDto.Risk).</summary>
    string? Risk = null);

public sealed record MoneyItemDto(ObjectRefDto Item, double PerHour, double GpPerHour);

public sealed record MoneyDto(IReadOnlyList<MoneyRowDto> Rows);

// ---------- Mastery ----------

/// <summary>One mastery skill in the list (GET /api/mastery): points and rank at a glance.</summary>
public sealed record MasterySkillDto(
    string Id, string Name, string? Icon,
    int Points, int PointsMax, int TotalPoints,
    string? Rank, int TasksDone, int TasksUnknown, int TasksTotal,
    /// <summary>Tasks that can be completed right now (an equip trigger for an item already in the bank).</summary>
    int TasksReady);

/// <summary>A mastery guild category (Novice/Easy/…): its base points and task tallies.</summary>
public sealed record MasteryCategoryDto(string Id, string Name, string? Icon, int BasePoints, int TaskCount, int Done);

/// <summary>
/// One requirement of a mastery task (its goal, condition or trigger) as "Label [Ref ×Quantity]",
/// with the saved/evaluated progress. Kind: goal | condition | trigger. Jump: the item a non-item
/// ref (a recipe, category…) produces, for bank comparison / Ctrl+click. Before/After: the text
/// around the ref, for "Kill [Chicken] ×10". Owned: how many of the item the bank holds. Progress/Max:
/// the goal's saved progress, or a countable condition's current value / target.
/// </summary>
public sealed record MasteryRequirementDto(
    string Kind, string Label, ObjectRefDto? Ref,
    double? Quantity, double? Progress, double? Max, bool? Met, string? Jump,
    string? Before, string? After, long? Owned,
    IReadOnlyList<MasteryPartDto> Extras, IReadOnlyList<MasteryPartDto> Conditions);

/// <summary>
/// A piece of a mastery requirement: "Before [Ref] After". Extras sit inline after the main ref
/// ("at [Lowtown District]", "using [Melee] style", "in under 2:07.9"); Conditions are the goal's own
/// conditions ("Enemy level 1–9", "Enemy uses [Ranged] style").
/// </summary>
public sealed record MasteryPartDto(string Label, string? Before, ObjectRefDto? Ref, string? After, string? Jump);

/// <summary>A mastery task: what it needs, how far along it is, and whether it is complete.</summary>
public sealed record MasteryTaskDto(
    string Id, string Name, string? Icon, string Category, int Points,
    IReadOnlyList<MasteryRequirementDto> Requirements,
    /// <summary>Complete | InProgress | NotStarted | Unknown (a condition can't be read yet).</summary>
    string State, double? Progress, double? Max,
    /// <summary>Can be completed right now: only an equip of an item already in the bank is left.</summary>
    bool Ready,
    /// <summary>A combat goal on enemies (kill, damage, evade…): the eligible enemies can be listed.</summary>
    bool HasEnemies = false,
    /// <summary>Eligible enemies that drop an item the save has never found.</summary>
    int EnemiesWithUnfound = 0,
    /// <summary>All that's left is equipping an item the bank holds, but you can't equip it yet: what it needs ("Defence level 60").</summary>
    string? EquipNeeds = null);

/// <summary>A mastery guild rank: how many points it needs, whether it is reached, and its rewards.</summary>
public sealed record MasteryRankDto(
    string Id, string Name, double PointPercentRequired, int PointsRequired, bool Reached,
    IReadOnlyList<EffectLineDto> Rewards);

public sealed record MasteryDto(
    string Id, string Name, string? Icon,
    IReadOnlyList<MasteryCategoryDto> Categories,
    IReadOnlyList<MasteryTaskDto> Tasks,
    IReadOnlyList<MasteryRankDto> Ranks,
    int Points, int PointsMax, int TotalPoints,
    string? CurrentRank, string? CurrentRankMax, string? NextRank,
    double? ProgressToNext,
    int TasksDone, int TasksUnknown, int TasksTotal,
    IReadOnlyList<string> UnknownConditions);
