# UI Design Guide

A look and feel to apply to any interface: marketing pages, app screens, forms, dialogs.
Read the whole file before designing. It describes a style, not a product.

Order of authority: what the user asks for in the moment, then a design system that already
exists in the project, then this guide.

The examples in this file (a meal planner, a plant app, a print farm) only illustrate the
reasoning. Do not carry an example's subject, name or character into an unrelated product.
If the product you are building happens to match an example, the example is a fair
starting point.

---

## 1. The feel

Sleek and calm. Mostly black and white. Simple almost everywhere, and detailed only in the
few places where the product itself is detailed. Very easy to read. A little bit alive.

Seven rules produce that feel. When a decision is not covered below, go back to these.

1. **Quiet by default, dense on purpose.** Pages are sparse: lots of space, few elements,
   one idea per section. Density is saved for the places that earn it (a table, a chart,
   a small panel showing real product data). Never spread medium density everywhere.
2. **Black, white and one soft panel tone.** A plain background, near-black text, and one
   off-white (or off-black) panel color to group things. No decorative gradients, no
   tinted sections, no background imagery.
3. **Color belongs to living things.** Color appears only on things that carry state or
   identity: a status dot, a chart line, an on switch, the product's character. Text,
   buttons, icons and borders stay ink. If you remove every colored pixel, the page must
   still work.
4. **One typeface, medium weight.** Headings are large, tight and medium weight, never
   bold. Body text is comfortable and never wider than about 65 characters.
5. **Pills and soft panels.** Buttons and toggles are fully rounded pills. Groups sit on
   soft, borderless, shadowless panels with large corners. Only things that float above
   the page get a shadow.
6. **One living detail.** Each product has one small interactive character or motif that
   reflects what the product is about (section 7). It is a wink, not a feature.
7. **Motion is quick and physical.** Things ease out fast and settle. Nothing bounces for
   attention, loops as decoration, or makes the user wait.

Every screen opens in a realistic, filled-in state: plausible example data in lists,
sensible values already in forms where a real user would have them. An empty shell shows
nothing about the design.

---

## 2. Tokens

Use these values exactly. They are CSS custom properties; in Tailwind, React Native or any
other stack, map them to the theme under the same names. Every color in the UI comes from
a token, so both themes work. (The `rgba()` values inside shadow definitions are fine.)

```css
:root{
  /* surfaces */
  --bg:#ffffff;            /* the page; the main sheet of an app */
  --panel:#f5f5f3;         /* soft grouping panel; the window background of an app */
  --panel-2:#ecebe8;       /* pressed or nested panel */
  --raised:#ffffff;        /* inputs, tiles on a panel, floating cards, menus */
  /* ink */
  --ink:#0b0b0c;           /* text, icons, filled buttons */
  --ink-2:#5f6268;         /* supporting text */
  --ink-3:#8f9298;         /* captions, placeholders, quiet icons */
  --line:rgba(11,11,12,.08);    /* hairlines, tile outlines */
  --line-2:rgba(11,11,12,.16);  /* input outlines */
  --soft:rgba(11,11,12,.05);    /* soft button, chip, hover fill */
  --soft-2:rgba(11,11,12,.09);  /* soft hover, selected row, track */
  --btn:#0b0b0c; --btn-ink:#ffffff; --btn-hover:#2b2c30;
  /* fixed: these two never flip between themes. For switch and slider knobs, and for
     details drawn on top of an accent color (a character's eyes, a hat, a seal). */
  --fixed-white:#ffffff; --fixed-ink:#0b0b0c;
  /* accents: for living things only (status, data, identity, the character) */
  --sky:#3a8be0; --clay:#b5714a; --moss:#3f9b68; --plum:#8468d6; --sun:#d49a2e; --rose:#d65a78;
  /* status */
  --ok:#1f8a5b; --warn:#a96a00; --bad:#c9324e;
  /* elevation: only for things that float */
  --shadow-knob:0 0 0 1px rgba(0,0,0,.08),0 1px 3px rgba(0,0,0,.25);
  --shadow-float:0 0 0 1px rgba(11,11,12,.05),0 14px 32px -10px rgba(40,40,70,.2),0 4px 10px -4px rgba(11,11,12,.08);
  --shadow-pop:0 0 0 1px rgba(11,11,12,.06),0 32px 72px -24px rgba(30,30,60,.28),0 8px 20px -8px rgba(11,11,12,.1);
  /* type */
  --font:"Geist",ui-sans-serif,system-ui,-apple-system,"Segoe UI",Helvetica,Arial,sans-serif;
  --mono:"Geist Mono",ui-monospace,SFMono-Regular,Menlo,Consolas,monospace;
  /* motion */
  --ease:cubic-bezier(.22,1,.36,1);     /* entrances, sliding thumbs, anything that travels */
  --ease-ui:cubic-bezier(.2,0,0,1);     /* small state changes */
}
/* Dark theme. Same tokens, new values. The block is written twice on purpose: the first
   follows the system setting, the second lets an explicit data-theme attribute win.
   --sky and --clay are the same in both themes; that is deliberate. */
@media (prefers-color-scheme:dark){:root:not([data-theme="light"]){
  --bg:#0a0a0a; --panel:#151515; --panel-2:#1f1f1f; --raised:#1c1c1c;
  --ink:#ededeb; --ink-2:#a0a2a7; --ink-3:#6f7277;
  --line:rgba(255,255,255,.09); --line-2:rgba(255,255,255,.18);
  --soft:rgba(255,255,255,.07); --soft-2:rgba(255,255,255,.12);
  --btn:#f2f2f0; --btn-ink:#0b0b0c; --btn-hover:#d6d6d3;
  --moss:#4cab78; --plum:#957be0; --sun:#dba63c; --rose:#de6c87;
  --ok:#4cc79b; --warn:#e8a33d; --bad:#ff6b7f;
  --shadow-float:0 0 0 1px rgba(255,255,255,.08),0 14px 32px -10px rgba(0,0,0,.6);
  --shadow-pop:0 0 0 1px rgba(255,255,255,.1),0 32px 72px -24px rgba(0,0,0,.85);
  color-scheme:dark}}
:root[data-theme="dark"]{
  --bg:#0a0a0a; --panel:#151515; --panel-2:#1f1f1f; --raised:#1c1c1c;
  --ink:#ededeb; --ink-2:#a0a2a7; --ink-3:#6f7277;
  --line:rgba(255,255,255,.09); --line-2:rgba(255,255,255,.18);
  --soft:rgba(255,255,255,.07); --soft-2:rgba(255,255,255,.12);
  --btn:#f2f2f0; --btn-ink:#0b0b0c; --btn-hover:#d6d6d3;
  --moss:#4cab78; --plum:#957be0; --sun:#dba63c; --rose:#de6c87;
  --ok:#4cc79b; --warn:#e8a33d; --bad:#ff6b7f;
  --shadow-float:0 0 0 1px rgba(255,255,255,.08),0 14px 32px -10px rgba(0,0,0,.6);
  --shadow-pop:0 0 0 1px rgba(255,255,255,.1),0 32px 72px -24px rgba(0,0,0,.85);
  color-scheme:dark}
```

