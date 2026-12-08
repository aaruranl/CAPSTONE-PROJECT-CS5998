"""
The demo app (demo_app/OrderApi) as a third system, next to HDFS and BGL: its log lines
arrive LIVE, sent by the app itself while it runs (demo_app/OrderApi/Logging/LogShipper.cs).

A line (written by demo_app/OrderApi/Logging/LogLineFormatter.cs):

    2026-12-03T15:21:43.114Z INFO 8973cdfa0c043534 RequestLog Started GET /products/{id:int}
    |time (UTC)              |level|request ID     |component |message

One request = one group, like one HDFS block. Unlike a block, a request says when it is
over: the app's last line for it starts with Finished, Refused or Failed (and its first
line with Started). So a request is judged the moment its last line arrives, instead of
after a quiet time (src/stream.py).

Learning "normal" (scripts/15_learn_demo_normal.py): the parser learns the app's message
types from the log of a normal run, then is frozen, exactly as for HDFS and BGL. A message
it has never seen becomes event 0. Requests with an ERROR line are left out of the
learning: they are not normal.
"""
import json
import re
from collections import Counter
from datetime import datetime, timezone
from pathlib import Path

import pandas as pd

from src.config import PROCESSED_DIR
from src.log_parser import DrainParser

DEMO_DIR = PROCESSED_DIR / "demo"
DEMO_LINE = re.compile(r"^(\d{4}-\d\d-\d\dT\d\d:\d\d:\d\d)\.\d{3}Z ([A-Z]+) ([0-9a-f]{16}|-) (\S+) (.*)$")
NO_REQUEST = "-"            # a line written outside any request
START_WORD = "Started"      # first line of every request
END_WORDS = ("Finished", "Refused", "Failed")  # last line of every request
ERROR_LEVELS = ("ERROR", "FATAL")


def parse_demo_line(line: str):
    """-> (unix seconds, level, request ID or '-', component, message), or None if the line is not one of the app's.

    The request ID must be 16 hex characters, as the app makes them: anything else cannot
    become a group (and cannot be too long for the alert store).
    """
    m = DEMO_LINE.match(line.rstrip("\r\n"))
    if m is None:
        return None
    stamp, level, request_id, component, message = m.groups()
    ts = int(datetime.strptime(stamp, "%Y-%m-%dT%H:%M:%S").replace(tzinfo=timezone.utc).timestamp())
    return ts, level, request_id, component, message


def first_word(message: str) -> str:
    return message.split(" ", 1)[0]


def is_start(message: str) -> bool:
    return first_word(message) == START_WORD


def is_end(message: str) -> bool:
    return first_word(message) in END_WORDS


def learn_normal(paths: list[Path]) -> tuple[DrainParser, pd.DataFrame, dict]:
    """Learn the message types of a normal run from the app's log files, then freeze the parser.

    The lines of a request are held until its last line: only then is it known whether the
    request had an ERROR line (left out) or not (learned).
    """
    parser = DrainParser()
    counts: Counter = Counter()
    waiting: dict[str, list[str]] = {}
    stats = Counter()
    first = last = None

    def learn(messages):
        for message in messages:
            counts[parser.learn(message)] += 1

    for path in paths:
        with open(path, encoding="utf-8", errors="replace") as f:
            for line in f:
                stats["lines"] += 1
                parsed = parse_demo_line(line)
                if parsed is None:
                    stats["malformed"] += 1
                    continue
                ts, level, request_id, _component, message = parsed
                first, last = min(first or ts, ts), max(last or ts, ts)
                if request_id == NO_REQUEST:
                    if level not in ERROR_LEVELS:
                        learn([message])
                    continue
                lines = waiting.setdefault(request_id, [])
                lines.append(message)
                if level in ERROR_LEVELS:
                    lines.append(None)  # marks the request as not normal
                if is_end(message):
                    lines = waiting.pop(request_id)
                    if None in lines:
                        stats["requests_with_error_left_out"] += 1
                    else:
                        learn(lines)
                        stats["requests_learned"] += 1
    stats["requests_unfinished_left_out"] = len(waiting)  # cut off at the end of the file
    parser.freeze()

    templates = parser.templates()
    table = pd.DataFrame({"event_id": list(templates), "template": list(templates.values()),
                          "occurrences": [counts.get(e, 0) for e in templates]})
    summary = {**stats, "messages_learned": sum(counts.values()), "templates": len(templates) - 1,
               "log_from": _iso(first), "log_until": _iso(last), "files": [p.name for p in paths]}
    return parser, table, summary


def save_normal(parser: DrainParser, table: pd.DataFrame, summary: dict, out: Path = DEMO_DIR) -> None:
    """Write what the scoring engine loads (parser.pkl, templates.csv) and a summary."""
    out.mkdir(parents=True, exist_ok=True)
    parser.save(out / "parser.pkl")
    table.to_csv(out / "templates.csv", index=False)
    (out / "summary.json").write_text(json.dumps(summary, indent=2) + "\n")


def _iso(ts: int | None) -> str | None:
    return datetime.fromtimestamp(ts, tz=timezone.utc).strftime("%Y-%m-%d %H:%M:%S") if ts is not None else None
