# Step 13 – The fault switch: an incident on demand

**Goal of this step:** make the demo app fail **on purpose, while it runs**, so that the detection
system can be seen reacting to a real incident: a few seconds after the fault is switched on, alerts
with their reasons appear on the hosted dashboard. One fault is chosen so that the detector **cannot**
see it, to show honestly where the error rule ends.

Code:
- [`demo_app/OrderApi/Services/FaultSwitch.cs`](../demo_app/OrderApi/Services/FaultSwitch.cs): which faults are on, for how long, for which share of the requests.
- [`PaymentService.cs`](../demo_app/OrderApi/Services/PaymentService.cs), [`OrderService.cs`](../demo_app/OrderApi/Services/OrderService.cs): where the faults act.
- [`Endpoints/ApiEndpoints.cs`](../demo_app/OrderApi/Endpoints/ApiEndpoints.cs): `GET /faults`, `POST /faults/{name}`, `POST /faults/off`.
- [`scripts/14_demo_traffic.py`](../scripts/14_demo_traffic.py): `--fault` switches one on before sending traffic.
- Tests: [`FaultTests.cs`](../demo_app/OrderApi.Tests/FaultTests.cs) (11).

```bash
# a 2-minute incident while customers keep ordering (the dashboard shows it a few seconds later)
python scripts/14_demo_traffic.py --url https://capstone-d4aufmauf4bkcmg0.southeastasia-01.azurewebsites.net \
       --api-key <the demo app's key> --minutes 3 --fault bank-down --fault-minutes 2

# or by hand, with the API key in the X-Api-Key header (also from the Swagger page)
curl -X POST -H "X-Api-Key: <key>" "<demo app>/faults/bank-error?rate=0.5&minutes=3"
curl -H "X-Api-Key: <key>" "<demo app>/faults"                  # which faults are on
curl -X POST -H "X-Api-Key: <key>" "<demo app>/faults/off"      # all off
```

---

## 1. The faults

| Fault | What goes wrong | What the log shows | Error rule |
|---|---|---|---|
| `bank-down` | The bank does not answer. Every payment attempt times out; after 3 attempts the order is rejected (503) and its stock given back. | 3 × `WARN Timed out`, `ERROR Abandoned payment`, `ERROR Failed POST /orders: status 503` | **alert** |
| `bank-error` | The bank's answer cannot be read: an exception. The request crashes (500). The order stays `Pending` and its stock stays reserved, the damage a crash leaves behind. | `ERROR Crashed while handling the request [HttpRequestException]`, `ERROR Failed … status 500` | **alert** |
| `skip-payment` | A silent bug: the payment step is skipped, and the order is completed **without being charged**. | only INFO lines: the normal steps, minus `Charging` and `Approved` | **missed** |

Each fault is on for a number of minutes (`minutes`, default 5, at most 60) and hits a share of the
requests (`rate`, default 1 = all). It then switches itself off. Switching is logged like any other
operator action (`WARN Switched on fault bank-down for 2 min: 100% of the requests`).

**Why these three?** The first two are the most common kind of incident in a real shop: a service it
depends on fails. They write ERROR lines, so the error rule must catch them. The third writes nothing
unusual: the request looks like a normal order with two steps missing. Catching it needs a detector
that knows the normal **order of steps**, such as DeepLog. Here it shows what the error rule cannot do.

---

## 2. Design decisions

| Decision | Why |
|---|---|
| Switched on through the app's own API, while it runs | No redeploy, no restart: an incident can start in front of an audience. |
| Needs the API key, like every other endpoint | Strangers cannot break the shop. |
| Every fault switches itself off | A forgotten fault cannot keep breaking the shop, or use up the free tier's CPU minutes. |
| The faults act in the real code path (payment, order) | The log lines are written by the same code as in normal use: the detector is not shown anything special. |
| `bank-down` uses the bank's normal "no answer" path | The same lines as a real timeout, only every time instead of 2 % of the time. |
| A share of requests (`rate`) | A partly failing service is more realistic than a dead one, and harder to see. |
| No "hanging request" fault | A request that hangs would be flagged as "never finished" after 60 s, but its own last line would still arrive later and be counted as a request "not judged". That case is covered by the tests of step 11 instead. |
| The switch is kept in memory | One copy of the app runs; a restart switches every fault off, which is the safe direction. |

---

## 3. Checks

**Tests.** 11 new, 59 for the app in total: the exact steps of each fault (and that a crash logs the
exception type, never its message); a `Pending` order after a crash, an order without a payment after
`skip-payment`; a fault switches itself off when its time is up (with a clock the test moves forward);
all faults off at once; wrong requests refused (unknown fault, rate 0 or above 1, minutes 0 or above 60);
the switch needs the key.

**On Azure:** the hosted demo app, scoring API and dashboard (step 12), with the traffic script.

| Incident | Requests | What happened in the shop | Alerts |
|---|---|---|---|
| `bank-down`, 2 minutes | 30 | 13 orders rejected (503) | **13**, one for each failed order; 0 for the other 17 |
| `skip-payment`, 2 minutes | 30 | 13 orders completed **without a payment** (checked in the database) | **0** |
| `bank-error`, 1 minute | 16 | 6 requests crashed (500) | **6** |

The dashboard showed the `bank-down` alerts with their reasons ("2 line(s) with level ERROR",
e.g. "Abandoned payment for order 2871 after 3 attempts") within about a second of each failed order.

---

## 4. Limitations

- **`skip-payment` is not detected.** 13 unpaid orders, no alert. The error rule only sees ERROR lines and
  requests that never finish. A sequence model trained on normal requests is the way to catch it.
- **I wrote both the faults and the detector.** The faults are realistic but chosen; a real incident
  can look different.
- **`bank-error` leaves real damage in the demo database:** `Pending` orders whose stock stays reserved.
  That is the point of the fault, and the traffic script's restocking keeps the shop usable.
- **The switch's state is lost when the app restarts or sleeps** (Free tier): all faults are then off.

---

## 5. Questions a lecturer might ask

**Is this a fake?** The faults are simulated, but everything after the switch is real: the app's own code
handles the failure, writes its lines, sends them; the hosted scoring API judges them; the dashboard
shows the result.

**Why show a fault that is missed?** Because a detector must be judged on what it misses too. The error
rule is simple and needs no training, but it is blind to a bug that writes only normal-looking lines.

**Would DeepLog catch `skip-payment`?** It should: in normal use, `Created order` is always followed by
`Charging`. A request where it is followed by `Scheduled shipment` breaks that pattern. DeepLog is not
served online here (step 12: no PyTorch on the free tier).