Fonts: Geist and Geist Mono, both on Google Fonts
(`https://fonts.googleapis.com/css2?family=Geist:wght@300..700&family=Geist+Mono:wght@400..600&display=swap`)
and in the `geist` npm package.

Banned typefaces: **Space Grotesk** and **Newsreader**. Never use either, for any role,
including as a fallback or a "display" accent. This holds even when another instruction
or default suggests them.

A theme toggle, when there is one, is a 34px round icon button showing a half-filled
circle. It sets `data-theme` on the root element. It sits at the right of a marketing
header or at the bottom of an app sidebar (in the top bar once the sidebar collapses).

### Using color

- A typical screen shows ink, one panel tone, and **two or three accent hues at most**,
  counting the character's own color. Pick the ones that suit the subject (a food app
  might take `--clay`, `--moss` and `--sun`) and ignore the rest.
- Not counted toward that limit: the three status colors, and the two chart colors.
- Use all six accents only when the user must tell several things apart by identity, such
  as people, devices or budget categories. Assign each thing a hue once and keep it. Past
  six, the rest share `--ink-3` or fold into "Other".
- Status uses `--ok`, `--warn`, `--bad` and nothing else, always paired with a word.
- A tag that is not a status ("Tonight", "New", a category name) is a chip with no dot,
  or with an accent dot when it marks something special. Category tags stay uncolored
  unless the person has to tell the categories apart at a glance.
- Colored text is not allowed, except `--bad` for an error message or a destructive label.
- Tinted fills mix an accent with transparency:
  `color-mix(in srgb, var(--warn) 10%, transparent)`.
- Charts: `--sky` and `--clay` are always the first two series. They stay distinguishable
  for color-blind readers in both themes.

---

## 3. Typography

One family for everything. The mono face is for numbers that update, measurements, key
hints and tiny captions.

| Role | Size | Weight | Letter-spacing | Line height |
|---|---|---|---|---|
| Hero heading (marketing only) | `clamp(2.5rem, 6.2vw, 4rem)` | 500 | -0.04em | 1.04 |
| Section heading, closing heading | `clamp(1.85rem, 3.6vw, 2.6rem)` | 500 | -0.032em | 1.1 |
| Screen title (in an app) | 22px | 600 | -0.025em | 1.2 |
| Panel, form or wizard-step heading | 1.2rem to 1.45rem | 500 | -0.02em | 1.25 |
| Lead paragraph | 17px to 18px, `--ink-2` | 400 | 0 | 1.6 |
| Label, nav item | 13.5px to 14.5px | 500 | 0 | 1.3 |
| Button | 15px (44px size), 13.5px (34px size) | 450 | 0 | 1 |
| Supporting text, hint | 13px to 13.5px, `--ink-2` | 400 | 0 | 1.45 |
| Group header in a list, table header | 12px, `--ink-3` | 500 | 0 | 1.3 |
| Mono caption or number | 12px, tabular figures | 400 | -0.01em | 1.4 |
| Big number (stat, price, percent) | 24px to 40px | 500 | -0.04em | 1.1 |

