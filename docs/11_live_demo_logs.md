# Step 11 – The demo app as a live system

**Goal of this step:** the demo app's log lines reach the detection system **while the app runs**, and
the system answers for every request, normal or alert, about one second later. HDFS and BGL are old
logs that are replayed. Here the logs are live.

Code:
- [`demo_app/OrderApi/Logging/LogShipper.cs`](../demo_app/OrderApi/Logging/LogShipper.cs): sends the app's own lines to the scoring API.
- [`src/demo.py`](../src/demo.py): reads a demo line; learns the normal message types.
- [`src/engine.py`](../src/engine.py), [`src/stream.py`](../src/stream.py): one request = one group; the error rule.
- [`src/api.py`](../src/api.py): accepts the system `demo` next to `hdfs` and `bgl`.
- [`dashboard/app.py`](../dashboard/app.py): "Demo app" as a third system.
- [`scripts/14_demo_traffic.py`](../scripts/14_demo_traffic.py): plays the shop's customers.
- [`scripts/15_learn_demo_normal.py`](../scripts/15_learn_demo_normal.py): learns what normal looks like.
- Tests: [`tests/test_demo.py`](../tests/test_demo.py), one more in [`tests/test_dashboard.py`](../tests/test_dashboard.py),
  and [`ShippingTests.cs`](../demo_app/OrderApi.Tests/ShippingTests.cs) for the app.

```bash
# once: learn what normal looks like
cd demo_app/OrderApi && LogShipping__Url= dotnet run           # terminal 1: the app, sending switched off
python scripts/14_demo_traffic.py --rate 0 --requests 4000     # terminal 2: a normal run (~70 s)
python scripts/15_learn_demo_normal.py                         # -> data/processed/demo/

# live
uvicorn src.api:app                                            # terminal 1: the scoring API (port 8000)
cd demo_app/OrderApi && dotnet run                             # terminal 2: the app, sends its lines to port 8000
streamlit run dashboard/app.py                                 # terminal 3: choose "Demo app"
python scripts/14_demo_traffic.py                              # terminal 4: customers, about 2 requests per second
```

Where the app sends its lines is set in `appsettings.json`: `LogShipping:Url` (empty = sending off) and
`LogShipping:ApiKey` (sent as the `X-Api-Key` header, for when the API is hosted).

---

## 1. How a line travels

1. A customer calls the app. The app writes its lines as before, to the log file, and also puts each
   line in a **queue in memory**. The request does not wait.
2. About once a second a background task sends everything waiting in the queue as **one batch**
   (`POST /ingest`, system `demo`).
3. The scoring API reads each line and groups the lines by **request ID**. A request is judged the moment
   its **last line** (`Finished`, `Refused` or `Failed`) arrives.
4. The result goes to the alert store. The dashboard shows it at its next refresh (every 5 s).

**Why the app sends its lines itself**, instead of a separate program reading the log file: the app will
run on Azure App Service (free F1 tier). There the app runs alone. A second program next to it would need
"Always On", which the free tier does not have, and another server cannot read the app's files. Sending
from inside the app works the same on a laptop and on Azure. The log file is still written, for people
to read.

---

## 2. Design decisions

| Decision | Why |
|---|---|
| Logging only puts the line in a queue; sending happens in the background | A slow or dead detection API must never slow the shop down. |
| One batch about every second | One HTTP call per line would be about 8 calls for every request. |
| Nothing is sent while the app is idle | The hosted database behind the API can sleep and save its free hours. Azure F1 also allows only 60 CPU minutes a day. |
| API down or server error: keep the batch, try again after 1, 2, 4 ... 60 s | Nothing is lost during a short outage. |
| The queue holds at most 50,000 lines; when it is full the oldest waiting lines are dropped and counted | The app's memory stays bounded during a long outage. |
| API refuses the batch (4xx): drop it, count it | Sending the same lines again cannot help. |
| The sender's own warnings go to the console only, at most one every 30 s | In the shipped log they would feed themselves, and a long outage would flood the console. |
| The same text as the log file | What is judged is exactly what a person can read. |
| A request ends with its last line, not after a quiet time | Judged in about 1 s. An HDFS block has no last line, so it needs 13 h of silence. |
| A request with no last line is finished after 60 s of silence and flagged | A request that hangs is a fault. The slowest normal request took 1.4 s. |
| Cold start: only requests whose `Started` line was seen are judged | Exact, because the app always writes `Started` first. A request already running when the API started is counted as "not judged". |
| No clock signal (`now`) is sent | After an outage a late batch would carry the current time and cut running requests in two. The lines' own times are enough. |
| The request ID must be 16 hex characters | No line can make a group with an odd or very long ID. |
| First detector: an **error rule** (ERROR line, or never finished) | It needs no training, like the FATAL rule for BGL. Warnings are not enough: about 23% of normal requests have one. |
| "Normal" is learned once from a normal run, then the parser is frozen | The same rule as for HDFS and BGL. Requests with an ERROR line are left out of the learning. |
| Only the last 200,000 finished request IDs are remembered | A live stream runs for days. It must not grow forever. |

