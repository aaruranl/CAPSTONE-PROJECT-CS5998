"""Tests for the demo app as a live system: reading its lines (src/demo.py), judging each request
when its last line arrives (src/stream.py), the error rule (src/engine.py) and the API."""
from fastapi.testclient import TestClient

from src import stream
from src.api import create_app
from src.demo import learn_normal, parse_demo_line
from src.engine import ErrorRuleDetector, ScoringEngine, read_demo
from src.log_parser import UNSEEN_EVENT_ID, DrainParser
from src.store import ResultStore
from src.stream import LiveScorer

A, B, C = "a1a1a1a1a1a1a1a1", "b2b2b2b2b2b2b2b2", "c3c3c3c3c3c3c3c3"  # request IDs as the app makes them

NORMAL = ["Started POST /orders", "Creating order for customer 7 with 2 item(s)", "Reserved 2 of product 4",
          "Charging 19.98 for order 12 (attempt 1)", "Approved payment of 19.98 for order 12",
          "Finished POST /orders: status 201 in 84 ms", "Started GET /orders/{id:int}", "Missing order 99",
          "Refused GET /orders/{id:int}: status 404 in 9 ms"]


def line(second: int, request: str, message: str, level: str = "INFO", component: str = "OrderService") -> str:
    return f"2026-12-03T15:21:{second:02d}.114Z {level} {request} {component} {message}"


def toy_engine(dataset="demo", detector=None):
    parser = DrainParser()
    for m in NORMAL:
        parser.learn(m)
    parser.freeze()
    return ScoringEngine("demo", parser, {}, ErrorRuleDetector())


def test_reading_a_demo_line():
    ts, level, request, component, message = parse_demo_line(line(43, A, "Started GET /products/{id:int}", component="RequestLog"))
    assert (ts, level, request, component, message) == (1796311303, "INFO", A, "RequestLog", "Started GET /products/{id:int}")
    assert read_demo(line(1, A, "Fetching product 1"))[3] == [A]
    assert read_demo(line(1, "-", "Loaded the settings"))[3] == []           # outside any request: no group
    assert parse_demo_line(line(1, "not-a-request-id", "x")) is None            # only IDs the app could have made
    assert parse_demo_line(line(1, "A" * 16, "x")) is None
    assert parse_demo_line("081109 203518 143 INFO dfs.DataNode: Receiving block blk_1") is None


def test_a_request_is_judged_when_its_last_line_arrives_even_if_an_older_one_is_still_running():
    live = LiveScorer(toy_engine())
    assert live.ingest([line(0, A, "Started POST /orders"), line(0, B, "Started GET /orders/{id:int}"),
                        line(1, B, "Missing order 99", "WARN")]) == []
    done = live.ingest([line(1, B, "Refused GET /orders/{id:int}: status 404 in 9 ms", "WARN")])
    assert [r["group_id"] for r in done] == [B]                                  # A is still open
    assert not done[0]["is_anomaly"] and done[0]["n_events"] == 3               # a warning alone is normal
    assert done[0]["finished_at"] == "2026-12-03 15:21:01"
    done = live.ingest([line(2, A, "Creating order for customer 7 with 2 item(s)"),
                        line(3, A, "Finished POST /orders: status 201 in 84 ms")])
    assert [r["group_id"] for r in done] == [A] and not done[0]["is_anomaly"]
    assert live.status()["open_groups"] == 0 and live.status()["judged_groups"] == 2