Sizes by surface:

| Surface | Body text | Controls |
|---|---|---|
| Marketing page | 16px / 1.6 | 44px buttons; 34px in the header |
| App screen, and any slice of the app shown on a marketing page | 14px / 1.45 | 34px buttons and inputs |
| Standalone form (sign-in, setup, settings page) | 15px / 1.5 | 44px buttons and inputs |

Rules:

- Headings are **500**, never 700. The only 600 is small: the name that identifies a row,
  a brand wordmark, a screen title. In a long checklist, item names are 500.
- Headings get `text-wrap: balance`; paragraphs get `text-wrap: pretty`.
- Sentence case everywhere. No all-caps labels, no letter-spaced eyebrow text.
- Paragraphs max out near 35rem wide.
- Numbers that change or line up use `font-variant-numeric: tabular-nums`.
- A unit after a big number is small and quiet: **1.84** kg, **$19** / month.
- Turn on `-webkit-font-smoothing: antialiased`.

---

## 4. Layout and shape

- **Content width:** 64rem for marketing pages. Side gutter 20px.
- **Section rhythm (marketing):** one gap of `clamp(72px, 10vw, 120px)` between sections.
  A section heading sits 36px to 56px above its content.
- **Alignment:** the hero is centered. Most other sections are left-aligned, often as two
  columns: a heading on the left, text or a list on the right. Do not center everything.
- **Gaps:** lay out with flex or grid and `gap`. Common steps: 4, 6, 8, 10, 12, 16, 20,
  24, 28, 32 px. Inside a panel use 28px to 32px of padding (20px at phone width);
  inside a small floating card 14px to 16px.
- **Corners:** 24px for panels, cards and dialogs. 18px for the main sheet of an app.
  12px to 14px for inputs, tiles, floating cards and menus. 8px to 10px for rows, nav
  items and 34px inputs. 999px for buttons, chips, toggles and segmented controls.
- **Layers:** page (`--bg`), then a soft panel (`--panel`), then a tile or floating card
  (`--raised`). Never a soft panel inside a soft panel. In an app the order flips: the
  window is `--panel` and the sheet on it is `--bg`; a soft panel may sit on that sheet.
- **Borders and shadows:** a soft panel has neither. An input or tile gets a 1px outline
  drawn with `box-shadow: 0 0 0 1px var(--line)`. A hairline `--line` separates rows.
  `--shadow-float` is for small cards that sit on top of a panel; `--shadow-pop` is for
  dialogs, menus and a hero product window. Nothing else has a shadow.
- **Responsive:** everything works at 400px wide. Grids drop to one column, nav links hide
  or scroll sideways, tables scroll inside their own container. The page body never
  scrolls sideways.

---

## 5. Components

Starter styles. Copy these and build on them.