---

## 3. Learning normal

A normal run of 4,000 requests (made by `scripts/14_demo_traffic.py` on the hosted database):

| | |
|---|---|
| Lines | 32,788 (none unreadable) |
| Normal requests learned | 4,003 (0 left out: no ERROR line, none cut off) |
| Message types | 38 |

A message that never appears in normal use, such as the crash line, stays unknown (event 0) and is shown
as "never seen".

---

## 4. Checks

**Tests.**
- The app: 48 tests, 37 from step 10 and 11 new. They show that lines arrive in order with the file's
  exact text, that they wait and arrive later when the API is down, that 5xx answers are tried again
  while a refused batch is dropped and counted, that a full queue drops the oldest lines, that
  20,000 lines are queued in under 2 s while the API hangs, and that the whole running app sends
  exactly the lines of its log file.
- Python: 61 tests, 8 new: reading lines, a request judged at its last line while an older one is still
  running, error and never-finished alerts, cold start, learning normal, and the API with a store.
- HDFS and BGL are unchanged: `scripts/08_check_engine.py` and `scripts/10_check_api.py` give
  0 mismatches and the same counts as before (only the speed numbers differ).

**End to end:** the real app on its hosted database, sending to a test API with a local test store.

| Check | Result |
|---|---|
| 2,000 requests at about 69 per second | 15,917 lines in the file, **15,917 received**; 2,000 requests judged, 0 alerts, 0 still open, 0 never-seen messages |
| From a request to its judgement | median **1.02 s** (max 1.04 s, 15 requests one by one) |
| API stopped, 300 requests, API started again | all **2,435 lines arrived** 13 s after the restart; 300 requests judged; 0 dropped |
| Database unreachable (a second copy of the app with a wrong database address) | 4 requests failed → **4 alerts**, each with its reasons (2 ERROR lines, the exception types); a healthy request at the same time was judged normal |
| Dashboard | the demo page shows the requests, the alerts and their reasons, and alerts per minute |

---

## 5. Limitations

- **Silent faults are missed.** An order that is paid but never shipped writes only INFO lines, and the
  error rule does not see it. The next step adds a detector that learns the normal **order of steps**.
- **One stream per API process.** When the API restarts, a new stream begins. Requests running at that
  moment are not judged.
- **Lines can be lost** if the API is down for longer than the queue can hold (50,000 lines, about 6,000
  requests), if it refuses a batch, or if the app is killed before its last send. They are counted and
  reported in the console.
- **`/ingest` does not check an API key in this step.** The app already sends one when it is set. Step 12
  adds the check before the API is hosted ([docs/12_hosting.md](12_hosting.md)).
- **"Normal" comes from our own traffic script.** Real customers may do things it never does. Their
  messages would show as never seen, though the error rule would not flag them.
- **Times in whole seconds.** In log time a request is judged in the same second it ends, so "median time
  to alert" shows 0 s. In real time it is about 1 s.
- **Same database server.** The alert store and the app's database share the hosted server and its free
  hours.

---

## 6. Questions a lecturer might ask

**Why does the app send its own lines instead of a log collector reading the file?** On Azure App
Service's free tier the app runs alone. A second program could not run next to it reliably, and another
server cannot read its files. Sending from inside the app works everywhere.

**Does detection make the shop slower?** No. Logging a line only puts it in a queue in memory. A test logs
20,000 lines in under 2 s while the detection API hangs. The sending happens in the background.

**What if the detection system is down?** The lines wait in the queue and are sent again with longer and
longer pauses. In the check, all 2,435 lines written during an outage arrived after the restart. Only a
very long outage drops lines, and those are counted.

**Why is a request judged at its last line?** The app writes a last line for every request, even when it
crashes. So the system knows exactly when a request is complete. HDFS has no such line and needs 13 h of
silence.

**Why a rule first, and not DeepLog?** The rule needs no training and its reasons are clear. It catches
crashes and hangs. Faults that write only normal-looking lines need a model of normal sequences: that is
the next step.

**Why are warnings not alerts?** About 23% of normal requests have one: a declined card or an unknown order
is normal business.
