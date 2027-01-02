// Draft API contract between Melvor.Host (C#) and the UI.
// Mirrors what the Core reverse index and save reader produce. Will be refined as Core lands,
// so UI code should import these types rather than redefine shapes.

/** Fully qualified game object id, e.g. "MelvorBase:CopperOre". */
export type ObjectId = string;

/**
 * Icon reference as it appears in game data: a res:// path without the scheme,
 * e.g. "Assets/Items/CopperOre.png" (also .svg/.jpg). The host serves it with the extension
 * replaced by .webp: `/icons/Assets/Items/CopperOre.webp`. Use `iconUrl()` from api/icons.ts.
 * Missing art falls back to "Assets/Icons/missing_artwork.png".
 */
export type IconPath = string;

export interface ObjectRef {
  id: ObjectId;
  /** Game object type, e.g. "Item", "ArtisanRecipe", "Enemy", "ShopPurchase". */
  type: string;
  name: string;
  icon?: IconPath;
}

export interface Price {
  currency: ObjectRef;
  amount: number;
}

export interface ItemSummary extends ObjectRef {
  type: "Item" | "Pet";
  /** Bank tab / category label shown in filters. */
  category: string;
  sellsFor?: Price;
  /** From the save: quantity in bank (0 if none). Undefined when no save is loaded. */
  owned?: number;
  /** From the save: item has ever been found (completion log). Undefined when no save is loaded. */
  found?: boolean;
  /** All bank tags (mostly skills), e.g. ["Smithing", "Combat"]. */
  tags?: string[];
  /** Where it is obtained (never where it is used): ["Woodcutting", "Farming", "Combat"…], best first. */
  obtainedFrom?: string[];
  /** For pets: how the pet is obtained, e.g. "Per Woodcutting XP gained". */
  petHow?: string;
  /** Structured attributes for the advanced search (equipment, toolbelt, food items; absent for pets). */
  facets?: ItemFacets;
}

/** An id with its display name (and icon), for filter options. */
export interface Named {
  id: string;
  name: string;
  icon?: IconPath;
}

/** What the Items tab's advanced search filters and sorts on (game data only; healing is the base value). */
export interface ItemFacets {
  equip?: EquipFacet;
  toolbelt?: ToolbeltFacet;
  food?: FoodFacet;
  /** Skill levels needed to equip/use it (highest per skill). */
  requires: LevelReq[];
  effects: EffectFacet[];
  /** Lowest skill level of any recipe that makes it (crafting/gathering), per skill. */
  makes: LevelReq[];
  /** What its bonuses change ("Turn interval", "Enemy respawn interval"…). */
  modifiers: ModifierFacet[];
}

/** A modifier by what it changes; key is the lower-cased name. */
export interface ModifierFacet {
  key: string;
  name: string;
}

export interface EquipFacet {
  /** Equipment type (Helmet, Weapon, Ring…). */
  slot: Named;
  twoHanded: boolean;
  weaponType?: Named;
  damageType?: Named;
  elements: Named[];
  ammoType?: string;
  /** Stat id → value; "PowerRating"/"ProtectionRating" are the summed ratings. */
  stats: Record<string, number>;
}

export interface ToolbeltFacet {
  slotType: Named;
  /** Potion, Tool, Helmet, Utility item… */
  category?: Named;
  /** Skills that have a toolbelt slot of this type. */
  skills: Named[];
}

export interface FoodFacet {
  baseHealing: number;
  hasBonus: boolean;
  /** Where the bonus applies: Combat, Thieving, Agility. */
  bonusIn?: string;
}

export interface LevelReq {
  skillId: string;
  skill: string;
  level: number;
}

/** A combat effect the item names. applies: it inflicts/grants it; otherwise it only modifies it (avoidance…). */
export interface EffectFacet {
  id: string;
  name: string;
  icon?: IconPath;
  applies: boolean;
}

/** An equipment stat the advanced search can filter/sort on (GET /api/item-stats). */
export interface StatInfo {
  id: string;
  name: string;
  category: string;
  /** Shown value = raw × scale (intervals: ms → seconds). */
  scale: number;
  /** Shown after the value: "s", "%" or "". */
  unit: string;
}

export interface TagInfo {
  id: string;
  name: string;
  icon: IconPath;
  count: number;
}

/** A combat effect (Bleed, Stun…) with a description generated from game data. */
export interface EffectRef {
  id: string;
  name: string;
  icon?: IconPath;
  description: string;
  positive: boolean;
}

/** A readable effect line; `refs` are effects named in the text (shown with icon + hover). */
export interface EffectLine {
  text: string;
  refs: EffectRef[];
}

export type EdgeRole =
  | "produces"
  | "rewards"
  | "consumes"
  | "requires"
  | "drops"
  | "sells"
  | "unlocks"
  | "equips"
  | "other";

/** One reverse-index edge: `source` relates to `target` with `role`. */
export interface IndexEdge {
  role: EdgeRole;
  source: ObjectRef;
  target: ObjectRef;
  /** Skill the action belongs to, if any (e.g. Mining). */
  skill?: ObjectRef;
  quantity?: number;
  /** Upper end when the quantity is a range (quantity is then the lower end). */
  quantityMax?: number;
  /** Drop/success chance in [0, 1], if the pattern has one. */
  chance?: number;
  /** Level or other requirement text, already formatted for display. */
  requirement?: string;
  /** For sources: what one action costs (items and currencies). */
  inputs?: InputRef[];
  /** Set when the game data has this source but the game can't use it (reason for display). */
  unavailable?: string;
  /** Where the source is in the game: ["Combat", "Green Mangroves", "Mangrove Mantis"] (one per place). */
  locations?: string[][];
  /** Item to open on Ctrl+click (the source if it is an item, else what the action makes). */
  jump?: ObjectId;
}

export interface Stat {
  id: string;
  name: string;
  /** Stat category, e.g. "Melee Attack Bonus". */
  category: string;
  value: number;
  /** Formatted like the game: "+17", "+5%", "2.4s". */
  text: string;
}

export interface Attack {
  id: string;
  name: string;
  chance?: number;
  lines: EffectLine[];
}

export interface EquipmentInfo {
  slot: string;
  slotName: string;
  occupiesSlots: string[];
  requirement?: string;
  stats: Stat[];
  /** Readable effects: "On hit: 5% chance to inflict Bleed on the target". */
  effects: EffectLine[];
  attacks: Attack[];
  ammoType?: string;
}

/** Toolbelt capability: the slot it fits, bonuses while equipped, when a stackable item is used up. */
export interface ToolbeltInfo {
  slot: string;
  slotName: string;
  requirement?: string;
  effects: EffectLine[];
  stackable: boolean;
  /** "10% chance per item gained (Herblore)". */
  usedUp: string[];
}

/** Food: base healing, HP per food in combat with your bonuses, and the bonuses while it is your selected food. */
export interface FoodInfo {
  baseHealing: number;
  /** Combat, with your save's healing bonuses (absent without a save). */
  healing?: number;
  /** Skill whose food slot the effects apply in (Combat, Thieving, Agility). */
  effectsIn?: string;
  effects: EffectLine[];
}

export interface InputRef {
  ref: ObjectRef;
  quantity?: number;
  /** perAction unless paid once, as upkeep, or as an optional automation fee. */
  cost?: CostKind;
}

export interface ItemDetail extends ItemSummary {
  description?: string;
  /** Edges where this item is the product/drop/reward ("how do I get it"). */
  sources: IndexEdge[];
  /** Edges where this item is consumed/required/equipped ("what is it used for"). */
  uses: IndexEdge[];
  /** Set when the item is part of a production cycle (strongly connected component). */
  cycleGroup?: number;
  /** Present for gear. */
  equipment?: EquipmentInfo;
  /** Present for skill/combat toolbelt items (skill gear, potions, utilities). */
  toolbelt?: ToolbeltInfo;
  /** Present for food. */
  food?: FoodInfo;
  /** The quests that want it, also through what only a quest has you make. */
  quests?: { quest: ObjectRef; text: string; done: boolean }[];
  /** Openable items: what one opening gives (one roll on the table + guaranteed items). */
  contents?: Drop[];
  /** Present for pets: what the pet does and how it is obtained. */
  pet?: PetInfo;
}

export interface PetInfo {
  /** How the pet is obtained, e.g. "Per Woodcutting XP gained". */
  how?: string;
  /** The bonuses the pet gives. */
  effects: EffectLine[];
}

export interface EnemySummary {
  id: string;
  name: string;
  icon?: IconPath;
  hitpoints: number;
  combatLevel: number;
  areas: string[];
  attackStyles: string[];
  dropCount: number;
  /** Different items it drops, and how many of them the save has found. Absent: no save, or it never drops any. */
  lootFound?: number;
  lootTotal?: number;
}

export interface Drop {
  ref: ObjectRef;
  min?: number;
  max?: number;
  /** Per kill, table chance × weight share. Undefined for fixed drops (always). */
  chance?: number;
  fixed: boolean;
  /** Whether the save has ever had the item. Absent: a currency, or no save. */
  found?: boolean;
}

export interface EnemyDetail {
  id: string;
  name: string;
  icon?: IconPath;
  combatLevel: number;
  levels: { skill: string; level: number }[];
  stats: Stat[];
  damageType?: string;
  element?: string;
  attackStyles: string[];
  attacks: Attack[];
  passives: { name: string; lines: EffectLine[] }[];
  drops: Drop[];
  locations: string[][];
  requirement?: string;
  /** Set when its drops can never happen (only fought in dungeons). */
  noLoot?: string;
  /** Dungeons it appears in (no loot there). */
  dungeons: string[];
}

export interface AreaEnemy {
  id: string;
  name: string;
  icon?: IconPath;
  combatLevel: number;
  hitpoints: number;
}