```css
/* Reset the starters assume */
*,*::before,*::after{box-sizing:border-box}
body{margin:0;background:var(--bg);color:var(--ink);font:400 16px/1.6 var(--font);-webkit-font-smoothing:antialiased}
h1,h2,h3,p,ul,ol,dl,dd,figure{margin:0} ul,ol{padding:0;list-style:none}
a{color:inherit;text-decoration:none}
button,input,select,textarea{font:inherit;color:inherit}
button{border:0;background:none;padding:0;cursor:pointer}
:focus{outline:none}
:focus-visible{outline:2px solid var(--ink);outline-offset:3px}
[disabled]{opacity:.5;pointer-events:none}

/* Buttons: pills. One filled, one soft, one ghost (ghost has no fill until hovered). */
.btn{display:inline-flex;align-items:center;justify-content:center;gap:8px;height:44px;padding:0 22px;
  border-radius:999px;font-size:15px;font-weight:450;white-space:nowrap;
  transition:background-color .15s,transform .15s var(--ease)}
.btn:active{transform:scale(.97)}
.btn--primary{background:var(--btn);color:var(--btn-ink)}
.btn--primary:hover{background:var(--btn-hover)}
.btn--soft{background:var(--soft)}
.btn--soft:hover{background:var(--soft-2)}
.btn--ghost:hover{background:var(--soft)}
.btn--sm{height:34px;padding:0 14px;font-size:13.5px}
.icon-btn{display:inline-grid;place-items:center;width:34px;height:34px;border-radius:999px;color:var(--ink-2)}
.icon-btn:hover{background:var(--soft);color:var(--ink)}
.link{font-weight:500;text-decoration:underline;text-decoration-color:var(--line-2);text-underline-offset:3px}
.link:hover{text-decoration-color:var(--ink)}   /* small inline actions: "Show whole week" */

/* Chip: a colored dot carries the state, the label stays ink. */
.chip{display:inline-flex;align-items:center;gap:6px;height:22px;padding:0 9px 0 8px;border-radius:999px;
  background:var(--soft);font-size:12px;font-weight:500;white-space:nowrap}
.chip::before{content:"";width:6px;height:6px;border-radius:50%;background:var(--c,var(--ink-3))}
.chip--plain{padding:0 9px} .chip--plain::before{display:none}

/* Announcement pill above a marketing hero */
.announce{display:inline-flex;align-items:center;gap:10px;padding:5px 5px 5px 12px;border-radius:999px;
  background:var(--soft);font-size:13px}   /* ends in a 22px round arrow badge on --soft-2 */

/* Segmented control: a thumb slides between options. */
.seg{position:relative;display:inline-flex;padding:3px;border-radius:999px;background:var(--soft)}
.seg button{position:relative;z-index:1;height:30px;padding:0 14px;border-radius:999px;font-size:13.5px;
  font-weight:500;color:var(--ink-2);transition:color .2s}
.seg button[aria-pressed="true"]{color:var(--ink)}
.seg__thumb{position:absolute;top:3px;left:0;height:30px;border-radius:999px;background:var(--raised);
  box-shadow:0 0 0 1px var(--line),0 1px 2px rgba(0,0,0,.08);
  transition:transform .35s var(--ease),width .35s var(--ease)}
/* place the thumb once with transition:none before enabling the transition, so it does not grow in on load */

/* Panel, tile, floating card */
.card{background:var(--panel);border-radius:24px;padding:32px}
.tile{background:var(--raised);border-radius:14px;padding:16px;box-shadow:0 0 0 1px var(--line)}
.float{background:var(--raised);border-radius:12px;box-shadow:var(--shadow-float)}

/* Fields */
.field{display:flex;flex-direction:column;gap:6px}
.field label{font-size:13.5px;font-weight:500}
.input{width:100%;height:44px;padding:0 14px;border:0;border-radius:12px;background:var(--raised);
  box-shadow:0 0 0 1px var(--line-2);font-size:15px;transition:box-shadow .15s}
.input--sm{height:34px;padding:0 10px;border-radius:10px;font-size:14px}   /* inside an app */
.input::placeholder{color:var(--ink-3)}
.input:hover{box-shadow:0 0 0 1px var(--ink-3)}
.input:focus{outline:none;box-shadow:0 0 0 2px var(--ink)}
.hint{font-size:13px;color:var(--ink-2)}
.field.is-bad .input{box-shadow:0 0 0 2px var(--bad)}
.field__msg{font-size:13px;color:var(--bad)}
select.input{appearance:none;padding-right:34px;background-repeat:no-repeat;background-position:right 12px center;background-size:14px;
  background-image:url("data:image/svg+xml,%3Csvg xmlns='http://www.w3.org/2000/svg' viewBox='0 0 16 16'%3E%3Cpath d='M4 6.5l4 4 4-4' fill='none' stroke='%238f9298' stroke-width='1.6' stroke-linecap='round' stroke-linejoin='round'/%3E%3C/svg%3E")}

/* Radio tile: a full-width choice with a title and one line of description */
.choice{display:flex;align-items:center;gap:12px;padding:12px 14px;border-radius:12px;background:var(--raised);
  box-shadow:0 0 0 1px var(--line);cursor:pointer}
.choice:has(input:checked){box-shadow:0 0 0 2px var(--ink)}
.choice:has(input:focus-visible){outline:2px solid var(--ink);outline-offset:3px}
.choice input{appearance:none;width:18px;height:18px;margin:0;border-radius:50%;box-shadow:inset 0 0 0 1.5px var(--ink-3);transition:box-shadow .2s var(--ease)}
.choice input:checked{box-shadow:inset 0 0 0 5.5px var(--ink)}

/* Checkbox and checklist row */
.check{appearance:none;width:18px;height:18px;margin:0;border-radius:6px;box-shadow:inset 0 0 0 1.5px var(--ink-3);
  transition:background-color .15s,box-shadow .15s;cursor:pointer}
.check:checked{background:var(--ink);box-shadow:none}
/* the check mark is a 12px inline SVG laid over the box (stroke var(--bg), 1.8px, round caps), shown when checked */
.is-done{color:var(--ink-3);text-decoration:line-through}

/* Switch */
.switch{position:relative;width:42px;height:26px;border-radius:999px;background:var(--soft-2);transition:background-color .25s}
.switch::after{content:"";position:absolute;top:3px;left:3px;width:20px;height:20px;border-radius:999px;
  background:var(--fixed-white);box-shadow:var(--shadow-knob);transition:transform .35s var(--ease),width .2s var(--ease)}
.switch:active::after{width:25px}
.switch[aria-checked="true"]{background:var(--ok)}
.switch[aria-checked="true"]::after{transform:translateX(16px)}

/* Slider: 4px track filled with ink up to the thumb. The hard-stop linear-gradient is
   only a way to paint the fill; set --fill from script as a percentage. */
input[type=range]{appearance:none;-webkit-appearance:none;width:100%;height:20px;margin:0;background:none;cursor:pointer;--fill:30%}
input[type=range]::-webkit-slider-runnable-track{height:4px;border-radius:2px;background:linear-gradient(var(--ink),var(--ink)) 0/var(--fill) 100% no-repeat var(--soft-2)}
input[type=range]::-moz-range-track{height:4px;border-radius:2px;background:linear-gradient(var(--ink),var(--ink)) 0/var(--fill) 100% no-repeat var(--soft-2)}
input[type=range]::-webkit-slider-thumb{-webkit-appearance:none;width:20px;height:20px;margin-top:-8px;border-radius:50%;background:var(--fixed-white);box-shadow:var(--shadow-knob)}
input[type=range]::-moz-range-thumb{width:20px;height:20px;border:0;border-radius:50%;background:var(--fixed-white);box-shadow:var(--shadow-knob)}

/* Progress bar and meter: thin, ink */
.bar{height:4px;border-radius:2px;background:var(--soft-2);overflow:hidden}
.bar>i{display:block;height:100%;border-radius:2px;background:var(--ink);transition:width .6s var(--ease)}

/* Rows */
.row{display:flex;align-items:center;gap:10px;min-height:42px;padding:6px 10px;border-radius:10px;transition:background-color .12s}
.row:hover{background:var(--soft)}
.row[aria-selected="true"]{background:var(--soft-2)}

/* Stat row: one strip divided by hairlines, not separate cards. Set the column count to
   the number of figures; at phone width use two columns and add hairlines between rows. */
.stats{display:grid;grid-template-columns:repeat(4,minmax(0,1fr));border-block:1px solid var(--line)}
.stats>div{padding:14px 24px} .stats>div+div{border-left:1px solid var(--line)}
.stats dt{font-size:12.5px;color:var(--ink-2)}
.stats dd{font-size:24px;font-weight:500;letter-spacing:-.035em;font-variant-numeric:tabular-nums}
.stats dd small{font-size:13px;font-weight:400;letter-spacing:0;color:var(--ink-3)}

/* Toast: an ink pill at the bottom center */
.toast{display:flex;align-items:center;gap:14px;min-height:42px;padding:8px 8px 8px 18px;border-radius:999px;
  background:var(--btn);color:var(--btn-ink);font-size:14px;box-shadow:var(--shadow-pop)}
.toast button{height:28px;padding:0 12px;border-radius:999px;font-size:13px;font-weight:500;
  background:color-mix(in srgb,var(--btn-ink) 16%,transparent)}
.toast button:focus-visible{outline-color:var(--btn-ink)}

/* Scrim behind a dialog or command menu, and the box on it */
.scrim{position:fixed;inset:0;display:grid;place-items:center;padding:20px;
  background:color-mix(in srgb,var(--bg) 55%,transparent);backdrop-filter:blur(6px)}
.dialog{width:min(400px,100%);padding:28px;border-radius:24px;background:var(--raised);box-shadow:var(--shadow-pop)}

/* Sticky marketing header: the one translucent surface */
.top{position:sticky;top:0;z-index:9;height:60px;background:color-mix(in srgb,var(--bg) 82%,transparent);backdrop-filter:saturate(160%) blur(14px)}

/* Key hint and mono text */
.kbd{font:500 11px/1 var(--mono);padding:3px 5px;border-radius:5px;background:var(--soft);color:var(--ink-2)}
.mono{font-family:var(--mono);font-size:12px;font-variant-numeric:tabular-nums;letter-spacing:-.01em}
```

