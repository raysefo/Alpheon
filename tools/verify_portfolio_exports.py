"""Validate actual downloaded E2E exports using an independent numerical library."""
import argparse
import json
from pathlib import Path
import numpy as np

parser = argparse.ArgumentParser()
parser.add_argument("--directory", type=Path, required=True)
args = parser.parse_args()
checks = []


def check(name, passed):
    assert passed, name
    checks.append({"scenario": name, "passed": True})


risk = json.loads((args.directory / "risk-export.json").read_text(encoding="utf-8"))
check("risk-export-currency-isolation", {a["Asset"] for a in risk["totals"]} == {"TRY", "USDT"})
for asset in risk["totals"]:
    check("coin-sums-" + asset["Asset"], all(abs(asset[field] - sum(c[field] for c in asset["Coins"])) < 1e-8 for field in ["GrossNotional", "NetNotional", "EntryStopRisk", "MarkStopRisk"]))
report = json.loads((args.directory / "uncertainty-export.json").read_text(encoding="utf-8"))
check("closure-cost-scope", sum(p["ClosedPositions"] for p in report["Evidence"]["Observations"]) == report["Evidence"]["ClosedPositions"])
for name in ["Baseline", "Stressed"]:
    data = report[name]
    returns = np.array([o["ReturnPercent"] for o in data["Outcomes"]])
    drawdown = np.array([o["MaxDrawdownPercent"] for o in data["Outcomes"]])
    check("finite-bounded-outcomes-" + name, np.isfinite(returns).all() and np.isfinite(drawdown).all() and (returns >= -100).all() and (drawdown >= 0).all() and (drawdown <= 100).all())
    for key, values in [("Return", returns), ("Drawdown", drawdown)]:
        expected = np.quantile(values, [.05, .5, .95], method="linear")
        actual = [data[key][p] for p in ["P5", "P50", "P95"]]
        check("numpy-quantiles-" + name + "-" + key, np.allclose(expected, actual, atol=1e-10, rtol=1e-10))
    check("loss-share-" + name, abs(float((returns < 0).mean() * 100) - data["LossSharePercent"]) < 1e-10)
    check("drawdown-threshold-share-" + name, abs(float((drawdown >= report["Request"]["DrawdownLimitPercent"]).mean() * 100) - data["DrawdownLimitSharePercent"]) < 1e-10)
    band = data["Band"]
    check("fan-band-order-" + name, all(b["P5"] <= b["P50"] <= b["P95"] for b in band) and band[0]["Observation"] == 0 and band[-1]["Observation"] == len(report["Evidence"]["Observations"]))
check("paired-extra-cost-does-not-improve-ending-capital", all(s["ReturnPercent"] <= b["ReturnPercent"] + 1e-10 for b, s in zip(report["Baseline"]["Outcomes"], report["Stressed"]["Outcomes"])))
(args.directory / "export-validation.json").write_text(json.dumps({"passed": len(checks), "checks": checks}, indent=2), encoding="utf-8")
print(f"PASS: {len(checks)} actual downloaded export checks")
