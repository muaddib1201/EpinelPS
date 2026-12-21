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

## Repair after the third round

Shared rules corrected from the tables, without tuning any number to the reports. The same six fights, simulated 400 times each:

| Rival | Winner | Seconds (5% - median - 95%) | Client | Survivors own : rival |
|---|---|---|---|---|
| 校准庚 | player 100% | 10.8 - 11.2 - 12.2 | 12.0, 12.0 | 4.0 : 0 |
| 校准辛 | player 100% | 17.0 - 19.0 - 22.2 | 23.4, 19.2 | 4.0 : 0 |
| 校准壬 | player 100% | 19.9 - 21.7 - 24.6 | 21.8, 26.6 | 4.2 : 0 |

Rounds one and two keep their results. **These fights were known while the rules were repaired, so this is no proof.** Only a new forecast with
unseen squads can be one. Simulated fights are still short on average (medians 1 to 3 s below the client's mean).

Supported by the reports, each makes the fights worse when left out:
- `Damage` and `DefIgnoreDamage` with a duration land every second, with their stacks and `DurationDamageRatio`.
- `IsCheckEnemyNikke` holds for everybody in the arena.
- A delayed effect may schedule itself again. The re-entrancy guard cut volleys of ten shots down to two.
- Conditions on `TriggerTarget` look at the unit that set the effect off. Without it survivors are wrong against 校准壬.
- `FullCount` above 1000 names the effect whose stacks multiply this one: 116204 deals 26.7 M over the three pairs, 21.3 M without the
  rule, 27.7 M in the client. Fight lengths alone do not favour this rule.

Read from the tables only, no visible influence on the sixteen fights:
- Effects without a trigger that another effect names do not start by themselves.
- `KeepingType.Off` ends a permanent effect once its condition fails.
- `IsCheckTarget` means a boss, like `OnSpawnTarget`, and never holds in the arena.
- `HealCharacter` with `TimeSecBattles` repeats every second.

`TimingTriggerStandard.FunctionTarget` needed no change: team triggers already pass on the unit concerned, and parts do not exist in the arena.
43 kinds of effects, most of them used by a single character, are still missing.

## Fourth round: 33 fights in one session

`ArenaCalibration plan4 <StaticData.pack> <seed>` deals 180 different characters to three squads of the player and 33 rivals,
`setup.py --round 4 --accounts <earlier server>` builds the server. The player's attack formation holds the three squads on pages 1 to 3; a rival's
name says which page meets it. While reports are collected the arena lists the rivals fought least, in order, so nobody is missed.

`forecast-round4.json` was committed before the fights (2000 simulated fights each, total power within 4%, the penalty starts at 15.4%).
Every third fight is **held out** (11 fights, 6 predicted wins, none of them closer than 96%). Rules fixed in advance:
1. All 33 forecasts are scored once as they stand. That is the honest result of the rules as repaired after round three.
2. Only the other 22 fights may be examined to correct rules. Of the held-out fights nothing but the winner is compared until the corrections are finished.
3. The rules pass when at least 10 of the 11 held-out winners are right. Lengths and survivors are reported but do not decide.
4. If they miss, or if only looking at the held-out fights could explain why, the old rules stay.

Limits: squads are dealt at random and were exchanged until the held-out winners were clear, so even fights are underrepresented.

### What the fourth round showed

All 33 reports arrived, with every panel exact. Rivals 12 to 15 were fought with page 1 instead of page 2; their forecasts were computed again
with the same frozen rules for the squads that really met. **The frozen forecast named 23 of 33 winners, 9 of the 11 held out: not passed.**
While recomputing, the lengths and survivors of the held-out fights 12 and 15 were seen by mistake. They were not used.

The corrections come from the 22 open fights only. These now give 21 of 22 winners (14 before), a mean length error of 14% (33% before) and
18 lengths inside the simulated band (7 before). All 16 fights of rounds one to three keep their winners. These fights were known while the rules
were corrected, so they prove nothing.

**After the rules were committed (10786ba) the winners of the 11 held-out fights were compared again, once: 11 of 11. Passed.**
Two reservations. The first score had already told which two held-out fights were missed, although not why, and no rule was chosen to mend them.
And the held-out squads have clear winners: the result says little about even fights.
- Skills that last for the battle carry no length. A decoy of that kind used to vanish at once.
- Weapons pass over a unit while its decoy stands, unless they were aimed at it when the decoy appeared.
- Twin guns charge burst energy for each barrel. Ammunition counters still count rounds.
- `StatPenetration` of 50 or more carries every shot into the cover behind a standing target; 10 does not. Nothing between is measured.
- `Immortal` on death: the unit fights on with one health point and falls, and is revived, only afterwards.
- `OnNikkeDead` counts the own squad only.
- `OnFullChargeHit` and `OnFullChargeHitNum` answer for everything a shot touched, covers included.
- `ProjectileExplosionDamage` and `ShareDamageIncrease` are bonuses; `InstantArea` reaches its target and the neighbours (tables only).

- Shotguns, unlike other weapons, do shoot at a standing decoy. One fight went from 238 miscounted hits to 3.
- Sticky projectiles (`StickyProjectileDirect`) hurt on contact and explode when a full burst begins, or at once during one. The shot that brings
  such a weapon up does not use up the shots of the new weapon, and a machine gun put away for less than its reset time keeps spinning.
- A skill that a burst skill calls up follows it, inside the full burst. Single hits of 447206 then match to a few millionths.
- Weapons with a width (`InstantBox`) strike the neighbors too: one on each side for 1000 (energy of five fights), two for 2000 (assumed).

Still wrong: rival 8, which hangs on 5% healing rolls (44%). Rivals 11, 14 and 16 have the right winner but a length that is far off or a win rate near
even.

`setup.py --accounts <earlier server>` keeps the accounts of an earlier round, so nothing has to be unlocked again.

The simulation stops after 60 s. That limit was never measured, so squads that would last longer than 50 s were left out.

`ChampionBattle.SeasonRules` became `BuildRules` when the fourth round passed, so seasons since then use full upgrades.
Seasons already in progress keep the rules they started with.

## V7: client reports come first

The goal is the champion arena only: who wins, how often, and which squad beats which. Evidence ranks in this order.

1. Client reports. All 49 fights of the four rounds are condensed in `tests/ArenaRegression/fixtures/arena-samples.json`.
2. Static tables.
3. Third-party simulators (RapiLove, EX-S, ArenaDoro). They only suggest what to look at. A rule taken from them needs support from 1 or 2.

`ArenaCalibration score <StaticData.pack> <samples.json> [rules...]` rates rule sets. One winner per fight is weak evidence, so the loss adds fight length and,
for every unit, shots, damage dealt and taken, burst energy and burst casts. The last rule set is compared with the others fight by fight.
`collect.py <samples.json> <round>=<report folder> ...` rebuilds the library. It leaves out accounts, names and serial numbers.
The client reports burst energy for the own side only; the zeros of the rival mean "not reported".

Result on 2026-12-21, 400 simulated fights each:

| Rules | Winners | Brier open / held out | Loss open / held out |
|---|---|---|---|
| V3 | 48 of 49 | 0.021 / 0.011 | 0.701 / 0.688 |
| V5 | 44 of 49 | 0.054 / 0.006 | 0.654 / 0.503 |
| V6 | 46 of 49 | 0.081 / 0.024 | 0.691 / 0.706 |
| V7 | 46 of 49 | 0.046 / 0.004 | 0.637 / 0.448 |

V6 had been fitted to the opening of a single RapiLove fight and moved away from the client. Each of its 28 mechanisms was switched off in turn. Only one
stood out: 16 frames of recovery after a charged shot. EX-S shows a shot every 74 frames, which leaves 14, and V7 returns to that. V7 against V6 is
-0.120 +- 0.052 over 42 pairings (27 better, 10 worse).

Limits: V3 was corrected on the open fights, so its open Brier is flattered. The held-out fights have been looked at before and once during this
search, so they are no fresh proof. On the open fights alone the change stays within noise (-0.070 +- 0.058). Everything else that was tried also stayed within noise and was left alone.
Still wrong: 4-01 (near even), 4-11 and 4-16, all through units that die too early or too late.

`ArenaScore.Check` runs in the regression: new season rules may not fit these fights worse than V6 or name fewer than 46 winners.