Placing the segmented thumb:

```js
function placeThumb(seg) {                       // call on load, on click, on resize,
  const on = seg.querySelector('[aria-pressed="true"]'), th = seg.querySelector('.seg__thumb');
  th.style.width = on.offsetWidth + 'px';        // and again whenever a hidden container is shown
  th.style.transform = `translateX(${on.offsetLeft}px)`;
}
```

How each piece behaves:

- **Buttons.** One filled button per view; everything else is soft or ghost. A "view" is
  what the person is deciding on at one time:
  - On a marketing page, the header, the hero and the closing panel may each carry the
    filled button, since it is the same action repeated. A product window shown on the
    page uses soft buttons only.
  - In an app, one per screen. When a form or dialog opens, its submit becomes the filled
    button and the screen's own filled button drops to soft until it closes.
  Labels say exactly what happens ("Add printer", not "Submit"). A destructive button is a
  soft button with `--bad` text. A busy button shows a 14px ring spinner and a
  present-tense label ("Signing in").
- **Chips.** For status and short tags. The dot may pulse gently while something is in
  progress.
- **Segmented control.** For two to four mutually exclusive views or filters. Prefer it
  over tabs and dropdowns. Put it next to the thing it filters.
- **Floating card.** A small card with `--shadow-float`, used to show a slice of the real
  product inside a marketing panel: a message, three list rows, a tiny chart.
- **Inputs.** Label above, hint or error below.
  - A wrong value shows its error when the person leaves the field. An empty required
    field shows its error only on submit.
  - Errors clear as soon as the person types. The next button stays enabled; pressing it
    reveals what is missing and focuses the first problem.
  - An error about the whole step (a split that does not add up) is one line of `--bad`
    text directly above the buttons.
