# Arena calibration

The champion arena is simulated by the server. This tool checks its formulas against the real client:
rookie arena fights run in the client, which reports panel stats and damage totals afterwards.

- `setup.py` assembles a separate server folder with its own save. The live save is never read or written.
- `ArenaCalibration prepare|verify <StaticData.pack> <folder>` creates the accounts: one player and three opponents,
  all level 400 and within 0.2% total power, so no power penalty applies. Each opponent isolates different upgrades.
- The server saves reports only when `NIKKE_ARENA_CALIBRATION` names a folder; `start-calibration.cmd` sets it.
  That script ends the server that is running, once the game and launcher are closed, and takes its place.
- `ArenaCalibration compare <reports>` prints reported against predicted HP, ATK, DEF and power.

Once the panels match, set `ChampionBattle.SeasonRules` to `BuildRules` so that new seasons use full upgrades.
Seasons already in progress keep the rules they started with.