/** Combat area or dungeon. Dungeons: waves in order (last is the boss) and the completion reward. */
export interface AreaInfo {
  id: string;
  kind: "area" | "dungeon";
  name: string;
  /** "Combat Areas", "Slayer Zones", "Standard Dungeons"… */
  category: string;
  difficulty?: string;
  /** Entry requirement, e.g. "Bought Silver Slayer Permit". */
  requirement?: string;
  /** Area effects and passives. */
  effects: EffectLine[];
  enemies: AreaEnemy[];
  waves?: { count: number; enemies: { enemy: AreaEnemy; weight: number }[]; boss: boolean }[];
  rewards?: Drop[];
}

export interface SlotInfo {
  id: ObjectId;
  name: string;
  /** Equipment type this slot accepts (items whose equipment.slot equals it). */
  fitsType: string;
  x: number;
  y: number;
  /** What the save still needs to unlock this slot ("Crafting 150"); absent when open or no save. */
  locked?: string;
}

export interface EquippedEntry {
  slot: ObjectId;
  item: ItemSummary;
  quantity: number;
  /** Slot blocked by a two-handed item in another slot. */
  occupied: boolean;
}

export interface Equippable {
  item: ItemSummary;
  /** Equipment type, matched against SlotInfo.fitsType. */
  type: string;
  /** Other slots this item blocks (two-handed weapons → Offhand). */
  occupiesSlots: string[];
  stats: Stat[];
}

export interface EquipmentState {
  slots: SlotInfo[];
  equipped: EquippedEntry[];
  equippable: Equippable[];
  loadouts: Record<string, EquippedEntry[]>;
}

/** How a consumed input relates to its action: paid per action, once, or as ongoing upkeep. */
export type CostKind = "perAction" | "oneTime" | "upkeep" | "automation";

/**
 * Acquisition tree for "how do I get X", built by the host (GET /api/items/{id}/tree).
 * Items list the ways to get them; actions list their inputs, already scaled to the need.
 */
/**
 * Phase 2 numbers on a tree node (calculators with the save's modifiers). Actions: rate of the parent
 * item, own hours for the amount needed, availability, calculator row; best = the fastest available
 * way of its item. Items and actions: total hours including inputs along the fastest available way.
 */
export interface TreePersonal {
  perHour?: number;
  hours?: number;
  totalHours?: number;
  /** Some inputs have no rate yet (shop, combat, quests): the total leaves them out. */
  partial?: boolean;
  available?: boolean;
  best?: boolean;
  calcSkill?: string;
  calcRow?: string;
  /** Open only after quests you can complete from here (not done yet). */
  quest?: boolean;
}

export type AcquisitionNode =
  | {
      kind: "item";
      key: string;
      /** Item, or a Currency (leaf). */
      ref: ObjectRef;
      /** Amount needed at this point of the tree. */
      quantity: number;
      owned?: number;
      /** Your bank covers this amount (the branch is still shown in full). */
      satisfied?: boolean;
      /** Set when this input is paid once / as upkeep rather than per action. */
      cost?: CostKind;
      personal?: TreePersonal;
      children?: AcquisitionNode[];
    }
  | {
      /** One way to get the parent item; "group" stands for several ways of the same skill (best one shown). */
      kind: "action" | "group";
      key: string;
      ref: ObjectRef;
      skill?: ObjectRef;
      requirement?: string;
      /** Times the action is needed; expected value when approximate. */
      times?: number;
      /** Chance or quantity range involved. */
      approximate?: boolean;
      /** Can only be done once (quests). */
      once?: boolean;
      /** Group nodes: how many ways the group has. */
      hidden?: number;
      /** Breadcrumb of the (best) way: ["Hunting", "Bushlands", "Wild Chicken"]. */
      location?: string[];
      /** The item this way produces (for listing all ways in a popup). */
      item?: ObjectId;
      personal?: TreePersonal;
      children?: AcquisitionNode[];
    }
  /** Revisiting an item already on the current path: rendered as a link, never expanded. */
  | { kind: "cycle"; key: string; ref: ObjectRef; quantity?: number; owned?: number; satisfied?: boolean; personal?: TreePersonal }
  /** Item already expanded elsewhere in this tree: rendered as a link to it. */
  | { kind: "seeAbove"; key: string; ref: ObjectRef; quantity?: number; owned?: number; satisfied?: boolean; personal?: TreePersonal }
  /** Alternatives left out (hidden > 0) or a depth/size limit reached. */
  | { kind: "more"; key: string; hidden?: number; reason?: string; item?: ObjectId };

export interface TreeOptions {
  quantity: number;
  alternatives: number;
  depth: number;
  /** Quest rewards as ways to get items. */
  quests: boolean;
  /** Optional automation fees (Farming's Wine). */
  automation: boolean;
  /** Collapse ways of the same skill into one node. */
  group: boolean;
  /** Leave out ways you can't do yet (needs the tool running with a save). */
  available: boolean;
}

export interface EquipmentSlot {
  id: ObjectId;
  name: string;
  /** Empty-slot silhouette icon. */
  icon?: IconPath;
}

export interface EquippedItem {
  slot: ObjectId;
  item: ItemSummary;
  quantity: number;
}

export interface Loadout {
  id: string;
  name: string;
  equipped: EquippedItem[];
}

/**
 * GET/PUT /api/paths: the game and save folders in use. *Custom: the player's own (undefined: automatic).
 * gameDirInUse: the folder the running app loaded its data from (undefined in setup mode); restartNeeded when the
 * folder to use differs from it. saveCount: saves found in saveDir. 404 from the CLI host (no folder settings).
 */
export interface GamePaths {
  gameDir?: string;
  gameDirCustom?: string;
  gameDirDetected?: string;
  gameDirInUse?: string;
  gameDirFound: boolean;
  saveDir: string;
  saveDirCustom?: string;
  saveDirDefault: string;
  saveCount: number;
  restartNeeded: boolean;
  canRestart: boolean;
  canBrowse: boolean;
  problem?: string;
}

/** PUT /api/paths: null or blank means "find it automatically". */
export interface GamePathsRequest {
  gameDir: string | null;
  saveDir: string | null;
}

export interface SyncStatus {
  gameVersion: string;
  /** ISO timestamp of the last save read, or undefined if no save is loaded. */
  saveReadAt?: string;
  characterName?: string;
  /**
   * noSave: no save files at all. selectSave: several saves and none chosen yet (show the picker).
   * reading: chosen save not loaded yet. synced / error: last read ok / failed.
   * setup: the game wasn't found or its data can't be read; only GET/PUT /api/paths work (message says why).
   */
  state: "noSave" | "selectSave" | "synced" | "reading" | "error" | "setup";
  message?: string;
  /** Id of the selected save (uuid from save_<uuid>.sav). */
  saveId?: string;
  /** Skill/entity the character is training, e.g. "Woodcutting" or "Combat". */
  activeSkill?: string;
  /** Active action, e.g. "Oak Tree" (the enemy name in combat). */
  activeAction?: string;
  activeActionIcon?: IconPath;
  /** The app's version ("0.2.0"; "0.0.0-dev" for builds not made from a release tag). Missing from the CLI host. */
  appVersion?: string;
  /** The save's combat style from its weapon and selected stance: "Melee", "Ranged" or "Magic" (top bar cat). */
  combatStyle?: string;
}

/**
 * GET /api/update: the running version against GitHub's latest release. Called only while the "Check for updates"
 * setting is on. POST /api/update/apply hands the update to the updater, which closes and restarts the app.
 */
export interface UpdateInfo {
  current: string;
  /** False for dev builds (and the CLI): no check was made. */
  enabled: boolean;
  latest?: string;
  available: boolean;
  /** Release notes (GitHub markdown). */
  notes?: string;
  releaseUrl: string;
  publishedAt?: string;
  /** A newer release with a SHA-256 to verify against, and an app that can run the updater. */
  canAutoUpdate: boolean;
  error?: string;
  /**
   * How this app installs an update: "inApp" (it downloads the new version, progress via /api/update/progress, then
   * restarts). Absent: this copy can't update itself (the releases page only).
   */
  installMode?: "inApp";
}

/** A running in-app update (Linux). */
export interface UpdateProgress {
  phase: "idle" | "downloading" | "verifying" | "installing" | "restarting" | "failed";
  done: number;
  total: number;
  error?: string;
}

/** One save slot, from its header only. GET /api/saves. */
export interface SaveSummary {
  id: string;
  characterName?: string;
  gamemode?: string;
  /** In-game save timestamp (ISO). */
  savedAt?: string;
  /** File modification time (ISO); the game rewrites the active save every few seconds. */
  fileModifiedAt: string;
  totalLevel?: number;
  gp?: number;
  isDemo?: boolean;
  version?: number;
  /** What the character was doing, e.g. "Oak Tree" in "Woodcutting". */
  activeAction?: string;
  activeSkill?: string;
  /** Set when the header could not be read. */
  error?: string;
}

export interface SaveList {
  selectedId?: string;
  saves: SaveSummary[];
}

// ---------- Calculators (Phase 2) ----------

export interface ModifierEntryInfo {
  kind: string;
  source: string;
  value: number;
  /** Set when the entry exists but isn't counted (condition/scaling we can't evaluate). */
  notCounted?: string;
}

export interface ModifierPartInfo {
  stat: string;
  total: number;
  entries: ModifierEntryInfo[];
}

export interface StatBreakdownInfo {
  name: string;
  value: number;
  formula: string;
  parts: ModifierPartInfo[];
}

export interface ItemRateInfo {
  item: ObjectRef;
  perHour: number;
  chance: number;
  quantity: number;
  when: string;
  /** Name of a weighted roll this item is one outcome of (e.g. anvil collectables); shown as one block. */
  pool?: string;
  /** This item's share of its pool's outcomes (0–1). */
  share?: number;
}

export interface CalcProgressRate {
  target: ObjectRef;
  perAction: number;
  perHour: number;
  level: number;
  cap: number;
  /** Hours to the next level; absent at the cap or without a save. */
  hoursToNext?: number | null;
  note: string;
}