- **Radio tiles.** The chosen tile has a 2px ink outline. Keyboard focus is a separate
  ring 3px outside it, so the two never look the same.
- **Checklist.** A checked row turns `--ink-3` with a strike-through and stays where it is
  until the list is filtered or refreshed. Show progress with a thin bar and a mono count.
  When everything is checked, the rows stay and the finished message appears beneath them.
- **Focus rings.** Inside a box that clips its contents (a menu, a scrolling list), draw
  the ring inside the item with `outline-offset:-2px` so it is not cut off.
- **Slider.** The current value sits beside the label in mono and updates as the thumb
  moves.
- **Rows and tables.** No grid lines. Rows highlight with `--soft` on hover and `--soft-2`
  when selected. The cell that names the row is 600 weight wherever it sits; secondary
  cells are `--ink-2`; numbers are mono. At phone width a row with many columns stacks:
  the name on top, the numbers in one mono line beneath. Groups within a list get a 12px `--ink-3` header
  with a count, and 16px of space above.
- **Settings list.** Rows divided by hairlines: title and one-line description on the
  left, the control on the right. Changes save themselves and a small mono "Saved" fades
  in beside the heading for about 1.5 seconds.
- **Toast.** Stays 3.5 seconds, or 6 with an Undo button. If the message wraps, the
  radius drops to 22px. Prefer do-then-undo over asking "are you sure?".
- **Dialog.** Only for things that cannot be undone. Says what will happen in plain
  words. The safe choice is the soft button on the left; the action is the filled button
  on the right. Escape and a click on the scrim both cancel.
- **Command menu.** Apps with a sidebar get one. It opens from a search-shaped button in
  the sidebar with a key hint (`Ctrl K`, or `⌘K` on a Mac). A 560px box with 18px corners
  and `--shadow-pop`, placed about 18% down the screen on the scrim: an input on top, a
  short list below, arrow keys and Enter.
- **Accordion.** Question rows divided by hairlines, a plus that rotates into a cross,
  the answer sliding open.
- **Icons.** 16px line icons, 1.5px stroke, round caps, `currentColor`. No filled icon
  sets, no emoji.
- **Empty and finished states.** One sentence that says what will appear here, or what
  was just completed, and one button for the next step. This is where the living detail
  may appear larger.

---

## 6. Motion

| What | How |
|---|---|
| Hover and press | 150ms color change; buttons scale to 0.97 on press |
| Things that travel (thumb, switch, accordion) | 350ms to 400ms, `--ease` |
| Something appearing (dialog, toast, inline form, next step) | 200ms to 450ms: fade plus an 8px rise, `--ease` |
| Hero entrance (marketing only) | see below |
| A number changing after an action | count to the new value in about 350ms |
| In progress | a slow opacity pulse on a 6px dot; a ring spinner in a button |

Hero entrance: a CSS animation that starts by itself on load and is finished within about
1.5 seconds. Each word of the heading tips up into place, 55ms after the one before
(`from{opacity:0; transform:translateY(45%) rotateX(-40deg)}`, 0.9s, `--ease`, with
`perspective:1200px` on the heading). The character inside the heading counts as a word.
Everything else in the hero, the product window last, rises once
(`from{opacity:0; filter:blur(10px); transform:translateY(10px)}`, 0.8s to 1s).

- Outside the hero, nothing starts invisible. No scroll-triggered reveals.
- Numbers are already at their value on load. They do not count while a slider is being
  dragged; they count only after a discrete action.
- No parallax, no scroll-jacking, no looping decoration, no bouncy overshoot except in
  the living detail. (Its idle blink or glance is behavior, not decoration.)
- Honor `prefers-reduced-motion`: keep the state change, drop the travel.

---

## 7. The living detail

Every product gets **one** small interactive character or motif that makes it feel alive.
It is the only playful thing in an otherwise calm interface, which is why it works. "One"
means one idea: the same character may appear in more than one place, as set out below,
but there is never a second kind of playful element.

### Choosing it

It must come from what the product is about. Start from the logo or the subject and ask
what that thing would naturally do if it noticed the person using it.

- A meal planner whose logo is a little chef: the chef's eyes follow the cursor, and the
  chef perks up when a recipe is added.
- A plant care app: the sprout in the logo leans toward the cursor like it leans to light.
- An envelope budgeting app: a note peeks out of the envelope toward the cursor, and
  tucks itself in when the budget is saved.
- A weather app: the sun squints when you hover it and the clouds drift from the pointer.
- A notes app: the pen nib in the logo points at whatever you are typing.

Do not default to eyes; use them only when the product has a character with a face. If
the product already has a logo or mascot, animate that. Do not invent a mascot for a
product that already has a logo.

### Where it goes

| Surface | Where | Size |
|---|---|---|
| Marketing page | In the header logo, set inline in the hero heading like a word, and once more in the closing panel. Every instance is live. | 22px in the header, about 0.9em in the heading, 56px in the closer |
| App screen | In the logo at the top of the sidebar or header, always present and quietly reacting. A larger copy may appear only in an empty state or a finished state. Never in rows, cards or tables. | 28px in the logo, 44px in an empty state |
| Standalone form or sign-in | One instance, centered at the top of the panel, present throughout and reacting to what the person does. | 56px to 64px, large enough to be noticed |

