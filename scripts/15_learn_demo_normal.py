"""
Learn what NORMAL looks like for the demo app, from the log of a normal run.

    cd demo_app/OrderApi && dotnet run                              # 1. the demo app
    python scripts/14_demo_traffic.py --rate 0 --requests 4000      # 2. a normal run
    python scripts/15_learn_demo_normal.py                          # 3. learn from its log

It reads the demo app's log files (default: every file in demo_app/OrderApi/logs/), learns
the message types with the same Drain parser as HDFS and BGL (src/demo.py), freezes the
parser and saves what the scoring API loads for the system "demo":

    data/processed/demo/parser.pkl      the frozen parser
    data/processed/demo/templates.csv   the message types and how often each was seen
    data/processed/demo/summary.json    lines, requests, what was left out

Requests with an ERROR line are left out: they are not normal. Restart the scoring API
afterwards: it loads the parser once.
"""
import argparse
import sys
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parents[1]))

from src.config import DEMO_LOG_DIR  # noqa: E402
from src.demo import DEMO_DIR, learn_normal, save_normal  # noqa: E402

ap = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
ap.add_argument("--log", nargs="+", type=Path, help="log files to learn from (default: all in the demo app's log folder)")
args = ap.parse_args()

paths = args.log or sorted(DEMO_LOG_DIR.glob("orderapi-*.log"))
if not paths:
    sys.exit(f"No log files in {DEMO_LOG_DIR}. Run the demo app and scripts/14_demo_traffic.py first.")

parser, table, summary = learn_normal(paths)
save_normal(parser, table, summary)

print(f"Learned from {len(paths)} file(s): {summary['lines']:,} lines, {summary['requests_learned']:,} normal requests "
      f"({summary['log_from']} to {summary['log_until']} UTC)")
print(f"Left out: {summary.get('requests_with_error_left_out', 0)} request(s) with an ERROR line, "
      f"{summary['requests_unfinished_left_out']} cut off by the end of the log, {summary.get('malformed', 0)} unreadable line(s)")
print(f"\n{summary['templates']} message types:")
for _, row in table[table["event_id"] != 0].sort_values("occurrences", ascending=False).iterrows():
    print(f"  E{row['event_id']:<3} {row['occurrences']:>7,}  {row['template']}")
print(f"\nSaved to {DEMO_DIR}. Restart the scoring API to use it.")