export interface CalcColumn {
  key: string;
  label: string;
  /** seconds (value in ms), percent, number, int, hours */
  format: "seconds" | "percent" | "number" | "int" | "hours";
  sortable: boolean;
  /** Highlight the best unlocked row by this column. */
  primary: boolean;
}

export interface CalcRow {
  id: string;
  name: string;
  icon?: IconPath;
  /** Location, category, type…: a sub-label, or the section header when the table groups rows. */
  group?: string;
  /** Extra sub-label (shown under the name; e.g. the trap used). */
  detail?: string;
  /** Worst single hit vs auto-eat: safe, careful or deadly (absent: can't be hit). */
  risk?: "safe" | "careful" | "deadly";
  /** Objects shown as small icons next to the name (e.g. the trap). */
  tags?: ObjectRef[];
  /** XP given to something other than the skill (agility techniques). */
  progress?: CalcProgressRate[];
  levelRequired: number;
  requirement?: string;
  unlocked: boolean;
  values: Record<string, number | null | undefined>;
  /** Items (and currencies) gained per hour. */
  items: ItemRateInfo[];
  /** Ingredients spent per hour. */
  costs: ItemRateInfo[];
  breakdown: StatBreakdownInfo[];
}

export interface CalcOption {
  key: string;
  label: string;
  choices: ObjectRef[];
  selected?: string;
  noneLabel?: string;
  /** A single "on" choice shown as a checkbox labelled `label`. */
  toggle?: boolean;
  /** Tooltip explaining the option (e.g. what it does, why it is locked). */
  hint?: string;
}

export interface CalcTable {
  skill: string;
  name: string;
  icon: IconPath;
  level: number;
  modifierCount: number;
  read: string[];
  notYetRead: string[];
  notes: string[];
  notModelled: string[];
  columns: CalcColumn[];
  options: CalcOption[];
  rows: CalcRow[];
  /** Show rows in sections by their group (area). */
  groupRows?: boolean;
  /** Health and auto-eat for skills that can hit the player. */
  survival?: CalcSurvival;
  /** The skill's toolbelt slots (the save's items and every item that fits). */
  toolbelt?: SimSlot[];
}

export interface CalcSurvival {
  maxHp: number;
  threshold: number;
  /** Lowest HP between hits without auto-eat firing: a hit this big or bigger can kill. */
  autoEatHp: number;
  food?: ObjectRef;
}

export interface CalcSkill {
  key: string;
  name: string;
  icon: IconPath;
  level: number;
}

// ---------- Quests ----------

export interface QuestStep {
  id: string;
  description: string;
  state: "Inactive" | "Active" | "Complete";
  /** Goals and costs: "Kill [Sea Griffin] ×10", "Give [Sea Griffin Arrow] ×100". */
  goals: QuestPart[];
}

/** "before [ref ×quantity] after"; plain text when ref is absent. */
export interface QuestPart {
  before?: string;
  ref?: ObjectRef;
  quantity?: number;
  after?: string;
  /** Joined to the previous part with "or". */
  or?: boolean;
  /** Item a non-item chip (recipe, purchase) opens on Ctrl+click. */
  jump?: string;
}

// ---------- Live & Stats ----------

export interface LivePet {
  id: string;
  name: string;
  icon?: IconPath;
  obtained: boolean;
  /** Drop odds per hour for the activity you're doing now (only the matching pet). */
  chancePerHour?: number;
  /** Cumulative odds at your current total XP in this skill: 1 − e^(−X/ScaleFactor). */
  chanceHave?: number;
  /** Cumulative odds of still being dry: e^(−X/ScaleFactor). */
  chanceMissing?: number;
  /** What the pet does. */
  effects: EffectLine[];
}

export interface LiveState {
  entityId?: string;
  entityName: string;
  entityIcon?: IconPath;
  actionId?: string;
  actionName?: string;
  actionIcon?: IconPath;
  /** "idle" when the save has no active action (only the collections are filled). */
  kind: "skill" | "combat" | "other" | "idle";
  skill?: string;
  level: number;
  xp: number;
  xpPerHour?: number;
  hoursToNextLevel?: number;
  activityNote?: string;
  loadout: ObjectRef[];
  pets: LivePet[];
  activity?: CalcRow;
  /** Every openable item, most opened first. */
  openables: LiveOpenable[];
  /** Combat: XP per hour for each skill the fight trains, fastest first. */
  skillXp?: LiveSkillXp[];
  /** Every skill's aurora with its save state, active / held first. Display only. */
  auroras?: LiveAurora[];
  /** When the save was written (ISO, UTC); the trained skill's aurora timer counts down from here. */
  savedAt?: string;
}

/**
 * A skill's aurora (timed rare bonus). "active": bonuses on, one charge per minute of skilling;
 * "held": rolled, waiting for you to activate it in game; "none": nothing rolled yet.
 */
export interface LiveAurora {
  id: string;
  name: string;
  icon?: IconPath;
  skill: string;
  skillName: string;
  skillIcon?: IconPath;
  /** Requirements met, so it can roll. */
  unlocked: boolean;
  requirement?: string;
  status: "active" | "held" | "none";
  chargesLeft: number;
  charges: number;
  /** Skilling time the held charges last, from the save. */
  secondsLeft?: number;
  /** Until the skill's 60 s timer next fires (it only runs while that skill is trained). */
  secondsToRoll?: number;
  chancePerRoll: number;
  /** This is the skill being trained right now. */
  training: boolean;
  bonuses: EffectLine[];
}

/** One skill a combat fight trains (Attack, Hitpoints, Prayer…). */
export interface LiveSkillXp {
  entity: string;
  name: string;
  icon?: IconPath;
  level: number;
  xp: number;
  xpPerHour: number;
  hoursToNextLevel?: number;
}

/** An openable item (chest, geode, bird nest…) with how many you have opened. */
export interface LiveOpenable {
  id: string;
  name: string;
  icon?: IconPath;
  /** Times opened (BankItemOpened statistic). */
  opened: number;
  /** How many are in the bank now. */
  owned: number;
  drops: LiveOpenableDrop[];
}

export interface LiveOpenableDrop {
  ref: ObjectRef;
  min?: number;
  max?: number;
  /** Per opening (share of one table roll). Undefined for fixed drops (every opening). */
  chance?: number;
  fixed: boolean;
  /** Whether the game counts the item as found; undefined for currency. */
  found?: boolean;
  /** Expected quantity received over all openings so far. */
  expected: number;
  /** Odds of having seen it at least once by now: 1 − (1 − p)^n. */
  chanceHave: number;
  /** Odds of still being dry: (1 − p)^n. */
  chanceMissing: number;
}

// ---------- Astrology nodes ----------

/** A node unlock requirement ("Hitpoints 80"), checked against the save. */
export interface AstroRequirement {
  label: string;
  met?: boolean;
  /** Countable requirements (levels): your value and the target. */
  current?: number;
  target?: number;
  /** Joined to the previous requirement with "or". */
  or: boolean;
}

export interface AstroNode {
  id: string;
  name: string;
  kind: "Minor" | "Major";
  /** Minor path letter ("A".."D") or "Major". */
  group: string;
  taken: boolean;
  requirementsMet?: boolean;
  requirements: AstroRequirement[];
  effects: EffectLine[];
  description?: string;
  /** 0: a free point of this kind exists now; else hours of studying to the next one. Undefined: none can come / rate unknown. */
  hoursToPoint?: number;
  /** Major nodes: minor nodes still to take before the next major point. */
  minorNodesNeeded: number;
}

export interface AstroConstellation {
  id: string;
  name: string;
  icon?: IconPath;
  levelRequired: number;
  unlocked: boolean;
  knowledge: number;
  knowledgePerHour: number;
  knowledgeToNextNode?: number;
  hoursToNextNode?: number;
  minorTaken: number;
  minorTotal: number;
  majorTaken: number;
  majorTotal: number;
  /** Free node points (reached − taken). */
  minorPoints: number;
  majorPoints: number;
  /** A free point can be spent on a node whose requirements are met. */
  ready: boolean;
  /** Points are free but every node they could buy waits on requirements. */
  blocked: boolean;
  nodes: AstroNode[];
  /** Minor node points not received yet, in order. */
  upcoming: AstroPointEta[];
}

/** A node point still to come: the point-th knowledge threshold. */
export interface AstroPointEta {
  /** 1-based threshold number (of minorTotal). */
  point: number;
  /** Previous threshold: where this point's stretch starts. */
  start: number;
  /** Total knowledge the point needs. */
  knowledge: number;
  /** Knowledge still to gain. */
  remaining: number;
  /** Hours from now at the current knowledge rate; undefined when locked. */
  hours?: number;
  /** The major point (1-based) this threshold makes possible, if any. */
  majorPoint?: number;
}

// ---------- Money making ----------

/** The quickest way to get an item; deadly: it can kill you when left running. */
export interface NextSource {
  from: ObjectRef;
  skill?: ObjectRef;
  /** Hours for one, from scratch. */
  hours?: number;
  deadly: boolean;
}

/** A toolbelt item that makes a skill better. Gains are shares: 0.1 = 10% more an hour. */
export interface NextTool {
  skill: string;
  skillRef: ObjectRef;
  slot: string;
  item: ObjectRef;
  replaces?: ObjectRef;
  owned: number;
  usedUp: boolean;
  xpGain: number;
  gpGain: number;
  source?: NextSource;
  /** Gets used up and has to be made first: the hours to make what an hour uses. */
  makeHours?: number;
  /** False: making it takes longer than it saves. */
  paysOff: boolean;
  /** You had some and used them all. */
  ranOut: boolean;
}

export interface NextLevel {
  skill: string;
  skillRef: ObjectRef;
  level: number;
  /** The fastest way there, materials counted. */
  hours: number;
  /** The clearly faster training it opens. */
  train?: { action: string; xp: number; was: string; xpNow: number };
  /** Toolbelt items it lets you get, best first. */
  items: NextTool[];
}