### How it behaves

- It **follows attention**: it tracks the pointer smoothly, limited to a few pixels or
  degrees of travel, and eases toward its target instead of snapping. In a form it
  follows the field being typed in, and looks away from a password.
- It **rests**: when the pointer is idle or absent (touch screens), it does something
  small every few seconds, such as a blink or a glance.
- It **reacts to state** in two or three ways at most: pleased when something succeeds,
  asleep or still when idle, a quick shake for an error. Its default pose is the content
  one; a page never loads with it looking unhappy.
- It **responds to touch**: a tap or click gives a small hop or wiggle.
- It never blocks a control, never carries information the user needs, never makes sound,
  and under `prefers-reduced-motion` it only changes pose without travelling.
- It is small: an inline SVG and well under 100 lines of script. No animation libraries.

### Drawing it

- Flat shapes, no outlines, no gradients. It should read at 20px and look good at 64px.
- One accent color for the body. Details on top of the body use `--fixed-white` and
  `--fixed-ink`, which do not flip in dark mode.
- White parts must sit on the accent body, never directly on the page, or they vanish in
  the light theme.
- A second object (a pot, a plate, an envelope flap) may be `--ink` or a darker mix of
  the same accent.
- A monochrome version, for a logo that should stay black and white: body `--ink`,
  details `--bg`.

### Following the pointer

```js
// Any element with data-follow leans toward the pointer, easing as it goes.
//   <g data-follow="3">                 slides up to 3 units (eyes, a hat, a note)
//   <g data-follow="12" data-turn="24 40">  rotates up to 12 degrees around the point 24,40
//                                           (a stem, a coin, a needle)
const still = matchMedia('(prefers-reduced-motion: reduce)');
let target = null, raf = 0, parts = [];
function scan() {                                   // call again after adding one to the page
  parts = [...document.querySelectorAll('[data-follow]')].map(el => ({ el, x: 0, y: 0 }));
}
function frame() {
  raf = 0; let moving = false;
  for (const p of parts) {
    const r = (p.el.ownerSVGElement || p.el).getBoundingClientRect(), max = +p.el.dataset.follow;
    let tx = 0, ty = 0;
    if (target && r.width && !still.matches) {
      const dx = target.x - (r.left + r.width / 2), dy = target.y - (r.top + r.height / 2);
      const d = Math.hypot(dx, dy) || 1, k = Math.min(1, d / (r.width * 1.2 + 40));
      tx = dx / d * max * k; ty = dy / d * max * k;   // a near pointer moves it less
    }
    p.x += (tx - p.x) * 0.2; p.y += (ty - p.y) * 0.2; // ease toward the target
    if (Math.abs(tx - p.x) + Math.abs(ty - p.y) > 0.02) moving = true;
    p.el.setAttribute('transform', 'turn' in p.el.dataset
      ? `rotate(${p.x.toFixed(2)} ${p.el.dataset.turn})`
      : `translate(${p.x.toFixed(2)} ${p.y.toFixed(2)})`);
  }
  if (moving) kick();
}
const kick = () => { if (!raf) raf = requestAnimationFrame(frame); };
const look = point => { target = point; kick(); };   // look({x, y}) at anything; look(null) to rest
addEventListener('pointermove', e => look({ x: e.clientX, y: e.clientY }), { passive: true });
document.documentElement.addEventListener('pointerleave', () => look(null));
scan();
```

Build the rest on top of this:

- **Watching a field:** on focus and input, call `look()` with a point at the field's left
  edge plus the width of the typed text (measure it with a canvas `measureText`). Call
  `look(null)` on blur.
- **Resting:** a timer every few seconds that, if the pointer has not moved lately, adds
  a pose class for about 120ms (a blink) or calls `look()` at a random point (a glance).
- **Poses:** CSS classes on the SVG such as `is-happy`, `is-asleep`, `is-shy`, each
  changing a shape or two. A hop or shake is a short CSS keyframe animation.
- Give the SVG parts classes and color them from CSS with the tokens.

---

## 8. The three kinds of surface

**Marketing page.** Sparse and centered at the top, then left-aligned.
1. A slim sticky header (60px): logo, three or four links, a theme toggle, a soft button
   and a filled button, both 34px.
2. Hero: an announcement pill, a huge medium-weight heading with the living detail set
   inline, one muted sentence, two 44px pill buttons.
3. A product window directly under the hero: a `--panel` frame with 24px corners, 14px
   padding and `--shadow-pop`. Inside, a slim title row and then either raised tiles or
   one `--bg` sheet with 18px corners. It shows a real, working slice of the product at
   app sizes (14px text, 34px controls). No sidebar. This is where the page is allowed to
   be dense. At 400px, columns inside it stack.
4. A two-column statement: big heading left, two short paragraphs right.
5. Features as a two-column grid of soft panels. Each has a short title, one sentence, and
   a floating card at the bottom showing the feature with real content. With an odd
   number, the last panel spans both columns and puts its text and card side by side.
