# Plan the Spire

**Spire Coach** is a Slay the Spire 2 mod that tells you what it would do while you play.

| Where | What it suggests |
|---|---|
| Fights | Which cards and potions to play, in which order and on whom, and how much HP the turn will cost |
| Card rewards | A grade for each card, which one to take or whether to skip, and why |
| Map | The next node and a route to the boss |
| Shop | What to buy or remove, in order |
| Rest sites | Rest, smith (and which card) or another option |
| Choices | Cards to upgrade, remove, transform, enchant, discard, exhaust or put back; relics; events |

It only gives advice: it never plays for you or changes the game.

## Install

Copy `SpireCoach.dll` and `SpireCoach.json` into `<game folder>/mods/SpireCoach/`, start the game and accept mods.

To build it yourself you need the .NET 9 SDK. Close the game first, then run `dotnet build SpireCoach.csproj -c Release`.
The build also installs the mod. Add `-p:NoInstall=true` to only build. If the game isn't found, set `Sts2Path` in `Sts2PathDiscovery.props`.

## Multiplayer

Only you need the mod. It is marked as not affecting gameplay, so the game lets you join friends who don't have it.
It advises on your own cards only, and guesses roughly how much damage teammates add.

## Using it

- **F8** shows or hides the coach.
- Drag the panel by its title.
- Settings are in `%APPDATA%/SlayTheSpire2/mod_configs/SpireCoach.json`: hotkey, position, and `Badges` (the labels on cards and map nodes).

## How it decides

**Fights.** The coach reads the same damage numbers the game shows, searches the orders you could play your hand in,
then plays out the rest of the fight from the best few with random draws. It uses what a player can know: what is in
your piles and how each enemy's pattern goes. It never looks at the order of your draw pile or at upcoming dice rolls.

**Cards.** Each card has a hand-written base rating in `src/Data/ratings.txt`, adjusted for your deck: what it lacks,
what it combines with, its size and cost. The ratings are opinions, so edit them if you disagree, then rebuild.

## Limits

- Event advice is a rough guess from the English option text.
- Some unusual cards, powers and relics are only approximated. Their value in a fight is an estimate.
- Cards from other mods are judged by their visible numbers only.

## Development

- `dotnet run --project tests -c Release` runs the planner tests.
- `node tools/gen-effects.js <decompiled sts2 folder>` rebuilds `src/Data/effects.json` after a game update.
- `tools/SelfPlay` is a separate test mod that plays whole runs by the coach's advice. **Don't leave it installed:** it
  counts as a gameplay mod and would stop you joining friends. Use it in a copy of the game folder, with `APPDATA` pointing
  somewhere else so your saves stay untouched, and start the game with
  `--force-steam=off --headless --coach-selfplay=coach --coach-char=SILENT --coach-seed=ABC --coach-ascension=10 --coach-log=<file>`.
  `--coach-ascension` also takes `dread`; `--coach-selfplay=random` plays at random for comparison.