/** Something to get first for a stretch of a route; hours: for all of them. */
export interface RouteGet {
  item: ObjectRef;
  quantity: number;
  hours: number;
  source?: NextSource;
}

export interface RouteLeg {
  row: ObjectRef;
  from: number;
  to: number;
  actions: number;
  /** With getting its materials first. */
  hours: number;
  get: RouteGet[];
}

/** What something is still needed for; quantity missing: no set number. */
export interface KeepReason {
  kind: "goal" | "quest" | "make" | "build" | "guild" | "use";
  text: string;
  quantity?: number;
}

/** A pile in the bank. backHours: what getting it again costs you; goldHours: earning its gold the best way you have. */
interface BankPile {
  item: ObjectRef;
  quantity: number;
  owned: number;
  gold: number;
  backHours?: number;
  goldHours?: number;
}

/** What a goal of the Planner takes from the bank. guild: its tasks are counted for the guild already. */
export interface SellGoal {
  name: string;
  guild: boolean;
  items: { item: string; quantity: number }[];
}

/** POST /api/sell, with what the Planner's goals take */
export interface SellOrKeep {
  gold: number;
  bestGp: number;
  bestRow?: string;
  sell: (BankPile & { why: string; note?: string })[];
  /** Nothing in the game uses these yet. */
  later: { item: ObjectRef; quantity: number; gold: number }[];
  keep: (BankPile & { why: KeepReason[] })[];
}

/** GET /api/calc/{skill}/route?to= */
export interface SkillRoute {
  from: number;
  to: number;
  hours: number;
  /** The part of hours spent on materials the bank is short of. */
  getHours: number;
  needsItems: boolean;
  /** The level the bank gets you to, when nothing after it can be kept up. */
  stuck?: number;
  /** It goes on with what you're doing now: something faster would save under 5 minutes. */
  stays: boolean;
  legs: RouteLeg[];
}

export interface NextTask {
  id: string;
  name: string;
  points: number;
  hours: number;
  progress?: number;
  max?: number;
  how?: string;
  /** A level still ahead that it needs. */
  opensAt?: number;
  /** The rest of the way does it, or enough of it that nothing is left. */
  along?: boolean;
  /** For one done with the skill's own actions: which one, how often, and what of its count that does (the tasks before it did the rest). */
  row?: string;
  times?: number;
  left?: number;
}

export interface NextRank {
  skill: string;
  skillRef: ObjectRef;
  rank: string;
  pointsNeeded: number;
  /** Absent: too few of its tasks can be timed. */
  hours?: number;
  xpGain: number;
  gpGain: number;
  rewards: string[];
  tasks: NextTask[];
  /** The level to train to on the way, for the tasks it opens, and how many of `hours` that takes. */
  trainTo?: number;
  trainHours: number;
}

export interface NextShop {
  purchase: ObjectRef;
  skillRef: ObjectRef;
  cost: number;
  xpGain: number;
  gpGain: number;
  paybackHours?: number;
}

/** GET /api/next */
export interface WhatNext {
  wear: NextTool[];
  get: NextTool[];
  levels: NextLevel[];
  ranks: NextRank[];
  shop: NextShop[];
}

export interface AwayNow {
  name: string;
  icon?: IconPath;
  activity: string;
  /** How long it lasts: less than asked when outOf runs out first. */
  hours: number;
  kills?: number;
  /** Finished dungeon runs, in a dungeon. */
  runs?: number;
  skills: { skill: ObjectRef; fromLevel: number; toLevel: number; xp: number }[];
  items: { item: ObjectRef; quantity: number }[];
  outOf?: ObjectRef;
  deadly: boolean;
  /** Why there is no estimate. */
  note?: string;
  /** In a fight: how many you have of outOf, how many the whole time takes, and whether that's the ammo you're wearing (not the bank). */
  outOfHave?: number;
  outOfNeed?: number;
  worn?: boolean;
  /** How long the prayer points last, when that's less than the fight (it goes on without them). */
  prayerHours?: number;
}

/** GET /api/away */
export interface Away {
  hours: number;
  now?: AwayNow;
  best: { id: string; name: string; icon?: IconPath; skill: ObjectRef; skillKey: string; levelRequired: number; hours: number; runsOut: boolean; xp: number; gp: number; actionsPerHour: number }[];
}

export interface GearSource {
  from: ObjectRef;
  skill?: ObjectRef;
  role: string;
  chance?: number;
  perHour?: number;
  needs?: string;
  available: boolean;
  deadly: boolean;
}

export interface GearItem {
  item: ObjectRef;
  owned: number;
  worn: boolean;
  requirement?: string;
  effects: string[];
  usedUp: boolean;
  sources: GearSource[];
  moreSources: number;
}

/** GET /api/calc/{skill}/gear: a toolbelt slot; sameAs: the slot before it that takes the same items. */
export interface GearSlot {
  id: string;
  name: string;
  locked?: string;
  sameAs?: string;
  items: GearItem[];
}

export interface MoneyRow {
  id: string;
  name: string;
  icon?: IconPath;
  skill: string;
  skillIcon: IconPath;
  detail?: string;
  /** Currency gained directly per hour (Thieving, combat GP drops). */
  rawGp: number;
  /** Item drops × shop price per hour (the final action only). */
  sellGp: number;
  /** Selling the main product counting the whole production chain from scratch. */
  chainGp: number;
  /** The enemy (combat) or the main item sold (skilling): where the action chip jumps to. */
  target?: ObjectRef;
  /** Items sold, most GP per hour first. */
  sells: MoneyItem[];
  /** "deadly": it can kill you when left running. */
  risk?: "safe" | "careful" | "deadly";
}

export interface MoneyItem {
  item: ObjectRef;
  perHour: number;
  gpPerHour: number;
}

export interface Money {
  rows: MoneyRow[];
}

// ---------- Food ----------

/** A combat food ranked by HP restored per hour of making it from scratch (its whole chain at your levels). */
export interface FoodRow {
  item: ObjectRef;
  /** HP one eaten item heals in combat, with your modifiers. */
  heal: number;
  /** Chance an eaten item is kept (0–1). */
  preservation: number;
  /** What one item is worth: heal ÷ (1 − preservation). */
  hp: number;
  /** Hours to make one along its fastest chain; absent: can't be made at your levels; 0: takes no time (bought). */
  unitHours?: number;
  /** hp ÷ unitHours. */
  hpPerHour?: number;
  /** The chain's steps, raw materials first, the food last. */
  chain: FoodStep[];
  /** From the bank (absent without a save). */
  bank?: FoodBank;
  /** From the bank, crafting only: nothing planted, grown or ranched (crops and animal goods are the bank's stock only). */
  bankCraft?: FoodBank;
}

/** A food from the bank: cooked already, and how many more its ingredients make (processing only, nothing gathered). */
export interface FoodBank {
  inBank: number;
  canMake: number;
  /** Processing time for canMake. */
  hours: number;
  /** HP of canMake ÷ hours. */
  hpPerHour?: number;
  /** Bank items those take. */
  uses: { item: ObjectRef; quantity: number; inBank: number }[];
  /** The item that runs out first (or can't be got from the bank); absent when the food itself can't be made. */
  limitedBy?: ObjectRef;
}

export interface FoodStep {
  item: ObjectRef;
  /** Skill name, or Shop / Openables / Upgrades. */
  group: string;
  groupIcon?: IconPath;
  action: string;
  /** How many of this item one food takes. */
  quantity: number;
  /** Hours this step takes for one food. */
  hours: number;
}

export interface FoodList {
  rows: FoodRow[];
  /** The Sources table: chain items with more than one way to get them, and every item on the list. */
  sources?: FoodSource[];
}

/**
 * A source key: a skill or place id (MelvorBase:Cooking, group:Shop), one action (way:<SourceType>|<SourceId>),
 * "free" (taken as given), "none" (not available: bank only), or several joined by " > " (tried in order).
 * "fastest": not on the list.
 */
export type FoodSourceKey = string;

/** POST /api/food: the player's source list (item id → source key); absent: the default list. */
export interface FoodRequest {
  sources?: Record<string, FoodSourceKey>;
  /** Quick toggles, Full chain only: skill id → "fastest" | "free" | "none" for every cooking ingredient from it. */
  groups?: Record<string, string>;
}

/** An item of the food chains and where it is got from. */
export interface FoodSource {
  item: ObjectRef;
  /** Foods whose chain has it (0: on the list but in no chain now). */
  usedBy: number;
  /** Each skill or place (its fastest way), then that skill's single actions when it has several. */
  options: FoodSourceOption[];
  /** Its source on the default list (absent: fastest). */
  preset?: FoodSourceKey;
  /** Its source on the list in effect (absent: fastest). */
  choice?: FoodSourceKey;
  /** The way taken (a way key), its group (an option key), its action and the hours for one unit. */
  used?: FoodSourceKey;
  usedGroup?: FoodSourceKey;
  usedName?: string;
  unitHours?: number;
  /** The chosen source has no available way (locked, level too low): the fastest was taken instead. */
  fallback: boolean;
  /** The skill whose quick toggle overrides the list for this item (Full chain only). */
  toggled?: string;
}

export interface FoodSourceOption {
  key: FoodSourceKey;
  label: string;
  /** The skill or place (Cooking, Shop…) and its icon. */
  group: string;
  groupIcon?: string;
  /** A single action of a skill, not the whole skill. */
  way: boolean;
  /** Hours for one unit this way, with every other item's source applied (absent: not available). */
  unitHours?: number;
}

export interface Quest {
  id: string;
  name: string;
  icon?: IconPath;
  category: string;
  description?: string;
  state: "Unstarted" | "InProgress" | "Completed" | "Claimed";
  requirement?: string;
  /** The same requirements as chips. */
  requirements: QuestPart[];
  /** Can be finished with what's unlocked now (levels, areas, purchases — not the bank). */
  completable: boolean;
  /** What stops it (the first step/task/level in the way), when not completable. */
  blocker?: string;
  steps: QuestStep[];
}

