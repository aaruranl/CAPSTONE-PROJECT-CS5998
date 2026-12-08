# Step 10 – Demo app (.NET order API)

**Goal of this step:** build a small, real application that **writes its own logs**. HDFS and BGL are
public logs that are replayed. This app makes it possible to test the method on a running system
whose faults are known exactly. Later steps generate traffic and faults, train detectors on its logs,
and connect it to the live system.

Code (in [`demo_app/`](../demo_app)):
- [`OrderApi/Services/`](../demo_app/OrderApi/Services): the business steps (orders, stock, payment, shipping).
- [`OrderApi/Logging/`](../demo_app/OrderApi/Logging): the request ID and the log line format.
- [`OrderApi/Data/`](../demo_app/OrderApi/Data): the PostgreSQL tables and the migration scripts.
- [`OrderApi/Program.cs`](../demo_app/OrderApi/Program.cs): connects the parts.
- [`OrderApi.Tests/`](../demo_app/OrderApi.Tests): 37 tests on a real PostgreSQL (step 11 adds 11 for log shipping).

```bash
cd demo_app/OrderApi
cp appsettings.example.json appsettings.json   # then put the PostgreSQL connection string in it
dotnet ef database update                      # creates the tables with the migration scripts
dotnet run                                     # then open http://localhost:5080/swagger

cd ..
dotnet test OrderApi.slnx                      # the tests (need PostgreSQL installed: brew install postgresql@17)
```

The app uses its own database, `CPDEMODB`, on the hosted PostgreSQL server. `appsettings.json` holds the
password, so it is not in the repository. The log is written to `demo_app/OrderApi/logs/`.

If the server is behind a connection pooler (as here), create the empty database once by hand
(`CREATE DATABASE "CPDEMODB"`): `dotnet ef` cannot create a database through the pooler.

---

## 1. What the app does

A small online shop: customers order products. It has 50 customers and 20 products.

| Endpoint | What it does |
|---|---|
| `POST /orders` | place an order (the main workflow) |
| `GET /orders/{id}` | show one order |
| `POST /orders/{id}/cancel` | cancel: refund, return the stock, stop the shipment |
| `GET /customers/{id}/orders` | the latest orders of a customer |
| `GET /products`, `GET /products/{id}` | show products |
| `POST /products/{id}/restock` | add stock |
| `GET /health` | is the app running? (open, not logged) |

**Why an order API?** An order has fixed steps in a fixed order: check the customer, reserve stock,
create the order, charge, ship, confirm. A clear normal order is needed before an abnormal one can be
recognised (a missing step, a repeated step, a wrong order).

## 2. The log format

```
2026-11-30T10:53:41.561Z INFO 7a908a4730de0734 StockService Reserved 2 of product 4, 198 left
time (UTC)               level request ID      component    message
```

**One request = one group.** Every request gets a random ID, and every line written while handling it
carries that ID. This is the same idea as the block ID in HDFS. A request also has a clear end: its
last line starts with `Finished`, `Refused` or `Failed`. So there is no 13-hour wait as with HDFS blocks.

## 3. Design decisions

| Decision | Why |
|---|---|
| Every message starts with its own verb | With this project's settings, the Drain parser separates messages of equal length by their **first word**. Tested first: `Order completed: 12` and `Order cancelled: 13` were merged into one event, `Completed order 12` and `Cancelled order 13` are not. |
| Failures also happen in normal use | Declined payments, empty stock, bank timeouts and wrong input are normal here. A rule such as "any warning is an anomaly" must not solve the problem. |
| The app makes the request ID, never the caller | A caller who can choose the ID could mix lines into another request's group. |
| The route pattern is logged, not the typed address | The address can contain anything, including a line break followed by a fake log line ("log injection"). |
| Only exception types are logged, not messages | Database errors contain the server address and user, and these logs will be published. |
| The log file holds only the app's own lines | Framework messages are not part of the business flow, and can contain the same secrets. |
| Stock is checked and reduced in one SQL statement | Reading first and subtracting later would let two orders take the last item. |
| The bank is called outside the database transaction | The bank is slow, and an open transaction blocks other orders. |
| Own database `CPDEMODB` | The orders and the alerts can never be mixed up, and removing the demo app means dropping one database. |
| EF migration scripts | Every change of the tables is a file in the repository, and applying it twice changes nothing. The first customers and products are part of it. |
| `/health` does not ask the database | A hosting service calls it every few seconds. That would keep the hosted database awake all month and use up its free hours. |
| Tests use a temporary PostgreSQL | They start their own server in a temporary folder and delete it afterwards, so a test can never change the real database. |
| API key, required outside development | Without a key the app refuses to start in production. |

