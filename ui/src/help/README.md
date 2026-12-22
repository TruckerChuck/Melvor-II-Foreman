# Help text

Help comes in layers (plan: `HELP_REVAMP.md` at the repo root):

1. **Hover hints** (`HoverHint.tsx`): an entry's `hover` line shows in a small card when the pointer rests on its
   element (~400 ms) or the keyboard focuses it. Always on. The sidebar (`nav.*`) and top bar (`shell.*`) only have
   these. The same card replaces every native `title="…"` tooltip in the app (it is a `.tooltip-card`, so themes style
   it like the item cards); an element with both shows its title first, then the help line.
2. **Help mode** (`HelpOverlay.tsx`, F1 or the **Help** button): the app dims and each element on screen whose entry
   has a `tip` gets a small numbered marker. Hovering, focusing or clicking a marker opens its one bubble (`tip`, and
   "More ›" when there is `more`). Clicking the dimmed background or Esc closes it.
3. **Help panel** (`HelpPanel.tsx`), open with help mode: the screen's guide (`$screens.<id>.about`), then every tip
   of the screen (on screen first, numbered like the markers; then the ones not visible right now) with its `more`.
   Hovering a row spotlights its element, clicking scrolls to it. "Show advanced" (kept in localStorage) adds the
   `level: "advanced"` tips.

Extras: `<a data-help-open="planner#about">` anywhere opens help (`#<key>` opens that tip); the first visit to each
screen shows a dismissible "press F1" note (`help.seen.<screen>` in localStorage).

This folder is the only place that text lives.

## Files

- `en.json`: the English text, built into the app. Other languages: add `<lang>.json` here (same keys). A missing key
  falls back to English. The language is the system's (`navigator.language`, e.g. `de-AT` → `de`).
- `helpText.ts`: loads and merges the files. `layout.ts` places the bubbles. `HelpOverlay.tsx` draws the overlay;
  `HoverHint.tsx` the hover card.

## An entry

```jsonc
{
  "$screens": { "planner": { "title": "Planner", "about": "Goals run in order…" } },  // per-screen guides
  "nav.items": { "hover": "Every item; filter by source, found, or Advanced search" }, // hover only
  "csim.find": { "tip": "Start the search.", "more": "Pinned slots stay as they are…" }, // help-mode bubble
  "items.found": { "title": "Found", "tip": "Only items you have…", "side": "right" }, // bold title, preferred side
  "planner.method": { "screen": "planner", "level": "advanced", "tip": "…" },          // screen, advanced
  "some.thing": { "tip": "…", "target": ".items-meta strong" },                          // any CSS selector, not a hook
  "csim.pin": "Old format: just the text"                                                // same as { "text": … }
}
```

- `hover`: one line, at most 100 characters. `tip`: at most 160; longer explanation goes in `more`. The build fails
  otherwise.
- `text` (the old single field) still works: up to 160 characters it is the tip; longer, its first sentence becomes
  the tip and the rest `more`.
- `screen` (a `$screens` key) is required with a `tip`: the panel of that screen lists it. `level: "advanced"`: only
  with "Show advanced". Aim for 3–12 basic tips per screen; the rest advanced.
- `$screens.<id>`: `title` and `about` (markdown-lite: blank line = paragraph, `- ` = bullet, `**bold**`). Concepts
  that several tips rely on go here, not in every tip.
- `data-help-label="…"` on the hooked element adds a bold first line to the hover card (the collapsed sidebar uses it).

- By default an entry points at the element with `data-help="<key>"`. Put the hook in the component:
  `<button data-help="csim.find" …>`. Prefer hooks to class selectors, because classes change with styling.
- A marker only shows when its element is visible (in the window, left of the panel, not scrolled away, not hidden);
  otherwise the panel lists the tip under "Not on screen right now". For lists, only the first visible match counts.
- `side` is a preference for the bubble (and hover card); it moves to another side when it doesn't fit.
- Keys starting with `$` are comments (except `$screens`). Text keeps its line breaks.

`npm run build` runs `scripts/check-help.mjs`. It fails when a `data-help` hook has no English entry, an entry points
at nothing, a `hover` is over 100 characters or not one line, a `tip` (or old `text`) is over 160, a tip has no
`screen` or an unknown one, or a screen has no `about`. It warns (without failing) about a screen with fewer than 3 or
more than 12 basic tips, and prints a per-screen coverage table.

## Changing text without rebuilding

Put `help.<lang>.json` (e.g. `help.en.json`) in the folder holding `settings.json` (next to the data cache) or next to
`Melvor-II-Foreman.exe`. Use the same format; comments and trailing commas are allowed. Its entries are layered over
the built-in ones:

- `"key": "new text"` replaces the tip (and `more`).
- `"key": { "hover": "…" }` changes the hover line; `"$screens": { "planner": { "about": "…" } }` a screen's guide.
- `"key": { "side": "top" }` changes one field.
- `"key": null` hides the entry.
- New keys with a `target` add bubbles.

The file is read each time Help opens, so an edit shows without a restart. Problems (bad JSON, a bad selector) are
listed at the bottom of the help panel.