export interface SkillCalc<T> {
  skill: string;
  level: number;
  xp: number;
  modifierCount: number;
  /** Modifier sources read from the save. */
  read: string[];
  /** Caveats about read sources (e.g. a guild rank that may be higher). */
  notes: string[];
  /** Modifier sources in the game not read from the save yet (numbers may be off by these). */
  notYetRead: string[];
  /** Mechanics of this skill not modelled yet. */
  notModelled: string[];
  rows: T[];
}

// ---------- Simulators (Phase 2) ----------

export interface SimSkill {
  key: string;
  name: string;
  icon: IconPath;
  level: number;
}

export interface SimChoice {
  item: ObjectRef;
  /** In the bank (absent without a save). */
  owned?: number;
}

export interface SimAction {
  id: string;
  name: string;
  icon?: IconPath;
  group?: string;
  levelRequired: number;
  unlocked: boolean;
  /** Hunting: traps that fit (name includes the bank count), preferred bait, trapless possible, best trap owned. */
  traps?: SimChoice[];
  bait?: ObjectRef;
  trapless?: boolean;
  defaultTrap?: string;
  /** Combat: the save's slayer masters whose current task is this enemy (a dungeon: one of its waves'). */
  slayerTasks?: SlayerTaskInfo[];
}

export interface SimSlot {
  id: string;
  name: string;
  /** Position in the game's toolbelt grid. */
  x: number;
  y: number;
  current?: ObjectRef;
  choices: SimChoice[];
  /** How many of the saved item are equipped (stackable consumables). */
  quantity?: number;
  /** What the save still needs to unlock this slot ("Bought Combat Toolbelt"); absent when open or no save. */
  locked?: string;
}

export interface SimFood {
  item: ObjectRef;
  healing: number;
  owned: number;
  bonus?: string;
}

export interface SimSetup {
  skill: string;
  name: string;
  icon: IconPath;
  level: number;
  xp: number;
  takesDamage: boolean;
  actions: SimAction[];
  toolbelt: SimSlot[];
  savedFood?: ObjectRef;
  foods: SimFood[];
}

/** A rare thing: expected per hour (calculator), times seen in the save, times in the last run. */
export interface SimTarget {
  id: string;
  name: string;
  icon?: IconPath;
  kind: string;
  perHour?: number;
  found?: number;
  inRun?: number;
}

export type SimStopKind = "hours" | "level" | "supplies" | "event";

export interface SimRequest {
  action: string;
  toolbelt?: Record<string, string | null>;
  food?: string;
  foodCount?: number;
  trap?: string;
  trapless: boolean;
  bait: boolean;
  unlimited: boolean;
  stopKind: SimStopKind;
  stopValue: number;
  stopTarget?: string;
  seed?: number;
  /** Combat simulator: the shared loadout's gear and fighting setup. */
  combat?: CombatRequest;
}

export interface SimAmount {
  item: ObjectRef;
  total: number;
  /** Per hour of the run; for a consumable that ran out, per hour of the time it lasted. */
  perHour: number;
  expected?: number;
  /** Spent rows: the hour the last one was used (it ran out mid-run). */
  ranOutAt?: number;
}

export interface SimResult {
  hours: number;
  actions: number;
  xpGained: number;
  xpPerHour: number;
  expectedXpPerHour?: number;
  startLevel: number;
  endLevel: number;
  stopReason: string;
  hitCap: boolean;
  wallMs: number;
  gained: SimAmount[];
  spent: SimAmount[];
  counters: { name: string; total: number; perHour: number }[];
  log: { hours: number; kind: string; text: string; ref?: ObjectRef }[];
  targets: SimTarget[];
  survival?: CalcSurvival;
  food?: ObjectRef;
  foodAtStart?: number;
}

// ---------- Combat calculator (Phase 3) ----------

export interface CombatRequest {
  equipment?: Record<string, string>;
  stance?: string;
  spell?: string;
  prayers?: string[];
  food?: string;
  imbuement?: string;
  /** Count every enemy as a slayer task ("on a Slayer task" bonuses apply); off: only the save's current tasks. */
  slayerTask?: boolean;
}

/** A slayer master's current task on an enemy (from the save). */
export interface SlayerTaskInfo {
  master: ObjectRef;
  progress: number;
  length: number;
}

export interface CombatChoice {
  item: ObjectRef;
  sub?: string;
}

export interface CombatSetup {
  levels: Record<string, number>;
  stance?: string;
  stances: ObjectRef[];
  spell?: string;
  spells: CombatChoice[];
  prayers: string[];
  prayerChoices: CombatChoice[];
  prayerSlots: number;
  food?: string;
  foods: CombatChoice[];
  imbuement?: string;
  imbuements: CombatChoice[];
  /** Every stance; sub = its style id. */
  allStances: CombatChoice[];
}

/** A combat effect the player can apply (from gear, prayers, imbuement, astrology…). */
export interface CombatEffectInfo {
  text: string;
  when: string;
  chance: number;
  onSelf: boolean;
  sources: string[];
  icon?: IconPath;
}

export interface CombatStatLine {
  name: string;
  value: string;
  hint?: string;
}

export interface CombatEnemyRow {
  id: string;
  name: string;
  icon?: IconPath;
  area?: string;
  combatLevel: number;
  hp: number;
  values: Record<string, number | null | undefined>;
  risk?: "safe" | "careful" | "deadly";
  drops: ItemRateInfo[];
  breakdown: StatBreakdownInfo[];
  enemyAttacks: string[];
  /** Rates come from a seeded tick-by-tick run (effects, ward, armour breaking…). */
  simulated: boolean;
  notes: string[];
  used: ItemRateInfo[];
  enemyEffects: string[];
  /** Item drops the save has never found (undefined without a save; empty for dungeon-only enemies). */
  unfound?: UnfoundDrop[];
  /** The save's slayer masters whose current task is this enemy (undefined: none). */
  slayerTasks?: SlayerTaskInfo[];
}

/** An enemy drop the save has never found. */
export interface UnfoundDrop {
  item: ObjectRef;
  /** Chance per kill; undefined: every kill. */
  chance?: number;
}

/** An enemy a combat mastery task can be done on. */
export interface EligibleEnemy {
  id: string;
  name: string;
  icon?: IconPath;
  combatLevel: number;
  hp: number;
  areas: string[];
  /** Attack stances it uses. */
  styles: string[];
  /** Only fought in dungeons: drops no loot. */
  dungeonOnly: boolean;
  /** Undefined without a save. */
  unfound?: UnfoundDrop[];
}

export interface CombatResult {
  setup: CombatSetup;
  offence: CombatStatLine[];
  defence: CombatStatLine[];
  effects: { item: ObjectRef; lines: EffectLine[] }[];
  playerEffects: CombatEffectInfo[];
  playerAttacks: string[];
  survival?: CalcSurvival;
  columns: CalcColumn[];
  enemies: CombatEnemyRow[];
  notModelled: string[];
  computeMs: number;
}

/** "Find the best loadout" for one enemy or dungeon. */
export interface OptimizeRequest {
  target: string;
  combat?: CombatRequest;
  scope: "owned" | "reachable";
  includeRare: boolean;
  /** Slot → item kept as is (null: keep the slot empty); combat toolbelt slots as "tb:" + slot. */
  pinned?: Record<string, string | null>;
  stance?: string;
  style?: string;
  toolbelt?: Record<string, string | null>;
  /** Best of the unlocked ones (pinned "pr:<i>" / "imb" keys are kept), the fighting setup's, or none. */
  prayers: "search" | "keep" | "none";
  imbuement: "search" | "keep" | "none";
  /** Only toolbelt items that are never used up. */
  nonConsumableToolbelt: boolean;
  /** Pinned spell: the only one tried ("" = no spell); omitted = any unlocked one. */
  spell?: string;
}

export interface OptimizeCandidate {
  equipment: Record<string, string>;
  items: ObjectRef[];
  stance: ObjectRef;
  spell?: ObjectRef;
  toolbelt: Record<string, string>;
  toolbeltItems: ObjectRef[];
  prayers: ObjectRef[];
  imbuement?: ObjectRef;
  killsPerHour: number;
  dungeonsPerHour: number;
  xpPerHour: number;
  damageTakenPerHour: number;
  foodPerHour: number;
  ammoPerHour: number;
  deathsPerHour: number;
  prayerPointsPerHour: number;
  used: ItemRateInfo[];
  notOwned: ObjectRef[];
}

export interface OptimizeResult {
  best: OptimizeCandidate[];
  screened: number;
  simulated: number;
  ms: number;
  notes: string[];
}

/**
 * "Where do I train these skills fastest" (POST /api/combat/train): a background search over every enemy you can
 * fight (with Slayer: only tasks a master you unlocked can give), ranked by the summed XP/h of `skills`.
 */
export interface TrainRequest {
  skills: string[];
  combat?: CombatRequest;
  scope: "owned" | "reachable";
  includeRare: boolean;
  pinned?: Record<string, string | null>;
  toolbelt?: Record<string, string | null>;
  prayers: "search" | "none";
  imbuement: "search" | "none";
  nonConsumableToolbelt: boolean;
  /** How many of the best screened enemies get the full simulated search (default 12). */
  simulate?: number;
}

export interface TrainSpot {
  enemy: ObjectRef;
  area?: string;
  combatLevel: number;
  /** Slayer masters that can give this enemy as a task (that you unlocked). */
  masters: ObjectRef[];
  /** The chosen skills' XP per hour, simulated. */
  xpPerHour: number;
  /** The same by the screening formulas. */
  screenXpPerHour: number;
  /** XP per hour of every skill the fight trains (Prayer included). */
  xpBySkill: Record<string, number>;
  best: OptimizeCandidate;
  alternative?: OptimizeCandidate;
}

/**
 * A background job's status (POST /api/combat/optimize, POST /api/combat/sim, POST /api/combat/all; polled with GET …/{jobId}, cancelled
 * with DELETE): phase, done of total within the phase, fraction of the whole job (0–1), hours simulated (combat
 * simulation), the result once finished.
 */
