/**
 * The "What's new" popup shown at app start. Written by hand: keep it short, for players, not a commit log.
 *
 * Bump `version` when you write notes for a new release: everyone who ticked "Don't show again" sees the popup once
 * more. Leave it unchanged for a release with nothing worth telling and the popup stays quiet.
 */
export interface WhatsNewSection {
  heading?: string;
  items: string[];
  /** "hotfix": highlighted, for a fix shipped on top of the notes of the last release. */
  tone?: "hotfix";
}

export interface WhatsNew {
  /** Identity of these notes (usually the release they ship with). Changing it shows the popup again. */
  version: string;
  title: string;
  /** Optional line under the title. */
  intro?: string;
  sections: WhatsNewSection[];
}

export const WHATS_NEW: WhatsNew = {
  version: "1.11.0",
  title: "Melvor II Foreman 1.11.0",
  intro: "One list for everything, and a report in the morning.",
  sections: [
    {
      heading: "New in 1.11.0",
      items: [
        "One list. Goals, Slayer, dungeons and money are in one place on the Planner's first page, in the order they're done. Change it there, send it from there, and see there how the game is getting on with it.",
        "Your best tools and potions go on for every job by themselves, out of your bank. You can leave out the potions, or turn it off.",
        "Since you were last here: what got done and when, levels, new items, and what was left out and why. One button sends what's left again.",
        "Honest times for drops: the average, and how long it can take with bad luck. Give a line \"at most\" so many hours, and the game moves on when they're up.",
        "Fill my night: say how many hours, and it adds the closest guild ranks and levels.",
        "Save a list under a name and open it again with one press. Clear the game's list from here.",
        "Sell or keep holds back what your goals need, and says which goal.",
        "The tools and the time limit need the new queue in your game: close the game, press Start in game on your list, then Update the queue. Then send your list again.",
      ],
    },
    {
      heading: "Fixed in 1.10.3",
      items: [
        "A plan that ends with an item no longer goes on making more of it when it's done. One crossbow is one, and your bars stay yours. Only training a skill still goes on by itself, unless you pick something else under When it's done.",
        "A fight for as many as food and ammo allow ends when they're gone. It went back to make more every time, so whatever came after it never started.",
        "The queue in your game has an update. A list you clear there stays cleared, where it came back the next time you opened the game. A list for another character starts when you play that one. It comes with the same update.",
        "Sell or keep no longer tells you to sell gear that is also a tool, or a piece of a set, because something else is better at only one of those.",
        "Opening the app right after closing it, or a second time, showed an empty Planner. Your goals were still there, in the other window. Now it waits for the one that's closing, and says so when it's already open.",
        "Planner: names with a number in them work in the search, like \"slow potion p2\" and \"2h sword\". The times it says you'll be done keep up while the page is open. Adding goals quickly can't leave it on \"Planning\" for good. And a goal's page counts all the food in your bank, where it said none was left for the next goal.",
        "The app no longer closes by itself when the game is just writing your save.",
        "Quests say what to do in plain words.",
      ],
    },
    {
      heading: "Fixed in 1.10.2",
      items: [
        "When a goal ends with a fight, your character no longer stays in that fight once you have the drop. It goes on with what makes the most gold, unless you pick something else under When it's done. Send your list again: the one in your game still has the old choice.",
        "Arrows, runes and food are made for the whole fight. For the first of a drop that comes several at a time, like 1 to 3 Pumpkins, the Planner counted on half the kills it takes. And one rare drop often takes longer than its average, so there's more made for that too.",
        "A monster that drops several at once can give you more than you asked for. The Planner says so now.",
        "When the queue leaves a fight out, like when the arrows are gone, the list on the Planner's first page says which one and why. It showed the whole goal as done.",
        "The queue in your game has an update. A fight that runs out of arrows, runes or food goes back to make more and then goes on, where it was left out before, and so were the fights after it. Arrows from the bank go on with the ones you wear, and every Slayer task gets its own set. To get it, close the game, open a Run in game window and press Update the queue. Then send your list again.",
        "A long fight isn't planned on supplies nothing gives, just because you have an hour's worth. The Materials table says what is short, where it counted that as in your bank.",
      ],
    },
    {
      heading: "Fixed in 1.10.1",
      items: [
        "A goal for 1 item from a fight asks the game for 1. It asked for 2, so it took twice as long, and bigger goals got 5% extra. Tools made for a later step had the same problem. Send your list again: the one in your game still has the old amounts.",
        "The Planner no longer rules out a monster because of what you're wearing. If you can't win in that, it plans the fight with the best gear you own, as Run in game already did. With a bow on and no arrows, even Rainbow Slime was out of reach.",
        "When no gear you own can win a fight, the Planner says so, instead of that nothing you can do gives the item. It looks again when you get new gear or levels.",
      ],
    },
    {
      heading: "New in 1.10.0",
      items: [
        "Every fight in a plan gets the best safe set from your bank, by what the monster is weak to. A guild task that names a style or stance gets a set for it. Before, most of those fights were left to you.",
        "Combat levels in a plan run in the game too, each in a set that trains them.",
        "Slayer: the task you have now gets its own set. The tasks after it share the best single set you own.",
        "Food, arrows and runes that would run out are made before the fights, 8 hours' worth unless you pick another amount. Food you have or can cook comes first, then it goes fishing.",
        "It can only use gear that's in your bank or that you have on. Gear in a saved outfit has to go back to the bank first.",
      ],
    },
    {
      heading: "Fixed in 1.10.0",
      items: [
        "Changing your gear, your food or what's in your bank no longer leaves old fight numbers behind, also in the check for whether a fight could kill you.",
        "Block, Long-Range and Focused count the 3 Defence levels they give.",
        "The Food and Item pages count the food you burn. Cod, for one, takes twice as long as the Item page said if you burn half of it.",
        "A fight that counts for two goals is planned once.",
        "Pasture repairs in the Planner count your chance to skip wear.",
      ],
    },
    {
      heading: "Fixed in 1.9.5",
      items: [
        "Guild ranks you planned before 1.9.4 could end a little short, like Apprentice Runecrafter at 14 of 15 points: \"make 200,000 GP of items\" stopped after 57 Fire Wands, 970 GP too soon. The queue now goes on until the game calls the task done, for those plans too.",
        "\"Then\" no longer lists guild steps you've finished. A guild goal is done when the game says so, whatever is left in your bank.",
        "Planning again, or sending your list again, only plans what a guild task still needs. It used to plan all of it from the start.",
        "\"Running in your game\" only ticks off a guild rank once you have it, and says how many points are missing if you don't.",
      ],
    },
    {
      heading: "New in 1.9.4",
      items: [
        "Guild tasks end when the game says they're done. \"10 Wild Chicken with bait\" gets its bait made first and turned on, and when the bait runs out the queue makes more instead of hunting on without it. Before, it could catch 10 without bait and call that done.",
        "\"Without failing\" tasks count on the catches that won't count, and a step that does nothing for its guild task stops instead of going on all night.",
        "Hunting is trapless wherever you've unlocked it: it catches more than most traps and uses none up. The calculators, What next and the Planner count on it, and the queue turns it on. Prefer traps? Tick that in the Hunting calculator or on the goal.",
        "Run in game warns you when the list needs more food than you have, for Thieving, Agility and fights, and says which food you own would last.",
        "Close the game, press Update the queue in a Run in game window, and send your list again: the one you sent before doesn't know any of this.",
      ],
    },
    {
      heading: "Fixed in 1.9.3 and 1.9.2",
      items: [
        "A step that says 30 times does 30 whole ones, not 30 steps of a craft, and Agility laps are counted.",
        "The game no longer gets stuck on Loading Offline Progress when a new list is waiting.",
      ],
    },
    {
      heading: "New in 1.9.1",
      items: [
        "Changed your gear after sending a list? The queue puts the list's gear back on for the fight, instead of leaving the whole fight out.",
        "The Planner warns you when you took something off that a fight still to come counts on. To fight in what you have on now, send the list again.",
        "This needs the new queue in your game: close the game, then press Update the queue in a Run in game window.",
      ],
    },
    {
      heading: "New in 1.9.0",
      items: [
        "Your best set for each Slayer master: one set for all the monsters that master gives, by kills an hour with the time to make the food you eat counted in. It's next to what you wear in every Run in game window, and the queue puts it on when that part starts.",
        "A fight after it that has no set of its own gets back what you had on.",
        "Fixed: with a master that doesn't go on to the next task by itself, the list paused after the last task instead of going on.",
        "This needs the new queue in your game: close the game, then press Update the queue in a Run in game window. Until then, it tells you what to put on yourself.",
      ],
    },
    {
      heading: "New in 1.8.1",
      items: [
        "The Planner shows the list that's running in your game, at the top of To do: what it does now, what comes after, Slayer and money included, and about when each part starts.",
      ],
    },
    {
      heading: "New in 1.8.0",
      items: [
        "Run it all in game, at the top of the Planner: sends all your goals in one list, one after the other. Add Slayer tasks, dungeon runs or something for money (for as many hours as you like) and move them where you want them.",
        "It remembers what your game did of the list. Change it halfway and send it again: finished Slayer tasks aren't done twice.",
        "A list trains in the order the plan counts on, and uses its materials for what they were meant for. Before, some goals took longer than Foreman said, 15% in the worst test.",
        "Things you haven't unlocked in Astrology yet, like Astral Jewellery, no longer show as open or end up in a plan.",
        "What you have to buy yourself includes a little spare, so the last step doesn't run short.",
      ],
    },
    {
      heading: "New in 1.7.3",
      items: [
        "Run in game says when that goal is already running in your game, and how far it is. You only need to send a list once: the game remembers it. The button then reads Replace the list, for when you want to change something.",
      ],
    },
    {
      heading: "New in 1.7.2",
      items: [
        "A new version shows up at the top while Foreman is open: one click updates it and starts it again. It used to look only when you opened it, and then every 6 hours.",
        "Start and Pause stay on the box in the game when you fold it.",
        "An update of Foreman no longer makes you update the queue in your game first, unless it really needs it.",
      ],
    },
    {
      heading: "Fixed in 1.7.1",
      items: ["Run in game works a goal out again from your save before it sends it. It used to send the plan you began with, so sending a goal again made everything from the first step once more."],
    },
    {
      heading: "New in 1.7.0",
      items: [
        "Update the queue in your game first: close the game, then Run in game, Update the queue.",
        "When it's done: pick what your character goes on with after a plan. What makes the most gold, a Slayer master, a dungeon, or the last step. When that runs out of materials, food or ammo it goes on with something that never does.",
        "Slayer and dungeons: Run in game is on every Slayer master, dungeon and monster in the Combat sim. Do a number of tasks, runs or kills, go until a Slayer level, or as many as your food and ammo allow.",
        "Fights in a goal run too, when you live through them in the gear you're wearing.",
        "Every fight is checked first, without prayers or potions. In the game it stops before you die: out of food or ammo, gear taken off, or a Slayer task that could kill you.",
      ],
    },
    {
      heading: "Fixed in 1.6.1",
      items: [
        "If a step killed you while the game was closed, the queue started it again, and each death can cost an item. Now a step that kills you is over, and anything else that can hurt is left out.",
        "When you're out of food it stops a step that hurts before you die, and goes on with the next one.",
      ],
    },
    {
      heading: "New in 1.6.0: Run in game",
      items: [
        "Run in game, on a goal in the Planner, sends its steps to the game, which does them one after another: gather, prepare, craft, train. It goes on while the game is closed, for as long as the game counts time away.",
        "If a step runs short of materials it goes back for a little more, then carries on. When all is done it keeps doing the last step.",
        "In the game, a small box shows where it is, with Pause, Skip and Clear. Drag it where you like: it stays there. Doing something else yourself pauses it.",
        "The first time, it adds one file and one folder to your game folder. None of the game's own files are changed, it never goes online, and one click takes it out again.",
        "Farming and shopping stay with you. It's not made or approved by the Melvor team, and after a game update it stays off until you turn it on again.",
      ],
    },
    {
      heading: "Fixed in 1.5.4",
      items: [
        "Planning a level follows the calculator's Fastest way to level, step by step. It used to take whatever trains fastest once you have the materials, however long those take: 7.6 h for Beastcrafting 36 instead of 1.3 h. Levels you planned before fix themselves.",
        "Fastest way to level counts what you make along the way: Runite Bars smelted for XP are there for the lanterns after them. Making materials with the same skill counts as XP too.",
        "It names how it really gets a material, so dough you'd mix yourself no longer says it's stolen.",
        "Planning a guild rank does the tasks you can do now before it trains, so training doesn't use up what they need.",
        "Agility plans leave out courses that can kill you while you're away.",
      ],
    },
    {
      heading: "Fixed in 1.5.3",
      items: [
        "While you're away counts the arrows you have equipped: when they run out, and how many the whole time takes. A fight stops without them.",
        "A chosen prayer isn't counted when you have no prayer points, here and in the combat numbers. Running out of points no longer ends the forecast, since the fight goes on.",
        "A two-handed weapon is listed once in your gear on Live & Stats.",
      ],
    },
    {
      heading: "Fixed in 1.5.2",
      items: [
        "A goal's steps are grouped by what they are: Gather, Prepare (made for a later step) and Make. Cooking a soup base used to be under Gather.",
        "A step never comes before the ones that get you to its level.",
        "A step says how often to do it and how often your gear keeps the ingredients, so 254 cooks using 227 bread makes sense.",
      ],
    },
    {
      heading: "Fixed in 1.5.1",
      items: [
        "Guild tasks in the Planner use what's in your bank. They were planned as if it were empty, so a Cooking rank had you steal pancakes for 18 hours. Plans you already made are fixed too.",
        "A Cook, Brew or Gain task is done with that skill, since nothing else counts for it.",
        "Plan this rank only plans what each task still needs after the ones before it, so its time matches What next. Beastcrafting tasks that count steps are no longer planned as whole crafts.",
        "Tasks to harvest trees on your farm can be planned.",
        "Hard Oak and Redwood ask for the right Woodcutting level (85 and 92). What next could send you to Hard Oaks before you could cut them.",
      ],
    },
    {
      heading: "The Planner, made simpler in 1.5.0",
      items: [
        "It opens on Do this now: one step, what it uses and when it will be done, with everything after it in order below. Steps tick themselves as you play, or press Done.",
        "Add goals by typing: \"herblore 45\", \"adamant crossbow\" or \"jack o lantern 200\".",
        "A goal that's stuck says why, like Needs Fletching 49, with a button that puts that level in front of it.",
        "All your goals are in one list with arrows to change the order, and Undo when you remove one. The tables are still there, folded away under it.",
        "Potions that ask for a weaker one first are planned with it. They used to count as impossible.",
        "Plan this rank, on What next, adds a guild rank's tasks as one goal.",
      ],
    },
    {
      heading: "Faster in 1.4.1",
      items: [
        "Best loadout, Training and Slayer masters find their answers faster. This is the combat speedup from MelvorII Companion 0.7.3, by ForestSquirrel and SONG Zechen.",
      ],
    },
    {
      heading: "New in 1.4.0",
      items: [
        "Every monster's drops are marked Got it or Not yet, and so are dungeon rewards and what chests give. The list on the left shows 3/5, or a tick once you have them all. Missing drops only hides what you're done with.",
        "Closest guild ranks looks ahead: tasks that open a few levels up count too, what one task makes counts for the others, and the bank is only spent once. The tasks come in the order to do them.",
        "It can also time tasks it used to skip: gain so much gold's worth, and preserve so many ingredients.",
      ],
    },
    {
      heading: "Fixed in 1.4.0",
      items: [
        "Guild brewing tasks count potions, not brews, and one brew makes several. Herblore ranks showed many times too long, and + Plan asked for far too many brews. Rune and cooking tasks for a whole group had the same mistake.",
        "The fastest way to a level uses up the herbs you have while you gather the rest, and brews the weaker potions a stronger one needs first. It used to skip those potions.",
      ],
    },
    {
      heading: "Better in 1.3.3",
      items: [
        "What next counts the time it takes to make potions, oven mitts and the like. When that's longer than they save, they leave Start with these, and the table below says how long making them takes.",
        "Gear that brings gold but costs XP, like the Thug Armband, shows both numbers and stays out of Start with these. It's marked as only for when you're after gold.",
      ],
    },
    {
      heading: "Fixed in 1.3.2",
      items: [
        "The fastest way to a level keeps you on what you're already doing, unless switching saves 5 minutes or more. It used to change its mind as a level got close, to save half a minute.",
      ],
    },
    {
      heading: "Fixed in 1.3.1",
      items: [
        "Fists are gone. Item detail and the Acquisition tree opened on them when you hadn't picked an item, and + Plan there put \"get Fists\" in your Planner. If they're still in your plan, they come out by themselves.",
        "Sell or keep has a Save for later list. Items nothing uses yet, like nests and some seeds, went on the sell list, but the game is still in early access and they may get a use.",
      ],
    },
    {
      heading: "New in 1.3",
      items: [
        "Sell or keep, a new tab: everything in your bank you can sell, what it's worth and why. Something is only held back for a quest or guild task you haven't finished, something you've never made, an upgrade you haven't bought or built, or because you'd still use it.",
        "It weighs time against gold: a pile you'd get back about as fast as you'd earn its gold goes on the sell list.",
        "Item pages have a For quests panel: which quest wants the item, how many, and whether you've done it. Before, many quest items looked like they had no use.",
      ],
    },
    {
      heading: "Fixed in 1.3",
      items: [
        "What next and the fastest way to a level missed that you can make something from what's in your bank. With the flour, eggs and milk for Sweet Dough, it still told you to go steal the dough.",
        "Fishing counts the bait you have on in the game. You can still pick another one, or none, in the calculator.",
      ],
    },
    {
      heading: "New in 1.2",
      items: [
        "Click a level on What next, like \"Get Herblore to 30\", and its calculator opens with the fastest way there: what to do from which level, how many, what to get first and how long it takes.",
        "Every calculator has it on top. Type any level you like, and + Plan hands it to the Planner.",
        "What next also tells you when a level lets you make something useful, like a better Mining potion.",
        "Guild ranks can be timed with damage tasks and other melee stances. It tells you which of your weapons to swap to.",
      ],
    },
    {
      heading: "New in 1.1",
      items: [
        "What next, a new tab: your next goals, from your save. Gear you own but aren't wearing, levels that open something faster, the closest guild ranks with their quickest tasks, and shop upgrades that pay off.",
        "While you're away, on Live & Stats: what your character will have done when you're back, when your materials run out, and what would bring the most in that time.",
        "Open Toolbelt in a calculator now lists where to get every piece, with the odds.",
        "The app updates itself when you open it. You can turn that off at the bottom of the menu.",
        "Money making and the Planner now warn about anything that can kill you while it's left running. The calculators already did.",
      ],
    },
  ],
};

const SEEN_KEY = "melvor-calc.whatsNewHidden";

/** True unless the player ticked "Don't show again" for the current notes. */
export function shouldShowWhatsNew(): boolean {
  try {
    return localStorage.getItem(SEEN_KEY) !== WHATS_NEW.version;
  } catch {
    return true;
  }
}

export function saveWhatsNewHidden(hidden: boolean) {
  try {
    if (hidden) localStorage.setItem(SEEN_KEY, WHATS_NEW.version);
    else localStorage.removeItem(SEEN_KEY);
  } catch {
    /* storage unavailable: shows again next start */
  }
}
