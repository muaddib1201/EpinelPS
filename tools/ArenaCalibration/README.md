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
burst energy per hit.

The second round (three squads, two fights each, all five base squads without equipment) added: submachine gun, machine gun,
rocket launcher and charge timing, explosions that also hit covers and barriers, twin guns, shotguns that load in thirds,
one second between burst stages, full burst and critical bonuses on skills, personal barriers, and how swapped weapons aim.
All six results match; simulated fights last 15.0, 14.0 and 17.4 s against 15.2, 13.4-13.7 and 16.8 s in the client.

The rules were derived from these ten fights, so they are no independent proof. Not seen yet: a second burst cycle, fights
with bursts beyond 17 s, squads with bursts and equipment together, and most individual skills. Set `ARENA_TRACE` to part
of a report's file name to make `replay` print the first simulated fight event by event.

## Third round: a forecast

`ArenaCalibration plan3 <StaticData.pack> <seed>` finds squads, `setup.py --round 3` builds the server and writes `forecast.json`. None of the
twenty characters fought in rounds one or two, and everybody wears equipment. `forecast-round3.json` was committed before the fights
(rules of commit f5f49c1, 2000 simulated fights each, squads at levels 400 and within 4% total power):

| Rival | Winner | Seconds (5% - median - 95%) | Survivors own : rival | Full bursts own : rival |
|---|---|---|---|---|
| 校准庚 | player 99.8% | 15.3 - 15.6 - 16.2 | 4 : 0 | 1 : 1 |
| 校准辛 | rival 95.8% | 33.0 - 34.5 - 36.7 | 0 : 2 | 1 : 1 |
| 校准壬 | player 100% | 34.3 - 35.3 - 35.5 | 4 : 0 | 2 : 1 |

Each rival is fought twice. The rules pass when all six winners match, at least five lengths lie within the band widened by one second
on both sides, survivors differ by at most one, and the player's side reaches exactly the forecast number of full bursts. Damage and shots
per unit are compared as well but only tell where a deviation comes from. Anything else is a miss, whatever the explanation.

**Result (2026-12-17): the forecast failed.** The rules stay switched off.

| Rival | Winner | Seconds | Survivors own : rival | Own full gauges |
|---|---|---|---|---|
| 校准庚 | player, player (right) | 12.0, 12.0 (too long) | 4 : 0, 4 : 0 (right) | 1, 1 (right) |
| 校准辛 | player, player (**wrong**) | 23.4, 19.2 (too long) | 4 : 0, 4 : 0 (**wrong**) | 2 (**wrong**), 1 (right) |
| 校准壬 | player, player (right) | 21.8, 26.6 (too long) | 4 : 0, 4 : 0 (right) | 1 (**wrong**), 2 (right) |

Winners 4 of 6, lengths 0 of 6, survivors 4 of 6, gauges 4 of 6, panels and power 60 of 60. Largest deviation: 116204 fires about as
often as forecast in the first pair but deals 2.6 to 2.8 times the damage. Its skills ask `IsCheckEnemyNikke`, which the simulation answers with "is the checked unit an
enemy" and therefore never fulfils for effects on the unit itself. Not yet verified as the cause.

`setup.py --accounts <earlier server>` keeps the accounts of an earlier round, so nothing has to be unlocked again.

The simulation stops after 60 s. That limit was never measured, so squads that would last longer than 50 s were left out.

Once a round with new squads has been predicted correctly, set `ChampionBattle.SeasonRules` to `BuildRules` so that new seasons use full upgrades.
Seasons already in progress keep the rules they started with.
