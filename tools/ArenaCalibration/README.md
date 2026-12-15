# Arena calibration

The champion arena is simulated by the server. This tool checks its formulas against the real client:
rookie arena fights run in the client, which reports panel stats and damage totals afterwards.

- `setup.py` assembles a separate server folder with its own save. The live save is never read or written.
- `ArenaCalibration prepare|verify <StaticData.pack> <folder>` creates the accounts: one player and three opponents,
  all level 400 and within 0.2% total power, so no power penalty applies. Each opponent isolates different upgrades.
- The server saves reports only when `NIKKE_ARENA_CALIBRATION` names a folder; `start-calibration.cmd` sets it.
  That script ends the server that is running, once the game and launcher are closed, and takes its place.
- `ArenaCalibration compare <reports>` prints reported against predicted HP, ATK, DEF and power.
- `ArenaCalibration dump <StaticData.pack> <reports>` writes the settings behind the reported units to `static.json`.
- `ArenaCalibration replay <StaticData.pack> <reports>` simulates every reported fight 400 times and prints shots, damage,
  hits on body and cover and burst energy next to the client's numbers.
- `ArenaCalibration plan <StaticData.pack> <seed>` searches squads that reach full burst and cover many rules.
  `setup.py --round 2` (or `prepare2`) builds a server with the squads chosen that way.

Confirmed by the first round (four fights, 2026-12-15): panels and battle power to the last digit, damage formula, additive
critical and range bonuses, separate shotgun pellets, arena target order, cover while reloading, reload and rifle timing,
burst energy per hit. Not seen yet: any burst skill or full burst, machine guns, submachine guns and rocket launchers.

Once the second round confirms bursts and the remaining weapons, set `ChampionBattle.SeasonRules` to `BuildRules` so that new seasons use full upgrades.
Seasons already in progress keep the rules they started with.
