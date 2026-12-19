# Player Guide — DualRoleAdventure (LocalMultiControl)

> 中文版指南：[PLAYER_GUIDE.zh-CN.md](PLAYER_GUIDE.zh-CN.md)
>
> This page only covers **how to use the current version**. For what changed in each version, see [CHANGELOG.md](CHANGELOG.md).

Control 2–12 characters by yourself in Slay the Spire 2's multiplayer mode, on one machine, with no network.

## Install & enable

1. Subscribe on the Steam Workshop; for a manual install, download the zip from
   [Releases](https://github.com/nanthepsmith-droid/STS2_DualRoleAdventure/releases) and **extract the whole archive**
   into `<game>\mods\DualRoleAdventure\` — it should contain `DualRoleAdventure.json`, the thin loader
   `DualRoleAdventure.dll`, and both payloads under `lib\0.111.0\` and `lib\0.114.0\`
   (the loader picks the matching one at startup; do not copy the dll alone or drop the `lib\` directory).
2. Launch the game → `Settings → Mods` → enable **多角色冒险 (DualRoleAdventure)**. Restart if prompted.

## Starting a run

1. Main menu → **Multiplayer → Host**. This page shows **our card plus the five official ones** (Standard /
   Daily / Blitz / Dread / Custom). The official cards are the **vanilla online modes** and still work exactly
   as before when the mod is installed (the mod coexists — it never takes over an official entry).
2. Five ways to start a local multi-character run:
   - **"Local Multi-Control" (单人多角色) card** — a normal local run (2–12 characters);
   - **"Local Custom Run" (本地·自定义模式) small button** below the card row — local run with seeds and custom rules;
   - **"Local Daily Run" (本地·每日挑战) small button** — local multi-character Daily Climb (max 4 seats, see below);
   - **"Local Dread Run" (本地·恐惧) / "Local Blitz Run" (本地·闪电战) small buttons** — local multi-character
     runs of the two new modes (see below; these buttons only appear once the official mode is unlocked).
3. In character select:
   - **`+` / `-`** — add/remove local characters (2–12; duplicates allowed)
   - **`Tab` / `Shift+Tab`** — switch which character you're editing
   - Pick a character and ready up for each slot, then start as usual.
   - ⚠ **More seats cost more performance**: with third-party "content-heavy" mods installed (YUI series /
     figure_Saya / Koishi / newsanguo — mods that hook into combat dispatch), a 5–12 seat run may only reach
     10–20 fps. With those mods, **stay at 4 seats or fewer**; see the *Performance* section of the
     [README](README.md) for the criterion. Hextech Runes is a different case (it pushes the whole-fight
     listener list past vanilla's capacity ⇒ a resize on every dispatch) and is **already fixed** by
     `ThirdPartyHotPathFix` — with it installed, try 12 seats again.

### Local Daily Climb

Enter via the **"Local Daily Run"** button under the card row (the official "Daily" card above it keeps the
vanilla online flow):

- **Max 4 seats** — the Daily multiplayer mode itself caps at 4 players; extra seats are clamped back to 4.
- **Characters come from the date** — Daily characters are assigned from a "date + player count" seed and
  **cannot be picked or randomized** (same rule as vanilla).
- **Never uploads to the Daily leaderboard** — local seats are fake local players and would pollute the
  board, so the mod **skips the upload** in local multi-character Daily runs only (log anchor
  `DAILY_SCORE_SKIP`); official online Daily and solo Daily behave exactly as before.
- **Works online and offline** — online it uses the game's time server; offline it falls back to local
  time (entering takes a little longer, which is normal).
- The Daily screen supports Vakuu hosting checkboxes, the `-/+` player-count panel and seat switching.

### Local Dread / Blitz runs

Enter via the **"Local Dread Run" (本地·恐惧) / "Local Blitz Run" (本地·闪电战)** buttons under the card row
(the official "Dread" / "Blitz" cards above them keep the vanilla flow):

- **Up to 12 seats**, same as a normal local run; both screens have the `-/+` panel, seat switching and Vakuu
  hosting checkboxes.
- **Characters are picked by hand** (multiplayer Dread forbids random/rotating characters; Blitz allows Random).
- **Blitz chests give every player 2 relics** (that is how the game has worked since 0.114: the pool is
  `players × 2` and everyone picks once per round, two rounds in total). The mod no longer changes this
  rule — it only makes sure **every seat can pick for itself** (no random auto-votes); with many seats the
  grid shrinks automatically so everything still fits.
- **Blitz shops are per character**: switch to a seat and you see that seat's own three choices (same as
  vanilla multiplayer).

## Vakuu (AI auto-play)

Any character can be handed to the built-in autoplayer ("Vakuu"):

- On the character-select screen: toggle per character, or toggle **all** at once.
- Controller: `Y` toggles the highlighted character, `LT + Y` toggles everyone.
- Vakuu characters play their turns automatically; when no Vakuu character can act, control returns to you.

### Vakuu Form (on by default)

Optional upgraded hosting mode. When enabled, checked characters receive a separate relic
【瓦库形态 / Vakuu Form】("Letting Vakuu play counts as you winning") instead of the
permanent earring, and Vakuu plays **in the background** — the game no longer switches
to them, and they play their entire hand every turn.

Configure via `%APPDATA%\SlayTheSpire2\vakuu_autopilot.json`
(reloaded at the start of each run), or in game via **Settings → General → 瓦库托管**
(a native-looking submenu; changes apply immediately):

| Key | Default | Effect |
|---|---|---|
| `useVakuuForm` | `true` | Master switch (on by default since 2026-12-06 = the user's current config) |
| `playAllCards` | `true` | Play the whole hand (hard cap 60 cards as a safety fuse) |
| `backgroundMode` | `true` | Never switch foreground to Vakuu; a safety net hands control back if a dialog stalls >12s (combat) / >8s (event) |
| `suppressVanillaEarring` | `true` | Suppress the vanilla Whispering Earring auto-play hook for Form holders (+1 energy kept) |
| `autoClaimCards` | `true` | Auto-claim Vakuu's post-combat card rewards (leftmost), gold and relics |
| `autoClaimGoldRelics` | `true` | Auto-claim gold & relic rewards |
| `autoClaimPotions` | `true` | Auto-claim potion rewards. If the belt is full: drink a Blood Potion first to free a slot; otherwise take the reward only if its rarity beats the lowest potion on the belt (discarding it) |
| `autoChooseEvents` | `true` | Auto-pick options for non-shared events (first/last/random via `eventChoiceMode`). Lethal options are rejected; combat/minigame/unknown situations stop and wait for you |
| `eventChoiceMode` | `random` | Event option strategy: `first` / `last` / `random` |
| `cardPickMode` | `last` | In-combat effect card picks (synthesis, choose-N, …): `first` / `last` / `random`. Card rewards always claim leftmost |
| `autoRestChoice` | `true` | Auto-pick rest sites: below 50% HP heal the lowest (self rest / mend ally); otherwise Evolve > Clone (demoted as more Clone cards pile up) > Hatch > Kindle > Lift > Cook (2+ junk) > Dig > Restore pet > Smith; sleep/mend last; Smith checks whether a card can still be upgraded (repeatable-upgrade cards like Dingy Dagger keep counting); tents pick everything |
| `neowAutoChoose` | `false` | Also auto-pick Neow bonuses |
| `autoUsePotions` | `true` | Auto-use potions in combat by a per-potion rule table: heals at <50% HP, Fruit Juice on pickup, buffs/debuffs/card potions on round 1 of Elite/Boss fights, defensive potions before end turn when enemy intent damage is high, character-specific potions thrown to the matching teammate, Duplicator/Gigantification to the human player first, targeted picks for Ashwater/Gambler's Brew/etc., Foul Potion only thrown at merchants for gold, mod potions consumed at a random round in normal fights. With White Beast Statue / Delicate Frond / Petrified Toad, extra potions are used (lowest rarity first) to free potion slots: Statue = keep 1 slot open (guaranteed potion drop after combat); Frond = dump as many common/uncommon as possible (it refills empty slots at combat start); Toad = common only, keep 1 slot open (it grants a potion-shaped rock at combat start). Common potions are used directly; uncommon/rare ones still have to pass their own usage conditions (only the "elite/boss only" restriction is relaxed to normal combats). Event-rarity, the rock, and auto-trigger potions (e.g. Fairy in a Bottle) are never dumped |

### What Vakuu handles automatically

With the switches above on, a backgrounded Vakuu also claims their combat/event rewards,
resolves non-shared events, picks rest-site options, uses potions per the rule table, and
throws Foul Potions at merchants. Shared events and the Crystal Sphere stay manual;
shopping can optionally be handed to Vakuu via "Auto-buy cards" (below).

**Keep the Vakuu Form relic** (on by default): third-party "devour relics" effects (e.g. TouhouAncients'
Bottomless Stomach) can no longer remove the Vakuu Form relic; if it is ever lost, Vakuu keeps autopiloting
via the configured Vakuu players and re-grants the relic. Turning this off restores the old behavior.

> Features not tied to Vakuu autopilot (cross-character card rewards, stat badges, skipping draw
> animations, …) live at the end of the settings page under their own "Other settings" section and work
> even when Vakuu autopilot is off.

### In combat: which card, at whom, how fast

- **"Combat Decision Brain"** (inside "Vakuu autopilot", config key `vakuuBrain`, default **Scored**)
  decides **which card Vakuu plays and at whom** in combat.
  - **Heuristic**: plays the leftmost playable card — the mod's long-standing behavior, most
    stable and predictable.
  - **Scored**: scores every playable card and takes the best — Powers / 0-cost / "this one kills an
    enemy" cards rank higher; when below half HP or **facing a lethal hit this turn** it prioritizes
    Block (and then **only picks among Block cards**, so a higher-scoring attack cannot push the
    life-saving card aside); AoE cards are worth more against multiple enemies; **X-cost cards are saved
    for last as long as any other card can be played** (to maximize X); ties go to the leftmost card.
    For single-enemy cards it **prefers a killable target, otherwise the enemy with the lowest effective
    HP** (focus fire); ally buffs go to human players first.
    Attacks are weighted by **actual damage** and Strikes/Defends are downgraded (same cost favors
    effect attacks); against **unkillable** enemies (infinite HP / depleted shell this turn) pure-damage
    attacks are skipped while **effect attacks** (draw / debuff / Block) still get played at a lower score.
    **It preserves resources**: with Ice Cream, "zero-value" cards (0-damage attacks, pure Block skills
    when enemies do not attack this turn) are held; with Pael's Tears, cards that would spend the last
    energy are held by default (exceptions: a lethal hit this turn, or incoming damage ≥ half HP / lethal).
    **Block doubling** (Pael's Legion awake / Vambrace / Unmovable / Shadow Merge) sorts by the doubled
    Block; **when a non-minion enemy is killable**, Feed / The Hunt / Hand of Greed (and cards whose text
    says "Fatal") rank higher.
  - **Play order & hold rules** (both Heuristic and Scored):
    - **Play Grand Finale first**: when the draw pile is empty (so it is playable) and a normal,
      damageable enemy is present, it is played before any other card.
    - **Never waste a card whose condition is not met**: cards that would resolve for nothing stay in hand —
      e.g. cards needing a card exhausted this turn / a poisoned enemy / an orb / a pierced target / another
      card in hand, and attack/block cards whose calculated value is 0. They are played normally once their
      condition holds.
    - **Leave kills for teammates' Fatal cards**: when another player (human or Vakuu) holds a playable card
      with a kill bonus (Feed / The Hunt / Hand of Greed and similar) that can kill a non-minion enemy right
      now, Vakuu will not take that kill (non-lethal damage is still dealt); minions, lethal lines and its
      own kill-bonus cards are exempt.
  - **Auto**: not wired to an external solver yet (that direction is shelved); the mode is kept and
    behaves exactly like Heuristic.
  - Scoring **reuses the game's own preview/resolve pipeline** for damage / block / hit count (Vulnerable,
    Weak, Frail, Strength/Dexterity, Pen Nib, Intangible, block doubling and relic/power/enchant modifiers
    all match the card preview); the kill check uses the game's damage preview and **effective HP =
    current HP + Block**. It still has **no cross-turn planning**; switch back to Heuristic anytime if it
    feels off. All three modes only affect in-combat plays — never card picks, events or shops.
- **Faster Vakuu card plays** (off by default): skips the card-pile animations during Vakuu's automatic
  plays — measured roughly 3x faster per card, data unchanged. The queue mode and concurrent mode below
  also benefit (queue-mode plays skip the card's travel animation into its pile).
- **Vakuu plays via action queue** (on by default): Vakuu's plays enter the game's multiplayer action
  queue instead of the legacy in-place autoplay, so with multiple Vakuus their plays interleave instead
  of running strictly one-by-one. Queue plays still skip the trailing wait and the result-pile tweens
  (the "card flies out of hand" animation cannot be skipped), so they remain a little slower per card
  than the in-place path.
- **Concurrent Vakuu plays** (on by default, requires queue mode): multiple Vakuus no longer wait for
  each other, and when you play a card or end your turn your action jumps the queue immediately
  (yielded Vakuu plays are simply replayed next round — nothing is lost).
- **Vakuu view mode** (three modes, default "never follow"): Vakuu no longer steals your camera while
  autopiloting. "Key moments only" peeks at Vakuu's turn start for about a second and returns;
  "always follow" restores the old feel. The safety nets that hand control back to you are unaffected.

### Card picks, events and stats

- **Personal preference recorder** (on by default): records your own card-reward/event choices to
  `personal_stats.json` (only human decisions; Vakuu's automated picks are excluded; only finished runs count).
- **Personal-stats decision assist** (on by default): Vakuu prefers your own stats when picking cards/events,
  falling back to community stats when samples are thin. The "preference tier" cycles
  Character-first / Volume-first / Character-only. With it enabled, Vakuu also picks event options by your
  own option pick-rate + win-rate (same policy as card picks) instead of first/last/random.
- **Personal stat badge** (on by default): shows your own pick/win percentages (XX%) with hover details on
  card rewards / shop / event buttons; data source has three modes (personal only / personal+community fallback /
  blended) and the badge corner is selectable (default bottom-right; since 2026-12-06).

### Shop automation

> ⚠ **Only applies to the seat you have switched to**: auto-buying is triggered when the shop UI binds to a
> character (shops are settled per controlled character). To let a Vakuu seat buy, **switch to it first**
> (`Tab` / `Shift+Tab`) — then it picks, pays and buys card removal on its own. While you stand on another
> character it buys nothing. Switch to each Vakuu seat once; **each seat auto-buys only once per shop**.
> **The fake merchant (Merchant ???) works the same way**: it is a custom shop inside a shared event, so you
> still switch to that seat, and each seat buys once per shop; categories it does not stock are skipped.

- **Auto-buy cards in shops** (experimental, on): buys cards with ≥20% community win rate while keeping
  ≥50 gold; "also buy without data" lets mod cards be bought on the gold floor alone.
- **Auto-buy relics** / **auto-buy potions** (on by default, requiring the "Auto-buy cards" master switch):
  relics/potions have no community ratings, so these only check "affordable + still ≥ 50 gold afterwards";
  potions additionally require a free potion slot.
- **Serpent's Eye rule**: before buying / taking **Serpent's Eye** or **Serpent's Eye ???**, Vakuu checks the
  deck's average cost (playable non-X cards only, including upgrade discounts): only considers it when the
  average is **> 1.5** — Confusion randomizes non-X costs to 0–3 (expected 1.5), so low-cost decks lose out.
  Applies to Ancient event relic options, shop relics and relic rewards; your own manual picks are never blocked.
- **Auto card removal** (on by default, same master switch): when the gold floor allows it, Vakuu buys the
  shop's card-removal service once and removes one card by pick priority (with "smart pick priority" on:
  Curse > Status > Strike > basic Defend > Guilty > the rest > Quest cards last). Only **removable** curses
  make removal jump to the front of the shopping order — unremovable ones (Eternal keyword, e.g.
  Ascender's Bane from Ascension 5) and Guilty (which removes itself after 5 combats) never do, and those two
  can never be removed at all.
- With "Personal-stats decision assist" on and at least 3 finished runs that bought something, relics and
  potions also consult **your own** win-rate delta (runs where you bought it vs. runs where you did not):
  a **negative delta vetoes the purchase** (veto only — it never proactively picks what to buy).

#### Blitz shops (different rules, separate switch)

Blitz shops are **not** the normal shop: 6 slots (5 regular + 1 cursed), **only 3 purchases per visit**, and
entries **cost no gold** — the price is curses or changes to your deck. So they get their own switch,
**"Blitz Shop Auto-Buy"** (on by default).

- When on, all Vakuu seats buy **on entering the shop** (no need to switch seats first): heal to full when HP is
  low (the map always puts an **elite right after** a Blitz shop) → use the cursed choice entry to top up picks
  when short → card rewards → relics → upgrade the rare card → card removal → upgrade/enchant/transform →
  potions; leftover picks are spent on non-cursed entries. Deck curse count is capped at 5.
- Card-pick thresholds for Blitz are lowered separately (mid-deck 15% / 20% / 25% by act) — the normal-mode
  30/40/50 is untouched.
- Requires the three **reward auto-claim** switches (cards / gold+relics / potions) to stay on; otherwise the
  feature skips itself and says so in the log (half of a Blitz shop is settled through reward screens).
- Log anchors: `极速商店自动购买启动` / `极速商店决定购买` / `极速商店购买结果` / `极速商店不买: …` /
  `极速商店自动购买完成`.

### The four Vakuu features (inside "Vakuu autopilot"; they need "Vakuu Form Autopilot (Master Toggle)" on; **Purify / Vakuu's Daddy are on by default, Unite / Refine off**)

- **Purify at rest sites** (`purifyVakuu`): rest sites give you (the human) an extra "Purify" option —
  pick a Vakuu in a small "choose player" panel, then the **vanilla card-removal screen** opens to remove up
  to 5 cards from its deck (you tick them one by one). Canceling, or picking none, leaves the option
  unconsumed so you can try again.
- **Unite in combat** (`uniteVakuu`): combat gets a "Unite" button (above the end-turn button), **once per
  combat** — first **copy** one card from your deck into a chosen Vakuu's combat hand, then **copy** one
  card from a chosen Vakuu's deck into your own hand. Both directions are copies and **decks are unchanged**
  (the copies vanish when the combat ends); either step can be canceled, and **canceling both means the
  chance is not used** (the button stays).
- **Refine at rest sites** (`refineVakuu`): rest sites give you an extra "Refine" option — pick a Vakuu, then:
  ① take cards from its deck (limit: Unlimited / 20 / 5, **you may take none**) → ② multi-select relics to
  take (limit: Unlimited / 5 / 3 / 1; the Whispering Earring and Vakuu Form are excluded; these are
  **really taken**) → ③ take **as many of its potions as you want** (cap = your free potion slots; the ones
  you leave are removed too) → ④ absorb a share of its HP and Max HP (All / Half / Quarter) →
  ⑤ **melt it down** (HP and Max HP zeroed, it leaves the fight). The seat stays in the roster and the party
  isn't shrunk (if its Max HP is ever restored it can come back). ⚠ **Refining is irreversible.**
  Four extra settings: HP ratio (default Quarter), card limit (default 5), relic limit (default 3),
  and whether to take its cards & relics / potions (both on by default).
- **Vakuu's Daddy** (`vakuuDaddy`): **your human seats start the run with the relic Vakuu's Daddy** — each
  combat starts with one【I Block】【You Attack】【Merge】in hand (0-cost skills; upgraded versions gain
  Retain; they never show up in rewards or shops):
  - **【I Block】** (choose an ally): attack damage it takes this turn is redirected to you, but you take
    **only half** of it, and **your own Block still applies**; expires at the end of the enemy turn.
  - **【You Attack】** (choose an enemy): **every Vakuu prioritizes attacking it this turn** (your own
    targeting is unaffected).
  - **【Merge】** (choose a Vakuu ally): its **hand and energy become yours**; this turn your draws come from
    either draw pile at random and your discards go to either discard pile (the other deck is not stolen —
    this only affects this combat's copies).
  - All three draw 1 card; the toggle takes effect at the **start of the next run**; Vakuu seats never get
    this relic.

### War God Summon (inside "Vakuu autopilot", **off by default**)

Turn on **"War God Summon"** (`hellwarGod`; takes effect at the **start of the next run**):

- **Relic Hell Earring**: granted to **human seats only** (Vakuu seats don't get it). The number on the relic = your current **charges** (the summon budget).
- **Rest site option "Split Spirit"**: spends a share of your **current HP** (No cost / 10% / 15% / 20% (default), never below 1 HP) for **+1 charge**;
  by default it **doesn't use up the whole rest** (you can still rest / smith afterwards).
- **"Gain charges each new act" (on by default)**: +1~3 charges (default 3) per act; granted once per act, never re-granted on reload.
- **Summoning in combat**: at the **start of every combat turn**, if you can afford it, the summon panel appears:
  - **four single tiers**: **Common 1 / Rare 2 / Epic 3 / Ancient 4** charges — each brings its own **preset deck + preset relics**
    (Ancient also gets +25 max HP); you then **pick a "character preset"** ("Auto / Random / a specific preset";
    for Common the candidates are **every playable character on your machine**, mod characters included);
  - **【Endless War Gods】** (12 charges, once per combat): fills every free seat, rolling a tier per seat
    (Common / Rare / Epic by default; there's a "may roll Ancient" toggle);
  - **【Ultimate Nine-Chain】** (requires a charge **cap** of 12 and enough charges left this combat, once per combat):
    summons **9 Ancients** and **permanently** lowers the cap by the number actually summoned;
  - **Revive**: a war god that died stays on the field; its owner can revive it at the start of their turn for the same tier's cost.
- **A war god is a "temporary player"**: it **plays its own cards** (autopilot), has its own portrait and HP bar, **takes no party slot and gets no combat rewards**;
  it **shares damage** with its owner (intangible on the turn it appears; from the next turn it can tank half and pass it on) and dies with its owner.
- **War god HP bars and portraits**: a summoned war god is drawn as one extra row `战神·<tier> 75/75` after the summons in
  the summon panel beside your status strip (the bar tracks HP; dead = greyed out; returns on revive; disappears when combat
  ends or you leave the run; more than 8 rows collapse into "还有 N 个（已折叠）"); portraits stand **above their own owner**
  (4 per row, stacked upward, centered by count, clamped to the screen edge), and crowded human portraits are spread apart
  **only** when too close (moving a portrait **carries its pets along**; after another mod reflows the formation, the next
  human turn start settles it back).
- **Preset war gods (v2)**: preset table = `%APPDATA%\SlayTheSpire2\hellwar_presets.json` (our "War God Forge" editor can build it visually);
  the mod **ships 21 presets** (Rare 6 / Epic 6 / Ancient 9) so you don't need to place the file yourself — your own file **overrides same-`id` entries**.
  A preset referencing content **missing on your machine** (character / card / relic) is **skipped as a whole** (named in the log); the rest still work.
  Decks support per-card upgrades `+` and **enchantments** `[enchant]` / `[enchant:count]` (an unknown enchant is skipped, the card is still given);
  the **bonus HP may be negative** (= lower max HP, never below 1).
- **Export content catalog** (for the external editor): the settings page has a one-shot button that writes
  `%APPDATA%\SlayTheSpire2\content_catalog.json` (includes third-party mod content, tagged by source); click it again after installing/removing mods.

⚠ Two things to know: ① "Auto" per tier = **the first usable preset of that tier** (mark one as its "default" in the editor to pin it);
② war gods **never** receive combat rewards — only human seats do.

### Four Elements The Great Enemy (inside "Vakuu autopilot", **off by default**; beta build only)

Turn on **"Four Elements The Great Enemy"** (`fourElements`; takes effect at the **start of the next run**). It relies on
the【Joy】/【Sadness】cards that only exist in the beta build (0.114+), so the 0.111 stable build does not have it.
Every **human seat** then starts the run with the relic **【Four Elements The Great Enemy】**; the number on the relic
= remaining charges (starts at 1, cap 3).
(Status icons require the companion **DualRole Adventure Art Pack**; it shows【Joy/Wrath/Sorrow/Music】,
【Bygone Wish】and the guard statuses with its own icons.)

- **When killed** it spends 1 charge: you return to **20% HP** and gain 1 Intangible; on the **first** revival of that
  combat you **split into 4 clones** (one element each), played by Vakuu autopilot, **no party slot and no combat
  rewards**, gone when combat ends.
- **The four elements**: Joy — a【Joy】is added to its hand each turn (+1 energy, draw 1, exhaust);
  Wrath — deals and takes double damage; Sorrow — at the end of each player turn one card in its hand becomes
  【Sadness】(unplayable + retain); Delight — gains Regen 4 when it appears.
  The Sorrow clone only says "…" after playing cards; the other clones still say "Mmm.".
- **Clone HP bars**: in combat, each clone gets a mini HP row to the right of your own HP bar (same panel as War God
  bars; labels `遗分体·喜/怒/哀/乐/昔想`; dead clones show 0-X greyed out).
- **Max-share bonus clone**: once attribute shares reach **3/3**, one extra **buff-less** clone is summoned
  alongside the four element clones (HP follows the max step 2/3; marked【Bygone Wish】to show it is the bonus
  clone; buffed clones are kept first when slots are tight), and you also receive the relic **【Presidential
  Decree】** (purely informational: it tells you that you can now summon one extra clone; per-run).
  Both the death trigger and the "Summon (HP)" button follow the same rule.
- **Clone HP follows the rest-site steps**: unboosted = **1/6** of your max HP, each boost adds another 1/6
  (1/6 → 1/3 → 1/2 → 2/3). Each clone inherits your **first relic**.
- **Price of revival**: on every revival you must pick one of 心灵腐化 / 懒惰 / 衰朽 (the vanilla Knowledge Demon list;
  no repeats within one combat).
- **Reviving again in the same combat**: dead clones come back at **full HP** (no second summon; 12 clones total,
  empty slots only).
- **"Summon (HP)" button** (combat, conditional): shown while you hold the relic, it is your turn, nothing was summoned
  this combat and the HP cost is affordable. It spends **50% of your current HP** (rounded down, never below 1 HP),
  **once per combat**, **without spending a charge**; it shares the "summoned this combat" flag with the death trigger
  (summon first ⇒ a later death only revives the dead clones). No HP is spent when all clone slots are full, and the
  HP is refunded if no clone could be created.
- **Clone Guard**: from the **next round** on, living clones **take half of the attack damage** for you (the
  other half is negated; the round a clone appears or is revived does not count); it does nothing while the War
  God guard is already active (they do not stack).
- **Two new rest-site options**:【Backlight】adds **+1 death-trigger charge** (uses up that rest);
  【Hear the President】raises **clone max HP by one step** (cap 3, uses up that rest).
- **Post-combat refund**: before rewards are handed out, you heal by **1/4 of the surviving clones' total remaining HP**.

⚠ All clones dying is **not** your death — the combat continues.

### Co-op Bots compatibility (optional)

When the third-party **Co-op Bots** mod (online AI teammates) is installed, this mod coexists with it:

- **Not installed / not wanted**: zero impact — the mod probes for it and degrades gracefully.
- **Handing seats to the online bots**: set `coopBotsSeats` in
  `%APPDATA%\SlayTheSpire2\vakuu_autopilot.json` (comma-separated seat numbers, e.g. `"2,3"`). If a seat is
  checked for both Vakuu and an online bot, **the online bot wins** and the log prints a WARN.
- **If you run Co-op Bots, keep this mod enabled**: its own bots rely on our shop-ACK bypass to leave the shop.
- Known issues (root cause still being investigated, see `TODO.md` BUG-17 / BUG-18): occasionally
  "an event's last page card-pick cannot advance" and "your card clicks are ignored while Vakuu plays" —
  diagnostics only so far.

## Display, hotkeys and other settings

The "Other settings" section at the end of the settings page (applies even without Vakuu Form autopilot):

- **Active character aura** (on): a soft golden ring under the character you currently control — with 12 seats you can tell at a glance whose turn it is.
- **Always show party HP / Block** (off): a non-active character's HP bar stays visible while below full HP or holding Block; hidden when full HP with no Block.
- **Switch arrows (top bar)** (on): the ◀ button on each top-bar seat switches to it; turn it off to restore the player number (switching still works via `Tab` / numpad / right-click / the party panel).
- **Summon HP display** and **seat status badge (Tainted / Sandpit)** (both on): show each seat's summon HP bars and own status stacks next to its top bar; display only.
- **Seat number labels** (on by default): in combat every local seat's portrait gets a small badge above its head — `P3` = human seat 3, `B3` = Vakuu seat 3 (same numbering as the top bar's `Player 3` / `Bot 3`, not left-to-right portrait order). The seat you are controlling is gold, Vakuu seats pale cyan, other humans white. Temporary seats (War Gods / Four Elements clones) get none, and a seat's badge disappears when it dies or escapes.
- **Rebindable hotkeys**: "Hotkey: Switch Next / Previous / Toggle Ghost Hands / Force End Hosted Turns" — click "Rebind…" and press a key (`Esc` or 30s idle cancels; after rebinding only the new key works, "Reset" restores defaults). Numpad `1`~`12` are seat jumps and are not rebindable.
- **Skip other players' turn-start draw animations** (on): with many players, only the character you are viewing plays the draw animation; the rest resolve instantly (data unchanged).

## During a run

- **Switch characters:** `Tab` (next) / `Shift+Tab` (previous). Legacy keys `]` `R` `/` (next) and `[` `T` (previous) still work.
  **Jump straight to a seat** with the **numpad**: `1`~`9` = seats 1–9, `/` = 10, `*` = 11, `-` = 12
  (main-keyboard digits are deliberately left to the game's "select the Nth hand card").
- Each character owns their deck, hand, energy, gold, potions, relics, and choices. The UI (hand, energy, potion bar, status strip) follows whoever you control.
- **Combat:** play each character's turn, switching freely; end turn per character. Enemy intent **damage numbers are recomputed for the character you are currently controlling** (matching what they will actually take; 300 ms cache).
- **"Force End" button (combat)**: a button appears above the end-turn button **only while some hosted seat
  (Vakuu form / War God) still has cards to play and is not ready yet**. One click makes those hosted seats stop
  for this turn and end their turns — useful when you cannot switch into them. The default `End` key does the same
  (rebindable in settings). Human-controlled seats are never touched (they still use the vanilla end-turn button).
  While a card is being played or picked, the key/click only shows a hint and does nothing (so it cannot cut a
  selection chain in half).
- **Turn-start animations:** with many players, "Other settings" offers **"Skip other players' turn-start draw animations"** (on by default) —
  only the character you are viewing plays its draw animation; the rest resolve instantly (data is unaffected).
- **Rewards:** loot is generated per character and shown as one combined list, each entry prefixed with its owner (e.g. `Player 2` / `Bot 3`). Claim with the matching character. **Clicking another seat's card/potion reward switches the foreground to that seat first**, so cards and potions cannot land in the wrong deck/slot (Vakuu's auto-claim does not switch).
- **Events:** by default each character resolves the event independently — the mod walks you through them one by one. Shared-event votes are auto-completed where the game requires everyone to vote.
- **Crystal Sphere:** each character pays for and divines on their own turn; revealed rewards (and the Payment Plan curse) belong only to the revealing character. Character switching is locked while a divination is in progress — finish your divinations first, the mod switches automatically.
- **Rest sites:** each character chooses in sequence (rest, upgrade, etc.). **With 5+ players everyone's portrait and speech bubble show up**
  (the vanilla scene hard-codes four character containers; they are created per headcount, and layouts with ≤4 players are unchanged).
- **Treasure rooms:** each character picks their own relic. **With 5~12 players the slots are created per relic count in a grid layout**
  (the vanilla scene only has four relic slots, so the 5th onward was invisible and unclickable), no longer spilling under the HP bar on the left.
- **Shops:** purchases and card removal are billed to the character currently in control. The Fake Merchant event (商人？？？) works the same way — each character browses and buys from their own stock with their own gold, and either character can throw the Foul Potion (浑浊药水) at the merchant to start the fight.
- **Overlay ownership:** with multiple players on one screen, the mod's summon / choice overlays are titled "—— 角色N" so you can tell whose they are.
- **Map:** picking the next node auto-completes the "everyone must vote" step.
- **Save & continue:** quit normally; `Multiplayer → Load` resumes the run and auto-readies all local characters.
- **Restart room (in-run save load):** pause menu → "Restart Room" now reloads **in place** — it tears down the current
  run and reloads the latest save (i.e. this room's entrance) without a trip through the main menu. While the reload
  runs (usually a few seconds) **all mouse / keyboard / controller input is swallowed**; it comes back as soon as the
  load finishes, and it **auto-releases after 60 seconds** at the latest. On failure it falls back to the old
  "main menu + quick load" path instead of stopping half-torn-down; emergency switch: env var `LMC_INPLACE_RELOAD=0`
  forces the old path.

## Ghost hands overlay (optional)

Shows your backgrounded characters' hands behind and above your active hand, so you can plan across the whole team:

- **`F8`** — toggle on/off (off by default; remembered between sessions)
- **`Ctrl+Arrows`** — move the display (hold to glide); **`Ctrl+Shift+Arrows`** — fine 4px steps
- Cards are semi-transparent, click-through, and update as characters draw/play.
- Settings persist to `%APPDATA%\SlayTheSpire2\dual_role_adventure_settings.json`; edit `ghostHandsScale` (default `0.5`) there to resize the cards.

## Hotkey reference

> These are the **default** binds; the two switch actions, the ghost-hands toggle and "force end hosted turns" can be rebound under "Other settings → Hotkeys"
> (after rebinding only the new key works; "Reset" restores the defaults).

| Key | Context | Action |
|---|---|---|
| `Tab` / `Shift+Tab` | anywhere | switch controlled character (next / previous) |
| `[` `T` / `]` `R` `/` | anywhere | legacy switch aliases (previous / next) |
| numpad `1`~`9` `/` `*` `-` | during a run | jump to seat 1–12 (`/`=10, `*`=11, `-`=12; toggle in settings, on by default) |
| `+` / `-` | lobby | change local character count (2–12) |
| `F8` | combat | toggle ghost hands overlay (rebindable) |
| `End` | combat | force-end hosted seats this turn (same as the "Force End" button; rebindable) |
| `Ctrl+Arrows` (+`Shift`) | combat, overlay on | move ghost hands (fine steps with Shift) |
| `Y` / `LT+Y` | character select, controller | toggle Vakuu for one / all characters |
| `LT + D-pad` | character select, controller | count and edit-slot controls |

## Troubleshooting & feedback

- Log file: `%APPDATA%\SlayTheSpire2\logs\godot.log` — mod lines are prefixed `[LocalMultiControl]`, and a batch of
  diagnostic lines (`[性能探针]` / `[StartupProf]` etc.) is always on; include them when reporting.
- If something breaks, note the **act, room/screen, and exact steps**, then open a [GitHub issue](https://github.com/nanthepsmith-droid/STS2_DualRoleAdventure/issues) with the log attached.
- Known issues under investigation are tracked in [TODO.md](TODO.md); per-version changes are in [CHANGELOG.md](CHANGELOG.md).