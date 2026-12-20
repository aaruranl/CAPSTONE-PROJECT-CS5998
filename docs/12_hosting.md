# Step 12 – Hosting: the whole live system on Azure

**Goal of this step:** put the three parts of the live system on the internet, so that the demo app's
logs reach the detection system with nobody's laptop in between, and the results can be shown with one
link.

| Part | What it is | Address |
|---|---|---|
| Dashboard | Streamlit, Python 3.13 | https://capstone-dashboard-cadredc3fabjbxgd.southeastasia-01.azurewebsites.net |
| Demo app | the .NET 10 orders API (step 10) | https://capstone-d4aufmauf4bkcmg0.southeastasia-01.azurewebsites.net/swagger |
| Scoring API | FastAPI, Python 3.13 (step 5) | https://capstone-api-h3dmazhvejfpayd8.southeastasia-01.azurewebsites.net/docs |

All three run on **one Azure App Service plan, Free tier (F1), Linux, in Southeast Asia (Singapore)**,
next to the Neon database (also in Singapore). The demo app keeps its data in the database `CPDEMODB`;
the alert store is the database `capstone`, as before.

A request to the demo app now travels like this: the app writes its log lines and sends them, about once
a second, to the hosted scoring API (step 11). The API judges each request when its last line arrives
and saves the result in the alert store. The hosted dashboard reads the alert store every 5 seconds.

Code:
- [`demo_app/deploy.sh`](../demo_app/deploy.sh) and [`Azure.pubxml`](../demo_app/OrderApi/Properties/PublishProfiles/Azure.pubxml): deploy the demo app.
- [`scripts/16_deploy_to_azure.sh`](../scripts/16_deploy_to_azure.sh): deploy the scoring API or the dashboard.
- [`requirements-api.txt`](../requirements-api.txt), [`requirements-dashboard.txt`](../requirements-dashboard.txt): what each hosted app installs.
- [`src/store.py`](../src/store.py) `setting()`: where the apps find their values.
- [`src/api.py`](../src/api.py): the API key, and a `/health` that shows no database address.
- [`hosting.example.json`](../hosting.example.json), [`appsettings.Production.json`](../demo_app/OrderApi/appsettings.Production.json).
- Tests: five new ones in [`tests/test_api.py`](../tests/test_api.py).

```bash
cd demo_app && ./deploy.sh                                                # the demo app
scripts/16_deploy_to_azure.sh api        capstone-api.PublishSettings      # the scoring API
scripts/16_deploy_to_azure.sh dashboard  capstone-dashboard.PublishSettings # the dashboard
```

---

## 1. Setting up the apps (once, in the Azure portal)

1. **Create a Web App** (App Services → Create → Web App) for each part: runtime .NET 10 or Python 3.13,
   Linux, Southeast Asia, the same Free F1 plan. Under *Deployment*, **Basic authentication: Enable**:
   without it there is no publish profile.
2. **Startup command** (Configuration → General settings), which tells Azure how to start a Python web app:
   - scoring API: `python -m uvicorn src.api:app --host 0.0.0.0 --port 8000`
   - dashboard: `python -m streamlit run dashboard/app.py --server.port 8000 --server.address 0.0.0.0`,
     and **Web sockets: On** (a Streamlit page talks to its server over a web socket).
3. **Download the publish profile** (Overview → Download publish profile) into the project folder.
4. Demo app only: the app setting `ApiKey`. In Production the demo app refuses to start without it.

## 2. How deploying works

A **publish profile** is a small file from the portal with the app's deployment address and a deployment
password. Deploying with it means: build the app on this computer, pack it in a zip file, and send the zip
to the app's deployment service ("Kudu"), which unpacks it and restarts the app.

- **Demo app:** `dotnet publish -p:PublishProfile=Azure` does all of that (the "Zip Deploy" method of the
  .NET SDK). `deploy.sh` only reads the password from the publish profile and hands it over.
- **Scoring API and dashboard:** the script packs only what that app needs (the code, its small
  requirements file renamed to `requirements.txt`, the data files it reads, and `hosting.json`). A
  `.deployment` file in the zip tells Azure to install the packages itself, on Linux, after the upload.
  The packages cannot be installed on this computer: they would be macOS builds.

| App | What is uploaded |
|---|---|
| Demo app | the compiled app (9 MB) |
| Scoring API | `src/`, the demo app's frozen parser (`data/processed/demo/`), `results.csv` (60 KB) |
| Dashboard | `src/`, `dashboard/`, `.streamlit/`, the HDFS and BGL label files, `results.csv` (14 MB) |

## 3. Where the settings are

The repository is public, so no password or key may be in it. Every value that is secret is in a
git-ignored file that stays on this computer and is uploaded with the app.

| Value | Where | In git? |
|---|---|---|
| Demo app: database connection | `demo_app/OrderApi/appsettings.json` | no |
| Demo app: the scoring API's key (`LogShipping:ApiKey`) | `demo_app/OrderApi/appsettings.json` | no |
| Demo app: where to send its lines (`LogShipping:Url`), log folder | `appsettings.Production.json` | yes (no secret) |
| Demo app: its own key (`ApiKey`) | Azure app setting | no |
| Scoring API and dashboard: alert store, API key, the API's address | `hosting.json` | no |

