"""Draws main boiler drum level and steam pressure from the gateway's readings.jsonl.

usage: python tools/plot_readings.py readings.jsonl docs/demo.png [fault_seconds]
"""
import json
import sys

import matplotlib

matplotlib.use("Agg")
import matplotlib.pyplot as plt

src, dst = sys.argv[1], sys.argv[2]
fault = float(sys.argv[3]) if len(sys.argv) > 3 else None
rows = [json.loads(line) for line in open(src, encoding="utf-8") if line.strip()]
t = [r["simulatorSeconds"] / 60 for r in rows]


def series(name):
    return [next(x["value"] for x in r["readings"] if x["name"] == name) for r in rows]


fig, (a, b) = plt.subplots(2, 1, figsize=(8, 5), sharex=True)
for ax, name, label, lo, hi in [
    (a, "main_drum_level", "Drum level (mm)", -60, 70),
    (b, "main_steam_pressure", "Steam pressure (kPa)", 1700, 2050),
]:
    ax.plot(t, series(name), color="#1f5fa8", linewidth=1.8)
    ax.axhline(lo, color="#c0392b", linestyle="--", linewidth=1, label="alarm limit")
    ax.axhline(hi, color="#c0392b", linestyle="--", linewidth=1)
    if fault is not None:
        ax.axvline(fault / 60, color="#555", linestyle=":", linewidth=1, label="feed pump 1 stopped")
    ax.set_ylabel(label)
    ax.grid(alpha=0.3)
a.legend(loc="lower left", fontsize=8)
a.set_title("Main boiler, read over Modbus TCP by PlantGateway")
b.set_xlabel("Simulator time (min)")
fig.tight_layout()
fig.savefig(dst, dpi=120)
