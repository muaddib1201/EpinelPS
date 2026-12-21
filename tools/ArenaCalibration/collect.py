"""Condense client battle reports into the sample library that `score` and the regression read.

usage: collect.py <output.json> <round>=<report folder> ...
Keeps line-ups, upgrades and results. Leaves out account numbers, names, serial numbers and equipment ids.
"""
import json, pathlib, re, sys

source = pathlib.Path(__file__).with_name("FourthRound.cs").read_text(encoding="utf-8")
rivals = source[source.index("RivalIds"):source.index("internal static int Plan")]
rivals = [frozenset(int(x) // 100 for x in group.split(",")) for group in re.findall(r"\[(\d[\d, ]+)\]", rivals)]
assert len(rivals) == 33

def number(node, *keys):
    for key in keys:
        node = (node or {}).get(key)
    return max(0, int(node or 0))

samples = []
for argument in sys.argv[2:]:
    round_, folder = argument.split("=", 1)
    for index, path in enumerate(sorted(pathlib.Path(folder).glob("2*.json")), 1):
        report = json.loads(path.read_text(encoding="utf-8"))
        battle = report["request"]["antiCheatBattleData"]
        sides = [battle["characters"], battle["enemyCharacters"]]
        units = []
        for side, name in enumerate(("own", "enemy")):
            for unit in sorted((u for u in report["units"] if u["side"] == name), key=lambda u: u["slot"]):
                build = dict(unit["build"])
                if side:  # The client ignores a rival's cubes.
                    build.pop("Cube", None); build.pop("CubeLevel", None)
                seen = next(c for c in sides[side] if c["slot"] == unit["slot"])
                units.append({"tid": unit["tid"], "training": unit["training"], "build": build,
                    "attacks": number(seen, "attack", "attackCount"), "dealt": number(seen, "attack", "totalDamage"),
                    "taken": number(seen, "hp", "totalActualDamageReceived"), "casts": number(seen, "skill", "useCount"), "energy": number(seen, "burstEnergy", "burstEnergyCharged"),
                    "alive": number(seen, "hp", "endHp") > 0})
        assert len(units) == 10, path
        entry = {"id": f"client-{round_}-{index:02}", "source": "client", "games": 1, "wins": int(bool(report["isWin"])),
                 "ms": int(battle.get("battleDuration", 0))}
        if round_ == "4":
            rival = rivals.index(frozenset(u["tid"] // 100 for u in units[5:]))
            entry |= {"rival": rival + 1, "heldOut": rival % 3 == 2}
        samples.append(entry | {"units": units})
text = "[\n" + ",\n".join(json.dumps(s, ensure_ascii=False, separators=(",", ":")) for s in samples) + "\n]\n"
pathlib.Path(sys.argv[1]).write_text(text, encoding="utf-8", newline="\n")
print(len(samples), "samples,", sum(s.get("heldOut", False) for s in samples), "held out,", sum(s["wins"] for s in samples), "won,", len(text), "bytes")