def test_error_lines_and_requests_that_never_finish_are_alerts():
    live = LiveScorer(toy_engine())
    live.ingest([line(0, A, "Started POST /orders"), line(0, C, "Started POST /orders"),
                 line(1, A, "Crashed while handling the request [TimeoutException]", "ERROR", "RequestLog")])
    done = live.ingest([line(2, A, "Failed POST /orders: status 500 in 2003 ms", "ERROR", "RequestLog")])
    assert done[0]["is_anomaly"] and done[0]["score"] == 1.0
    assert done[0]["reasons"][0] == "2 line(s) with level ERROR"
    assert 'e.g. "Crashed while handling the request [TimeoutException]"' in done[0]["reasons"]
    assert done[0]["n_unseen_events"] == 2                                       # never seen in the normal run
    assert done[0]["unseen_examples"] == ["Crashed while handling the request [TimeoutException]",
                                          "Failed POST /orders: status 500 in 2003 ms"]

    # C never writes its last line; 60 s of other requests later it is judged anyway
    assert live.ingest([line(30, B, "Started GET /orders/{id:int}")]) == []
    done = live.ingest(["2026-12-03T15:22:01.000Z INFO b2b2b2b2b2b2b2b2 RequestLog Refused GET /orders/{id:int}: status 404 in 9 ms"])
    assert sorted(r["group_id"] for r in done) == [B, C]
    never = next(r for r in done if r["group_id"] == C)
    assert never["is_anomaly"] and never["reasons"] == ["the request never finished: no last line within 60 s"]


def test_a_request_already_running_when_watching_began_is_not_judged():
    live = LiveScorer(toy_engine())
    done = live.ingest([line(0, A, "Approved payment of 19.98 for order 12"),   # its Started line was missed
                        line(0, A, "Finished POST /orders: status 201 in 84 ms"),
                        line(1, B, "Started GET /orders/{id:int}"),
                        line(1, B, "Refused GET /orders/{id:int}: status 404 in 9 ms", "WARN")])
    assert [r["group_id"] for r in done] == [B]
    assert live.status()["not_judged_started_before_watching"] == 1


def test_only_recent_finished_requests_are_remembered(monkeypatch):
    monkeypatch.setattr(stream, "REMEMBER_FINISHED", 2)
    live = LiveScorer(toy_engine())
    for request in (A, B, C):
        live.ingest([line(0, request, "Started GET /orders/{id:int}"),
                     line(0, request, "Refused GET /orders/{id:int}: status 404 in 9 ms", "WARN")])
    assert list(live.finished_ids) == [B, C]
    assert live.status()["judged_groups"] == 3


def test_learning_normal_leaves_out_error_requests_and_unfinished_ones(tmp_path):
    log = tmp_path / "orderapi-20261203.log"
    log.write_text("\n".join([
        line(0, A, "Started POST /orders"), line(0, B, "Started POST /orders"),
        line(1, A, "Creating order for customer 7 with 2 item(s)"),
        line(1, B, "Crashed while handling the request [TimeoutException]", "ERROR"),
        line(2, B, "Failed POST /orders: status 500 in 2003 ms", "ERROR"),
        line(2, A, "Finished POST /orders: status 201 in 84 ms"),
        line(3, C, "Started GET /products"),                                     # cut off by the end of the file
        "a line that is not the app's"]) + "\n")
    parser, table, summary = learn_normal([log])
    assert summary["requests_learned"] == 1 and summary["requests_with_error_left_out"] == 1
    assert summary["requests_unfinished_left_out"] == 1 and summary["malformed"] == 1
    assert summary["messages_learned"] == 3 and summary["templates"] == 3
    assert parser.frozen and table["occurrences"].sum() == 3
    assert parser.match("Creating order for customer 12 with 5 item(s)") != UNSEEN_EVENT_ID
    assert parser.match("Crashed while handling the request [TimeoutException]") == UNSEEN_EVENT_ID


def test_api_takes_demo_lines_and_stores_the_judged_requests(tmp_path):
    store = ResultStore(f"sqlite:///{tmp_path / 'alerts.db'}")
    client = TestClient(create_app(load_engine=toy_engine, store=store))
    with client:
        out = client.post("/ingest", json={"dataset": "demo", "lines": [
            line(0, A, "Started GET /orders/{id:int}"), line(0, A, "Missing order 99", "WARN"),
            line(1, A, "Refused GET /orders/{id:int}: status 404 in 9 ms", "WARN")]}).json()
    assert out["stored"] and [r["group_id"] for r in out["finished"]] == [A]
    assert out["status"]["detector"] == "rule_error"
    run = store.runs("demo")[0]
    assert run["run_id"].startswith("demo-") and store.results(run["run_id"])[0]["group_id"] == A
    assert client.get("/detectors").json()["demo"]["default"] == "rule_error"