6. Pricing: a segmented control and three equal panels; only the recommended plan has the
   filled button.
7. Questions: heading left (sticky), accordion right.
8. One closing panel, centered, padding `clamp(40px, 7vw, 80px)`: the living detail, a
   section-size heading and one filled button.

**App screen.** Quiet frame, dense content.
- The window background is `--panel`, with 12px to 16px of padding around everything. A
  sidebar (about 224px) sits directly on it; the main content is one `--bg` sheet with
  18px corners and a hairline outline.
- Sidebar, top to bottom: the logo with the product or workspace name beside it; a search
  button with a key hint; five or so nav items with line icons and quiet mono counts; the
  user and the theme toggle at the bottom.
- The sheet has a title row (22px title, one filled 34px button on the right), an
  optional stat row, then the main content.
- One main list: its segmented filter sits in the title row, and an inspector column
  (about 350px, divided by a hairline) shows detail for the selected row: identity, the
  one big number, a few label and value pairs, actions, a chart, recent activity.
- Two related lists: put them in two columns divided by a hairline, each with its own
  heading and its own filter beside that heading.
- A secondary block that is not a list of the main thing (a checklist, a reminder) is a
  soft panel under the main list.
- Adding or editing something: an inline soft panel that opens within the sheet near the
  button that opened it, with 34px inputs. Not a dialog.
- At 400px: the sidebar becomes a top bar (logo left; search and user as icon buttons
  right, then the theme toggle) with the nav scrolling sideways beneath it. The sheet
  keeps its corners and outline, and its columns stack: list, then inspector, then any
  secondary panel.

**Standalone forms** (sign-in, setup, settings pages).
- One soft panel per task, 28px padding, about 400px wide, centered on the page, with the
  living detail at the top.
- A wizard covers one topic per step (two or three closely related fields are fine), with
  a thin three-segment progress line and "Step 1 of 3" in mono. "Back" is a ghost button
  on the left and is hidden on the first step. The next action is filled, on the right,
  and names what comes next.
- Show a live preview when the person is choosing how something looks or is named.
- The last screen is a short, specific confirmation ("Voron-07 is on the farm."), not
  "Success!". The progress line is full, the caption reads "Done", and one button leads
  onward.

---

## 9. Charts and data

- Lines are 2px with round joins. Grid lines are `--line`; axis text is 10.5px mono in
  `--ink-3`. Three or four ticks are enough.
- Label the end of each line directly with its name and latest value, in `--ink-2`. If
  the plot would be narrower than about 260px, drop the end labels and rely on the legend.
- Two or more series also get a small legend (an 8px dot and a name). A single series
  needs no legend; the chart's heading names it.
- End labels show the latest value, so they belong on charts over time. A profile over
  distance or any other non-time axis has no end label.
- Hovering or touching shows a vertical hairline, a dot on each line, and a small floating
  card with the exact values, kept inside the chart's bounds. Text in the card is ink;
  only the dots are colored.
- Bars and meters are 4px and ink. They take color only when the segments are categories
  the person has to tell apart; a stacked bar stays 4px with 2px gaps between segments.
- Never two y-axes. Never color as the only way to tell things apart.

---

## 10. Words

- Plain and short, the way a capable person would say it out loud. Active voice.
- Name things the way the user does, not the way the system does.
- Buttons say what happens. Confirmations say what happened, specifically.
- Errors say what went wrong and how to fix it: "That is not an IP address. It should look
  like 192.168.1.42." No apologies, no "Oops".
- Use real, plausible content in every example. No lorem ipsum, no "Item 1".
- No exclamation marks, no emoji, no marketing superlatives.

---

## 11. Do not

- Bold headings, all-caps labels, or more than one typeface.
- Space Grotesk or Newsreader, anywhere.
- Decorative gradients, glows, glassy cards, tinted section backgrounds, illustrations.
- Colored buttons, colored headings, colored icons, or an "accent color" used for emphasis.
- Borders around panels, or shadows on things that are not floating.
- Square or slightly rounded buttons. Buttons are pills.
- A soft panel inside a soft panel. A grid of identical stat cards.
- Two filled buttons competing in one view.
- A second kind of playful element. No confetti, no second mascot, no animated backgrounds.
- The living detail repeated in rows, cards or anywhere it is not listed in section 7.
- A "confirm" dialog where an Undo would do.
- A screen that opens empty.

---

## 12. Before shipping

- [ ] With color removed, is everything still understandable?
- [ ] Is there one filled button per view, and one living detail?
- [ ] Does the living detail come from this product's subject, is it large enough to be
      noticed, and is it placed where section 7 says for this surface?
- [ ] Are headings weight 500, is every color a token, and is the typeface the one this
      guide names (never Space Grotesk or Newsreader)?
- [ ] Does the screen open filled with realistic content?
- [ ] Does it work at 400px wide, in light and dark, by keyboard, and with reduced motion?
- [ ] Is every label, number and message real and specific?
