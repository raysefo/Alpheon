"""Replay a downloaded real-market demo offline and verify its data/result evidence."""
import argparse
import hashlib
import json
import subprocess
import sys
from pathlib import Path

parser = argparse.ArgumentParser()
parser.add_argument("export", type=Path)
parser.add_argument("--output", type=Path, required=True)
args = parser.parse_args()
export = json.loads(args.export.read_text(encoding="utf-8"))
payload = json.loads(export["snapshotJson"])
raw = json.dumps(payload["klines"], separators=(",", ":")).encode()
assert hashlib.sha256(raw).hexdigest() == export["dataHash"], "Raw candle hash mismatch"
script = Path(__file__).resolve().parents[1] / "training_demo_job.py"
run = subprocess.run([sys.executable, str(script)], input=export["snapshotJson"],
                     capture_output=True, text=True, encoding="utf-8", timeout=45)
assert run.returncode == 0, run.stderr
evidence = json.loads(run.stdout)
checks = [{"name": "raw-data-sha256", "passed": True},
          {"name": "same-config-hash", "passed": evidence["configHash"] == export["configHash"]}]
for name in ("backtest", "normal", "costs"):
    # UUID position identities differ per engine run; accounting/time/symbol evidence must repeat exactly.
    actual = [{k: v for k, v in trade.items() if k != "positionId"} for trade in evidence[name]["trades"]]
    expected = [{k: v for k, v in trade.items() if k != "positionId"} for trade in export[name]["trades"]]
    checks.append({"name": name + "-offline-accounting", "passed": actual == expected,
                   "positions": len(actual), "net": sum(t["netPnl"] for t in actual)})
    checks.append({"name": name + "-offline-decisions", "passed": evidence[name]["decisions"] == export[name]["decisions"]})
passed = all(check["passed"] for check in checks)
args.output.write_text(json.dumps({"passed": passed, "checks": checks}, indent=2), encoding="utf-8")
print(f"{len(checks)} exported-market-data replay checks; passed={passed}")
sys.exit(0 if passed else 1)
