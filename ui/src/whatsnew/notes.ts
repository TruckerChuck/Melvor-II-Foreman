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
  version: "1.1.2",
  title: "Melvor II Foreman 1.1.2",
  intro: "New: the app tells you what to do next, and what to leave running.",
  sections: [
    {
      heading: "Fixed in 1.1.2",
      tone: "hotfix",
      items: ["While you're away says which number is the total and which is an hour: \"276 kills in all, 122 an hour\"."],
    },
    {
      heading: "Fixed in 1.1.1",
      items: ["In a dungeon, Live & Stats and While you're away showed the numbers of some other, much harder enemy. They now show whole runs of the dungeon: runs an hour, XP, chests, food, prayer points and whether it can kill you."],
    },
    {
      heading: "New in 1.1.1",
      items: ["The app updates itself: when there's a newer version as you open it, it downloads it, checks it and restarts. Turn that off at the bottom of the menu."],
    },
    {
      items: [
        "What next, a new tab: your quickest wins from your save. Gear you own but aren't wearing, levels that open something faster, the closest guild ranks with their quickest tasks, and shop upgrades that pay off.",
        "While you're away, on Live & Stats: what your character will have done when you're back, when your materials run out, and what would bring the most in that time.",
        "Open Toolbelt in a calculator now lists where to get every piece, with the odds.",
        "Money making and the Planner now warn about anything that can kill you while it's left running. The calculators already did.",
      ],
    },
    {
      heading: "Fixed",
      items: [
        "The Planner can time \"cut N trees\" goals. It used to say no woodcutting action was usable.",
        "Guild tasks in the Planner go to the right skill: \"harvest teak trees\" grows them instead of chopping them, \"burn willow logs\" burns them, and tasks about saved materials or an animal's age are no longer planned as items to collect.",
        "Woodcutting's guild tasks show what they ask for instead of a placeholder text.",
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