`hosting.json` is read **only on Azure** (Azure sets `WEBSITE_SITE_NAME`; `src/store.py` checks it). On
this computer the apps use `.env`, exactly as before, so the local scoring API stays open and the local
dashboard keeps using the local API.

---

## 4. Design decisions

| Decision | Why |
|---|---|
| All three apps on one Free F1 plan | No cost. The plan has 1 GB of memory for all three: the scoring API uses about 190 MB, the dashboard about 270 MB, the demo app about 175 MB (measured on this computer), about 635 MB together. |
| PyTorch is loaded only when a DeepLog model is used | The hosted apps never serve DeepLog. PyTorch alone needs about 600 MB of disk and 150 MB of memory. The scoring API went from 371 MB to 230 MB when it starts. |
| Two small requirements files | Each app installs only what it imports: 96 MB (API) and 177 MB (dashboard) once packed, on a plan with 1 GB of disk. |
| The scoring API needs a key on `/score`, `/ingest`, `/flush`, `/reset` | Without it, anyone could fill the alert store or use up the plan's 60 CPU minutes a day. `/health`, `/detectors` and `/docs` stay open: they change nothing. |
| On Azure, the API refuses to start without a key | A forgotten setting must not leave a public address open. The demo app has the same rule. |
| `/health` shows `postgresql, hosted (Neon)`, not the address | Before, it showed the database host and user. A public page must not. It also no longer asks the database anything, so frequent health checks do not keep the database awake. |
| The dashboard sends the key from the server | The key is never in the page a viewer receives. |
| Values in git-ignored files, not app settings | Everything needed to deploy is in the project folder, and nothing secret is in the public repository. |
| Region Southeast Asia | The database is in Singapore: each query is a short trip. |
| The demo app's log files capped at 20 files of 20 MB | The plan has 1 GB of disk for everything. |
| Streamlit's developer menu hidden (`toolbarMode = "viewer"`) | Viewers should not see "Deploy" or developer options. |

---

## 5. Checks

**Tests.** Python: 66 (5 new: the key is needed only where it should be; `/health` never shows the
database address; on Azure the API will not start without a key; the API starts without PyTorch;
`hosting.json` is read on Azure only). The demo app: 48, unchanged.

**Before uploading:** each requirements file was installed into an empty Python environment and the app
was run from it, with a key and a test store: the API refused lines without the key, judged a crashing
request as an alert with them, and used 189 MB; the dashboard (272 MB) showed the demo page and scored
pasted lines through the API.

**On Azure:**

| Check | Result |
|---|---|
| Scoring API | `/health` answers with `postgresql, hosted (Neon)` and `api_key: true`; lines without the key: 401; a crashing request sent to `/score`: alert, "2 line(s) with level ERROR" |
| Dashboard | the page works (web sockets), reads the alert store, finds the API; no "Deploy" button |
| 20 requests to the demo app | **20 requests judged**, 0 still open, 0 alerts (all normal use) |
| Lines written by the demo app vs received by the API | **202 and 202** |
| Disk of the plan | 411 MB of 1 GB used |
| Start after sleeping | scoring API 25 s, dashboard 35 s, demo app 3–17 s |

The very first start of the scoring API took 5½ minutes: Azure downloaded its Python 3.13 image to the
plan's machine. That happens once; the dashboard then used the same image.

**One loss, explained.** Right after the deploy that switched sending on, 6 requests (14 lines) were not
judged. Azure keeps the **old copy** of an app serving until the new copy is ready, and the old copy had
sending switched off. The log file on Azure, which both copies write, shows them before 14:38:18; from
then on every line arrived. Later deploys cannot lose requests this way, because both copies send.

---

## 6. Limitations

- **The apps sleep** after about 20 minutes without visitors (the Free tier has no "Always On"). The first
  visit then waits 25–35 seconds. Lines sent by the demo app while the API wakes up wait in its queue.
- **Each time the scoring API wakes up, a new stream begins** (a new run in the dashboard's Stream list).
  Requests running at that moment are not judged.
- **60 CPU minutes a day** for all three apps together. Enough for demonstrations; a traffic script left
  running all day could use it up, and Azure then stops the apps until the next day.
- **One copy of each app.** Nothing takes over if it fails.
- **During a deploy two copies of the demo app write the same log file** for a few seconds.
- **The deployment passwords** (publish profiles) are basic passwords. When the project ends, reset them
  (Overview → Reset publish profile).
- **Shared database server.** The demo app's data and the alert store share Neon's free hours.

---

## 7. Questions a lecturer might ask

**Why Azure App Service and not a virtual machine?** App Service runs an app from its code: no operating
system to install or patch, HTTPS included. The Free tier is enough for a demonstration.

**Why does the scoring API not use DeepLog online?** It would need PyTorch: 600 MB of disk on a plan with
1 GB for everything. The live systems use a rule (demo app, BGL) or logistic regression (HDFS); DeepLog is
compared offline.

**Where are the passwords?** In two git-ignored files on the developer's computer (`appsettings.json`,
`hosting.json`), uploaded with each app. The public repository has only examples with placeholders.

**What happens if the scoring API is down?** The demo app keeps its lines in a queue and sends them again
(step 11). Customers of the shop notice nothing.

**Can anyone send lines to the API?** No: `/ingest` needs the key. Without it the answer is 401 and
nothing is stored.