export interface JobStatus<T> {
  jobId: string;
  /** "fighting": All enemies, done of total fights; "planning": Planner, done of total goals; "training": the Planner's training-spot search. */
  phase: "starting" | "screening" | "simulating" | "fighting" | "planning" | "training" | "optimizing" | "done";
  done: number;
  total: number;
  fraction: number;
  elapsedMs: number;
  finished: boolean;
  error?: string;
  result?: T;
  hours: number;
}

/** "Find loadouts" for one Slayer master: the combat setup (food, levels); always items you own, locked slots kept empty. */
export interface SlayerMasterRequest {
  master: string;
  combat?: CombatRequest;
}

/**
 * An enemy a Slayer master can give. `locked`: why you can't fight it now (the game still gives it). With a loadout:
 * its share of the mix (kills/h, the hardest single hit it can deal, deaths/h, HP lost/h).
 */
export interface SlayerEnemy {
  enemy: ObjectRef;
  area?: string;
  combatLevel: number;
  locked?: string;
  killsPerHour: number;
  maxHit: number;
  deathsPerHour: number;
  damageTakenPerHour: number;
}

/**
 * The best loadout of one group (style × prayers × consumable toolbelt items) for a master's whole task mix, ranked by
 * Slayer XP/h; rates are the long-run average over the master's tasks (one kill of each enemy in turn). `xpBySkill`
 * includes Prayer. `gold`: Gold Pieces dropped; `sellGp`: what the other drops sell for; `used[].when`: "ammo" | "rune" |
 * "consumable". `best` is null when nothing fights the mix (`note` says why).
 */
export interface SlayerLoadout {
  style: string;
  prayers: boolean;
  consumables: boolean;
  best?: OptimizeCandidate;
  note?: string;
  slayerXpPerHour: number;
  xpBySkill: Record<string, number>;
  killsPerHour: number;
  goldPerHour: number;
  sellGpPerHour: number;
  slayerCoinsPerHour: number;
  food?: ObjectRef;
  foodPerHour: number;
  damageTakenPerHour: number;
  prayerPointsPerHour: number;
  used: ItemRateInfo[];
  deathsPerHour: number;
  maxHit: number;
  maxHitEnemy?: ObjectRef;
  enemies: SlayerEnemy[];
}

/** A master you unlocked: the enemies it gives (blocked ones left out) and its loadouts so far (12 when `done`). */
export interface SlayerMaster {
  master: ObjectRef;
  slayerLevel: number;
  enemies: SlayerEnemy[];
  blocked: ObjectRef[];
  loadouts: SlayerLoadout[];
  done: boolean;
}

/** One master's loadout search. */
export interface SlayerStatus {
  jobId: string;
  phase: "starting" | "searching" | "done";
  /** Loadout searches done of total (12). */
  done: number;
  total: number;
  elapsedMs: number;
  master: SlayerMaster;
  finished: boolean;
  error?: string;
}

export interface TrainStatus {
  jobId: string;
  phase: "starting" | "screening" | "simulating" | "done";
  done: number;
  total: number;
  elapsedMs: number;
  spots: TrainSpot[];
  notes: string[];
  finished: boolean;
  error?: string;
  considered: number;
  skipped: number;
  screened: number;
  simulated: number;
}

// ---------- Mastery ----------

export interface MasterySkill {
  id: string;
  name: string;
  icon?: IconPath;
  points: number;
  pointsMax: number;
  totalPoints: number;
  /** Current rank name (lower bound when some tasks can't be checked yet). */
  rank?: string;
  tasksDone: number;
  tasksUnknown: number;
  tasksTotal: number;
  /** Tasks that can be completed right now (an equip trigger for an item already in the bank). */
  tasksReady: number;
}

export interface MasteryCategory {
  id: string;
  name: string;
  icon?: IconPath;
  basePoints: number;
  taskCount: number;
  done: number;
}

/** One requirement of a mastery task (goal, condition or trigger) with its saved progress. */
export interface MasteryRequirement {
  kind: "goal" | "condition" | "trigger";
  /** Readable text, e.g. "Craft Stone Gear Melee Weapons ×500". */
  label: string;
  /** The object the requirement names (item for find/equip, recipe/category for craft). */
  ref?: ObjectRef;
  quantity?: number;
  progress?: number;
  max?: number;
  /** Whether the requirement is met/complete (undefined = can't be read yet). */
  met?: boolean;
  /** Item a non-item ref (recipe, category…) produces, for bank comparison / Ctrl+click. */
  jump?: string;
  /** The label split around the ref's name, for "Kill [Chicken] ×10". */
  before?: string;
  after?: string;
  /** How many of the item (or the item it jumps to) the bank holds. */
  owned?: number;
  /** Inline after the main ref: "[Melee Weapons]", "at [Lowtown District]", "using [Melee] style", "in under 2:07.9". */
  extras: MasteryPart[];
  /** The goal's own conditions: "Enemy level 1–9", "Enemy uses [Ranged] style". */
  conditions: MasteryPart[];
}

/** A piece of a mastery requirement: "before [ref] after". */
export interface MasteryPart {
  label: string;
  before?: string;
  ref?: ObjectRef;
  after?: string;
  jump?: string;
}

export interface MasteryTask {
  id: string;
  name: string;
  icon?: IconPath;
  category: string;
  points: number;
  requirements: MasteryRequirement[];
  state: "Complete" | "InProgress" | "NotStarted" | "Unknown";
  progress?: number;
  max?: number;
  /** Can be completed right now: only an equip of an item already in the bank is left. */
  ready: boolean;
  /** A combat goal on enemies (kill, damage, evade…): its eligible enemies can be listed. */
  hasEnemies: boolean;
  /** Eligible enemies that drop an item the save has never found. */
  enemiesWithUnfound: number;
  /** All that's left is equipping an item the bank holds, but you can't equip it yet: what it needs ("Defence level 60"). */
  equipNeeds?: string;
}

export interface MasteryRank {
  id: string;
  name: string;
  pointPercentRequired: number;
  pointsRequired: number;
  reached: boolean;
  rewards: EffectLine[];
}

export interface Mastery {
  id: string;
  name: string;
  icon?: IconPath;
  categories: MasteryCategory[];
  tasks: MasteryTask[];
  ranks: MasteryRank[];
  points: number;
  pointsMax: number;
  totalPoints: number;
  currentRank?: string;
  currentRankMax?: string;
  nextRank?: string;
  /** Fraction of the way to the next rank (1 at the top rank). */
  progressToNext?: number;
  tasksDone: number;
  tasksUnknown: number;
  tasksTotal: number;
  /** Condition kinds not read from the save yet (keeps ranks a range). */
  unknownConditions: string[];
}

// ---------- Help ----------

/** A help entry as written in a help file: just the text, or the text with its target, title and side. null removes it. */
/**
 * One entry of a help file (ui/src/help/en.json or a user's help.<lang>.json). hover: a one-line hint shown on hover /
 * focus; tip: the help-mode bubble (≤ 160 chars), more: its longer explanation; screen: the screen it belongs to (a
 * key of $screens); text: the old single field, split into tip + more. A string is { text }; null removes the entry.
 */
export type HelpEntryRaw =
  | string
  | {
      text?: string;
      title?: string;
      target?: string;
      side?: "top" | "bottom" | "left" | "right";
      hover?: string;
      tip?: string;
      more?: string;
      screen?: string;
      level?: "basic" | "advanced";
    }
  | null;

/** A help file's "$screens" entry: the per-screen guide (layered like entries; null removes it). */
export type HelpScreenRaw = { title?: string; about?: string } | null;

/** GET /api/help/{lang}: the user's help.<lang>.json, where it was found and its entries (404 when there is none). */
export interface HelpOverride {
  path: string;
  /** Keys starting with "$" are comments, except "$screens" (a Record<string, HelpScreenRaw>). */
  entries: Record<string, HelpEntryRaw>;
}

// ---------- Planner ----------

/**
 * One goal of a plan (POST /api/plan). Kind "level": skill (calculator key) to target, by method (fastest: the
 * calculator's own way; xprate: the most XP per hour, materials not counted; chosen: the fastest of rows;
 * selfsufficient: what plans from before 1.5.4 call fastest); "action": a calculator row count times; "item": quantity of an item
 * (useBank: what the bank holds counts); "combat": skills (entity ids) to target, xpPerHour from a training spot (or
 * none: the planner searches); "note": a checklist line. group/groupLabel: the Mastery Guild task it came from.
 */
export interface PlanGoal {
  id: string;
  kind: "level" | "action" | "item" | "combat" | "kill" | "technique" | "note";
  skill?: string;
  target?: number;
  method?: "fastest" | "selfsufficient" | "xprate" | "chosen";
  rows?: string[];
  rowId?: string;
  rowName?: string;
  count?: number;
  item?: string;
  quantity?: number;
  /** Item, level and action goals: count what the bank holds (default true); off: planned from scratch. */
  useBank?: boolean;
  skills?: string[];
  xpPerHour?: Record<string, number>;
  /** The training spot a combat goal was added from (shown in the Planner; the host uses xpPerHour). */
  spot?: TrainSpot;
  /** Enemies whose fights use the best loadout you own instead of the current gear (plan-wide). */
  bestLoadout?: string[];
  /** Item goals: item → the source to get it by (a PlanSource key or "buy"), at any depth; others take the fastest. */
  sources?: Record<string, string>;
  /** Calculator key → its options for the goal's steps (hunting: "trap:<type>", "traps", "bait"); others use the defaults. */
  options?: Record<string, Record<string, string>>;
  /** Action goals: count is of the items made, not the actions (a brew makes several potions). */
  outputs?: boolean;
  /** Action goals: count is of the steps completed, not the actions (a shield takes several). */
  steps?: boolean;
  /** Item goals of guild tasks: only what this skill gives counts (a calculator key, or "combat"), not what the bank holds. */
  from?: string;
  /** Kill goals (combat mastery tasks): the eligible enemies; the planner fights the one done soonest. */
  enemies?: string[];
  /** Kill goals: only this combat style / attack stance (ids), when the task names them. */
  style?: string;
  stance?: string;
  /** Kill goals: count kills (default), damage dealt, hits of at least `minHit` damage, or enemy hits evaded. */
  measure?: "kills" | "damage" | "hits" | "evades";
  /** Kill goals measured in "hits": the least damage one hit must deal to count. */
  minHit?: number;
  /** This goal's own Overnight friendly / fight supplies (its tab's Goal settings); missing: the plan's. */
  overnight?: boolean;
  fightSupplies?: boolean;
  /** Technique goals: the Agility technique (id) to bring to `target`. */
  technique?: string;
  text?: string;
  label?: string;
  group?: string;
  groupLabel?: string;
  /** The guild task it is for. */
  task?: string;
  /** Of an action goal: how many have to count for that task, when not every action does (count is the actions it takes). */
  counts?: number;
}