## 4. Checks

**Tests.** 37 tests run against a real PostgreSQL, whose tables are made by the same migration scripts.
To check that the tests can fail, 19 bugs were put into a copy of the code one at a time (stock check
removed, no refund, shipping step skipped, API key not checked, table change without a migration, ...).
The tests caught all 19.

**Mixed traffic.** 3,000 requests, 12 at a time, without any planted fault, on a local PostgreSQL:

| Check | Result |
|---|---|
| Log lines | 24,316, all readable |
| Groups (requests) | 3,000, all with a correct first and last line |
| Lines per group | 3 to 18, mean 8.1 |
| Events found by the project's Drain parser | 38, none mixes two different first words |
| Different event sequences | 39 |
| Groups containing a warning | 691 (23%), although nothing was wrong |
| Stock: start + restocked - sold | equals the stock in the database (2,642) |

**The 23% matters:** a simple "any warning" rule would raise a false alarm on almost every fourth request.

**On the hosted database.** The same 3,000 requests ran without a single `ERROR` line.

| Check | Result |
|---|---|
| 30 orders of 20 pieces at once, 94 in stock | 4 succeed, 26 refused, 14 left: nothing oversold |
| 20 cancellations of the same order at once | 1 refund, 19 refused |
| Database address, user or password in the log | 0 times |
| Alert tables before and after (row counts and checksums) | identical |
| Migration rolled back and applied again | works, ends with the same tables and first rows |
| Time of one order | median 235 ms (the round trip to the database is about 10 ms) |

**Database stopped while running** (local test). Orders get 500, the request still ends with a `Failed`
line, the log contains no address, user or password, and the app recovers by itself.

## 5. Limitations

- **Simulated parts.** The bank, the shipping and the notifications are not real services.
- **I wrote both the app and the faults.** Results on it show how the method behaves on a controlled
  system. They are not evidence about real production systems.
- **The messages were written with the parser in mind** (section 3), so parsing is easier than on
  HDFS and BGL.
- **Request types are partly merged.** `Started GET /products` and `Started GET /orders/{id}` become one
  event. The next line of the request still tells them apart.
- **Lines of different requests are not always in exact time order** (97 of 24,316 lines were a little
  early), because requests run in parallel. Grouping by request ID does not depend on it.
- **The database server is shared** with the alert store. Heavy traffic on the demo app uses the same
  free compute hours, and an outage stops both.
- **The tests run on a local PostgreSQL 17**, the hosted one is version 18 behind a connection pooler.
  The race conditions were therefore also checked on the hosted one.
- **A crash between "reserve" and "complete"** leaves an order `Pending` with its stock reserved. A real
  shop would need a clean-up job.

---

## 6. Questions a lecturer might ask

**Why build an app when HDFS and BGL exist?** Their logs are old and replayed, and the labels were made
by others. Here the system is running, the faults are chosen, and their times and types are known.

**Why not use the HDFS or BGL model on this app?** The models know only the messages of their own
system. I checked all 42 message types of this app: both parsers match none of them, so every line
would be a never-seen event. The app needs its own training.

**How is an anomaly different from an error here?** A declined payment is logged as a warning but is
normal business. An order that is completed without charging has only INFO lines but is a real fault.
The detector has to judge the sequence of steps, not the log level.

**What stops someone from faking log lines?** Nothing typed by the caller is written as text: only
numbers, fixed words and route patterns. Line breaks are removed as a second protection.

**What happens if two customers order the last item at once?** The database checks and subtracts in one
statement, so one succeeds and the other gets "not available". A test with 30 parallel orders checks it.

**Why does one request have one ID, and not one order?** A request has a clear start and end, so it can
be judged at once. An order can be cancelled days later.