export interface PlanSegment {
  skill: string;
  row: ObjectRef;
  fromLevel: number;
  toLevel: number;
  xpPerHour: number;
  hours: number;
  actions: number;
  /** true: the stretch ran on the bank's own inputs; false: its inputs were got for it (sub-steps); absent: it spends none. */
  bankInputs?: boolean;
  /** The row without the toolbelt's consumables (potions, tools). */
  noPotion?: boolean;
  /** What this stretch makes and spends. */
  makes?: PlanQuantity[];
  uses?: PlanQuantity[];
  /** Why the plan switched to this stretch from the one before ("Thug unlocks at level 44"); absent for the first. */
  reason?: string;
  /** The level its row opens at. */
  levelRequired?: number;
  /** How often an action keeps its ingredients (0 to 1); `uses` has that counted. */
  kept?: number;
  /** The skill's XP when it ends (it can be part way through a level). */
  toXp?: number;
  /** Hunting: the trap it uses (absent: trapless). */
  trap?: string;
}

/**
 * A way to get a plan step's item: a calculator row, an enemy, a shop purchase, an openable or an upgrade; its rate now
 * (0 for shop/open/upgrade: no time of their own), usable now.
 */
export interface PlanSource {
  key: string;
  name: string;
  skill?: ObjectRef;
  icon?: IconPath;
  perHour: number;
  available: boolean;
  /** Hours per item with its inputs got from scratch (what the planner compares). */
  hoursPerUnit?: number;
  /** Why it isn't usable, or a warning (a rare drop from an openable). */
  note?: string;
  /** A fight that what you wear can't win: gear you own is only looked for once you pick it. */
  untried?: boolean;
  kind: "row" | "enemy" | "shop" | "open" | "upgrade" | "farm" | "ranch";
  /** Shop purchases, upgrades, openables: what one item takes (items and currencies). */
  takes?: PlanQuantity[];
}

export interface PlanSkillChange {
  skill: ObjectRef;
  fromLevel: number;
  toLevel: number;
  xpGained: number;
  /** XP when the step (or plan) starts. */
  startXp: number;
}

export interface PlanQuantity {
  item: ObjectRef;
  quantity: number;
}

/** A goal worked out; children: the inputs an item goal got first. hours: its own; totalHours: with children. */
export interface PlanStep {
  goalId: string;
  title: string;
  hours: number;
  /** Of hours: waiting on plots or pastures (passive lanes) to produce what the step takes. */
  wait?: number;
  /** The passive lane the step took its item from. */
  lane?: string;
  totalHours: number;
  reached: boolean;
  item?: ObjectRef;
  skill?: string;
  rowId?: string;
  /** The training spot a combat goal searched (enemy, loadout, XP per hour). */
  combat?: TrainSpot;
  /** An item step that fights an enemy for its drops (current gear), and the kills that takes. */
  enemy?: ObjectRef;
  kills: number;
  /** The fight's best loadout you own (searched on request); absent: current gear. */
  loadout?: OptimizeCandidate;
  /** Every enemy you can reach that drops the step's item. */
  droppedBy: ObjectRef[];
  /** The item's source ("row:skill/rowId", "enemy:id" or "buy") and every option, available first, fastest first. */
  source?: string;
  sources: PlanSource[];
  /** Calculator options that shape this step's rows (hunting setup), with the goal's choices selected. */
  options?: CalcOption[];
  segments: PlanSegment[];
  skills: PlanSkillChange[];
  consumed: PlanQuantity[];
  produced: PlanQuantity[];
  missing: PlanQuantity[];
  fromBank: PlanQuantity[];
  /** Whitelisted items the step used: free, never spent from the bank or missing. */
  free?: PlanQuantity[];
  /** Currencies spent (shop purchases: GP). */
  currencies?: PlanQuantity[];
  notes: string[];
  children: PlanStep[];
  /** An item step's quantity (its title's number): got from the bank, made, or missing. */
  quantity?: number;
  /** A fight shared by several combat goals: goal id → what it advances of that goal (in its measure). Its hours are on the first of them in plan order. */
  advances?: Record<string, number>;
  /** Not reached: the level that would open it. */
  unlock?: PlanUnlock;
  /** A goal's own step: the guild task the goal is for, and what that still counted to when this was planned. */
  task?: string;
  left?: number;
  /** Hours on top of its own that it takes when its drops come late; 1 time in 10 it's even more. 0: luck hardly matters. */
  unlucky?: number;
}

/** A level that opens a step that can't be done yet: of `skill` (calculator key; `now`: the one you have), for `action`. */
export interface PlanUnlock {
  skill: string;
  skillRef: ObjectRef;
  level: number;
  now: number;
  action: string;
  icon?: IconPath;
}

/** An item no step could make: quantity, hours for one (and all) from scratch when known. */
export interface PlanShopping {
  item: ObjectRef;
  quantity: number;
  unitHours?: number;
  hours?: number;
}

export interface PlanResult {
  steps: PlanStep[];
  totalHours: number;
  skills: PlanSkillChange[];
  shopping: PlanShopping[];
  bankChange: PlanQuantity[];
  notes: string[];
  /** Skills (entity ids) whose level shaped the plan, whether it used the combat setup, and their state when computed. */
  inputSkills: string[];
  usesCombat: boolean;
  inputSignature: string;
  /** Bank count of every item a step is about, when the plan was computed (for live progress). */
  startBank: Record<string, number>;
  /** What it began with of everything its steps make or spend, with the ammo and potions you wear (a plan kept from before 1.10.3 has none). */
  stock?: Record<string, number>;
  /** Whitelisted items the whole plan used (free). */
  free?: PlanQuantity[];
  /** Currencies the whole plan spends (shop purchases: GP, taken as free). */
  currencies?: PlanQuantity[];
  /** Farming plots and pastures the plan used: hours, waits, what they gave and took, XP. */
  passive?: PlanPassive[];
  /** What the save's pastures use over the plan's hours (Food, Treats, Maintenance, Replacements): not in the steps. */
  ranchUpkeep?: PlanUpkeep[];
  /** Agility techniques the plan levels (skill = the technique). */
  techniques?: PlanSkillChange[];
  /** Every item across the goals: goal key (tabId: group, else the goal's id) → its need, bank, make and buy. */
  demand?: PlanDemand[];
  /** Steps two or more goals have (same calculator rows, enemy and loadout, or training spot), merged. */
  sharedSteps?: PlanSharedStep[];
  /** What the save held when the plan was computed (XP per skill, bank of every item the plan touches): live progress is measured from it. */
  baseline?: PlanBaseline;
  /** Merged mode: the plan's total without the shared steps run first (set when merging changed the plan). Steps of goal ids "shared:<item>" are those run first. */
  unmergedHours?: number;
}

export interface PlanBaseline {
  xp: Record<string, number>;
  bank: Record<string, number>;
}

/** One plan step for live progress (POST /api/plan/progress): path in the step tree ("0/2/1"), own hours, makes, spends, XP. */
export interface PlanTrackNode {
  path: string;
  goalId: string;
  item?: string;
  hours: number;
  produced: Record<string, number>;
  consumed: Record<string, number>;
  xp: { skill: string; startXp: number; xpGained: number }[];
}

/** Live progress against the current save: share done (0–1) per step path and per goal id; the save's XP per skill. */
export interface PlanTrack {
  nodes: Record<string, number>;
  goals: Record<string, number>;
  xp: Record<string, number>;
}

/** One goal's share of an item: needed (spent by its steps, plus an item target's quantity), from bank, made, missing. */
export interface PlanDemandShare {
  need: number;
  bank: number;
  make: number;
  buy: number;
}

export interface PlanDemand {
  item: ObjectRef;
  perGoal: Record<string, PlanDemandShare>;
}

/** One goal's part of a shared step: hours, actions, kills, and how many of its main item it makes. */
export interface PlanSharedShare {
  hours: number;
  actions: number;
  kills: number;
  quantity: number;
}

export interface PlanSharedStep {
  key: string;
  title: string;
  item?: ObjectRef;
  /** The calculator row (icon), when it is one. */
  row?: ObjectRef;
  skillName?: string;
  enemy?: ObjectRef;
  perGoal: Record<string, PlanSharedShare>;
  /** All goals' hours together. */
  hours: number;
}

export interface PlanPassive {
  lane: string;
  name: string;
  kind: "farm" | "ranch";
  hours: number;
  waited: number;
  gave: PlanQuantity[];
  took: PlanQuantity[];
  xp: { skill: ObjectRef; xp: number }[];
}

export interface PlanUpkeep {
  kind: string;
  items: PlanQuantity[];
}

/**
 * The planner's loadout search settings (every best-loadout and training search a plan makes; always items you own):
 * prayers and imbuement "search" (best you unlocked) or "none"; nonConsumableToolbelt: only toolbelt items never used up.
 */
export interface PlanLoadout {
  prayers: "search" | "none";
  imbuement: "search" | "none";
  nonConsumableToolbelt: boolean;
}

/** Farming for the plan: compost (none unless chosen), plots per category id (missing: every unlocked one). */
export interface PlanFarming {
  compost?: string;
  plots?: Record<string, number>;
}

/** GET /api/plan/passive-setup: Farming categories (plots unlocked / all), composts (bank count), the save's pastures. */
export interface PlanPassiveSetup {
  categories: { id: string; name: string; icon?: string; unlocked: number; total: number }[];
  composts: PlanQuantity[];
  pastures: { land: string; name: string; enclosure?: string; capacity: number; animals: PlanQuantity[] }[];
}

/** The Planner's default item lists (GET /api/plan/lists/defaults): an empty whitelist, geode pickaxes. */
export interface PlanLists {
  whitelist: ObjectRef[];
  blacklist: ObjectRef[];
}

/** A Mastery Guild task as goals (GET /api/plan/mastery-task?task=). */
export interface PlanTask {
  taskId: string;
  name: string;
  skill: ObjectRef;
  points: number;
  goals: PlanGoal[];
}

// ---------- the queue in the game ----------

/**
 * One thing for the queue in the game to do: a calculator's row (skill: its key), and when to stop: at an XP total ("xp"), at a level, when the
 * bank has gained amount of item, after amount actions, or when the materials are out. until: the same in words.
 */
export interface QueueStep {
  skill: string;
  row: string;
  name: string;
  stop: "xp" | "level" | "gain" | "actions" | "out";
  amount: number;
  item?: string;
  until?: string;
  hours: number;
  /** With "xp": also make this many of item, which a later step uses. */
  makes?: number;
  /** The earlier steps (by index) that get what this one uses. */
  needs?: number[];
  /**
   * A fight instead of a skill's row: row is the monster, the dungeon or the Slayer master. "actions" counts kills, runs or tasks; "level" is the
   * level of the skill it trains. The app checks it again when it's sent, and refuses one that can kill you.
   */
  fight?: FightKind;
  trains?: string;
  /** For when the plan is done. */
  then?: boolean;
  /** The Planner's goal it is for. */
  goal?: string;
  /** What the queue puts on for the fight; without it, it is fought in what you wear. */
  set?: QueueOutfit;
  /**
   * The guild tasks it is for: it goes on until the game calls them done (onlyTasks: and no longer), whatever the amount says, unless `tries` actions
   * in a row did nothing for them.
   */
  tasks?: string[];
  onlyTasks?: boolean;
  tries?: number;
  /** Hunting: only with the animal's bait, and with this trap (absent: trapless where it's unlocked). */
  bait?: boolean;
  trap?: string;
  /** For a master: what each of its monsters is fought in, by its id (one that isn't in it: set). */
  sets?: Record<string, QueueOutfit>;
  /** The line of the list it belongs to, and the hours all steps of that line get together before the game moves on. */
  group?: string;
  limit?: number;
  /** What the queue puts on the skill's toolbelt first. */
  tools?: QueueOutfit["gear"];
}

/** Something a step would put on that isn't on now. count: how many of one that gets used up; lasts: the hours that is, when the step takes longer. */
export interface QueueTool {
  item: ObjectRef;
  replaces?: ObjectRef;
  count?: number;
  lasts?: number;
}

/** The best tools and potions for the step at index, and its hours with them. */
export interface QueueStepTools {
  index: number;
  tools: QueueOutfit["gear"];
  new: QueueTool[];
  hours: number;
}

/** What changed in the save since a list was sent, or since the last report was read. */
export interface Report {
  since: string;
  until: string;
  levels: { skill: ObjectRef; from: number; to: number; xp: number }[];
  found: ObjectRef[];
  gains: { item: ObjectRef; quantity: number }[];
}

export type FightKind = "enemy" | "dungeon" | "slayer";

/**
 * Food a list runs out of. skill: what eats it when it's gone ("Fights" for combat); food missing: none is picked. need: what the whole list eats of it.
 * step, after: where it runs out, and how many hours into that. tight: enough on average only. other: a food you have that lasts, and how many hours longer it takes with it.
 */
export interface QueueFood {
  skill: string;
  food?: ObjectRef;
  have: number;
  need: number;
  step: string;
  after: number;
  tight: boolean;
  other?: { food: ObjectRef; have: number; need: number; longer: number };
}

/**
 * POST /api/queue/check: whether a fight can be left to the queue. ok: you live through it with what you wear and the food you picked, without prayers
 * or potions; else why not. Rates per hour (gpPerHour with what the drops sell for). lastsHours: until outOf (food or ammo) is gone. foes: what a
 * master can give; task: what it gives now.
 */
export interface QueueFight {
  kind: FightKind;
  id: string;
  name: string;
  icon?: IconPath;
  ok: boolean;
  why?: string;
  killsPerHour: number;
  runsPerHour: number;
  xpPerHour: number;
  slayerXpPerHour: number;
  gpPerHour: number;
  maxHit: number;
  eatsAt: number;
  foodPerHour: number;
  lastsHours?: number;
  outOf?: ObjectRef;
  foes?: { enemy: ObjectRef; combatLevel: number; ok: boolean; why?: string }[];
  task?: ObjectRef;
  taskLeft: number;
  /** What it uses up an hour. */
  uses?: { item: ObjectRef; perHour: number; have: number }[];
}

/** Something a list's fights run out of; make: how many more, lasts: hours of those fights it all does for then. worn: on you, where the bank's don't go by themselves. */
export interface QueueShort {
  item: ObjectRef;
  food: boolean;
  have: number;
  need: number;
  make: number;
  lasts: number;
  for: string[];
  cannot?: string;
  worn: boolean;
  other?: { item: ObjectRef; count: number; hours: number; fromBank: boolean };
}

/** POST /api/queue/stock: what to make before a list, as goals worked out. noFood: no food is picked for fights in the game. */
export interface QueueStock {
  short: QueueShort[];
  goals: PlanGoal[];
  steps: PlanStep[];
  noFood: boolean;
}

/**
 * One fight of POST /api/queue/gear: a monster, and what it has to be fought with to count. style, stance: only those; minHit: only hits of at least
 * that much; trains: it is for this skill's XP; kills: about how many, for whether arrows and runes last.
 */
export interface FightNeed {
  id: string;
  style?: string;
  stance?: string;
  minHit?: number;
  trains?: string;
  kills?: number;
}

/**
 * POST /api/queue/gear: a monster in what you wear (fits: that counts for what was asked), and in the best set from your bank (absent: yours is about
 * as good, or nothing else is safe). rate: the kills or the skill's XP an hour; net: with the time to make the food, arrows and runes counted in.
 */
export interface QueueGear {
  id: string;
  worn: QueueFight;
  fits: boolean;
  wornRate: number;
  wornNet: number;
  best?: QueueFight;
  bestSet?: QueueOutfit;
  bestRate: number;
  bestNet: number;
}

/** What to wear in a fight: every slot you can use (no id: nothing in it), the attack style and the spell. */
export interface QueueOutfit {
  gear: { slot: string; id?: string; name: string; stack: boolean; icon?: IconPath }[];
  stance?: string;
  spell?: string;
  stanceName?: string;
  spellName?: string;
}

/**
 * GET /api/queue/sets?master=: a master's tasks in what you wear, and in the best single set you own (absent: yours is about as good). net: kills an
 * hour with the time to make the food you eat counted in.
 */
export interface QueueSets {
  worn: QueueFight;
  wornSet: QueueOutfit;
  wornNet: number;
  best?: QueueFight;
  bestSet?: QueueOutfit;
  bestNet: number;
  food?: ObjectRef;
  foodHours: number;
  /** Another set for each monster it gives, by what that one is weak to, and all of them in those; absent: one set does as well. */
  each?: QueueFight;
  eachNet: number;
  tasks?: { enemy: ObjectRef; set?: QueueOutfit; killsPerHour: number; wornKillsPerHour: number }[];
}

/** GET /api/queue/then?hours=: what to go on with when a plan is done. */
export interface QueueThen {
  hours: number;
  money: Away["best"];
  slayer: QueueFight[];
  dungeons: QueueFight[];
}

/**
 * GET /api/queue. state: "on" (it starts with the game), "off", "updated" (the game changed since: off until turned on again), "old" (this app brings
 * a newer one that it needs), "older" (it brings a newer one, but this one still takes plans), "other" (another mod loader is there), "missing" or "unsupported" (no game folder). playing: the game runs with it right now.
 */
export interface GameQueueState {
  state: "on" | "off" | "updated" | "old" | "older" | "other" | "missing" | "unsupported";
  playing: boolean;
  /** What the game last said; taken: it's the queue sent last. */
  doing?: { state: "idle" | "running" | "paused" | "done"; title: string; text: string; at: number; count: number; share: number; character?: string; taken: boolean; then?: string; ended?: (string | null)[]; written: string; began?: string; times?: string[]; notes?: string[] };
  /** The queue in the game can put a set on. */
  canDress: boolean;
  /** And another one for each Slayer task, and it fills up the arrows you wear. */
  canSwap: boolean;
  /** It can move on when a line of the list has had its time. */
  canLimit: boolean;
  /** It can put tools and potions on, in this version of the game. */
  canTools: boolean;
  /** It was cleared here, and the game forgets it when it opens. */
  clearing: boolean;
  /** The queue sent last. */
  list?: {
    title: string;
    /** feeds: a later step uses what it gets, so that one says whether it was enough. */
    steps: { name: string; until?: string; hours: number; goal?: string; then: boolean; feeds?: boolean; group?: string; limit?: number }[];
    /** Gear a fight still to come counts on and that you no longer wear. */
    tookOff?: string[];
    /** The queue in the game puts it back on for that fight; an older one, or without all of it in the bank, leaves the fight out. */
    putsBack: boolean;
    /** Goals it is through with that the game doesn't call done: what they miss. */
    short?: Record<string, string>;
  };
}
