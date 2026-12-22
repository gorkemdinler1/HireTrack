# HireTrack

[![HireTrack checks](https://github.com/gorkemdinler1/HireTrack/actions/workflows/checks.yml/badge.svg)](https://github.com/gorkemdinler1/HireTrack/actions/workflows/checks.yml)

A Turkish-language applicant tracking system built with **C# · ASP.NET Core 10 · EF Core · PostgreSQL 17**. A recruiter can open a role, review applications on a Kanban board, schedule interviews and record a hiring decision.

![Dashboard showing applications over time, the interview agenda and open positions](overview.png)

[Mobile preview](mobile.png) · [API and integration checks](tests/Program.cs) · [Browser checks](tests/browser.py)

## Run locally

Requires Docker with Compose v2. From a fresh checkout, generate two local secrets in a Bash shell with OpenSSL.

```bash
export POSTGRES_PASSWORD="$(openssl rand -hex 24)"
export HireTrack__Password="$(openssl rand -hex 16)"
docker compose up --build -d --wait
```

Open [HireTrack](http://127.0.0.1:5080) and enter the value of `HireTrack__Password`. To view it in your local terminal, run `printenv HireTrack__Password`. Keep these values private. Preserve both across restarts, for example in a local, gitignored `.env` file. The PostgreSQL volume keeps the database password used at initialization.

- Compose binds the app to localhost. Migrations run on startup.
- Demo mode populates an empty workspace with 6 jobs, 45 fictional applicants and 16 interviews. Set `HireTrack__Demo=false` before the first run for an empty workspace. Changing this flag preserves existing data.
- Stop with `docker compose down`. The named volume retains records.

## Try the workflow

1. Open **İlanlar → Yeni ilan**. Create a job, then select **Aday ekle**. You can reuse an existing profile across jobs.
2. On **Adaylar**, drag an application to **Mülakat** or open the card and choose a stage. Record a screening note. Use the list view to filter by role or stage.
3. Select **Mülakat planla**. Try booking the same interviewer into an overlapping slot. The second booking returns a conflict. Adjacent interviews are allowed.
4. Record **İşe alındı** or **Reddedildi**. This closes that application, cancels its pending interviews and records the decision. Other applications by the same candidate remain independent.

![Candidate board grouped by application stage](pipeline.png)

Use **Ctrl+K** or **⌘K** to find a candidate or job. The dashboard groups new applications by Istanbul calendar day and shows the next four scheduled interviews. The graph covers 7, 14 or 30 days.

## Design decisions

- **Candidate and application have different lifetimes.** A normalized email identifies a profile. A unique database index allows one application per candidate and posting. Notes, stage changes and interview events belong to the application.
- **Concurrent writes.** An endpoint filter opens a PostgreSQL transaction and acquires a transaction-scoped advisory lock before any business checks. The transaction commits before returning success. Competing stage changes carry the stage last seen by the client. A stale move returns HTTP 409.
- **Booking rules.** Times arrive with an explicit UTC offset, are stored in UTC and displayed in Türkiye time. Overlap checks use half-open intervals for both the candidate and the normalized interviewer name. A booking lasts 15–180 minutes.
- **Read consistency.** The UI loads one repeatable-read snapshot after login and each write. Use refresh to see other sessions' changes. The dashboard and filters run locally without a charting service.

| File | Responsibility |
| --- | --- |
| [Program.cs](Program.cs) | HTTP pipeline, transactions, snapshot and database startup |
| [HireDb.cs](HireDb.cs) | EF Core entities, relationships and constraints |
| [Hiring.cs](Hiring.cs) | Posting, application and interview commands |
| [WorkspaceAccess.cs](WorkspaceAccess.cs) | Rate-limited workspace login and HTTP-only cookie |
| [wwwroot](wwwroot) | Responsive HTML, CSS, JavaScript and SVG |

## API

Send JSON with `X-HireTrack: 1` on every write, including login. Keep the session cookie for subsequent requests. Business errors return a Turkish `detail` message.

| Method | Path | Purpose |
| --- | --- | --- |
| POST / DELETE | `/api/session` | Sign in with a password or sign out |
| GET | `/api/workspace` | Read jobs, candidates, applications, interviews and activities |
| POST | `/api/jobs` | Open a position |
| PUT | `/api/jobs/{id}/status` | Close or reopen for new applications |
| POST | `/api/applications` | Apply with a new profile or an existing candidate ID |
| PUT | `/api/applications/{id}/stage` | Submit a stage and expectedStage |
| POST | `/api/applications/{id}/notes` | Append a note |
| POST | `/api/interviews` | Schedule an interview |
| PUT | `/api/interviews/{id}/status` | Complete or cancel an interview |
| GET | `/health` | Check PostgreSQL connectivity |

## Verification and scope

GitHub Actions builds the Docker image and starts a disposable PostgreSQL database for every run. To reproduce the checks locally, use a **fresh demo database** with the credentials exported above, .NET 10 SDK and Python 3.12. Both suites create records.

```bash
python -m pip install playwright
python -m playwright install chromium
python tests/browser.py
dotnet run --project tests/Checks.csproj -c Release
```

The C# checks include simultaneous stage changes, cross-role scheduling conflicts and cancellation. Playwright exercises the Turkish UI, mobile layouts and drag-and-drop.

This portfolio demo uses a single shared recruiter workspace. Sessions expire after eight hours or on server restart. The snapshot and single write lock suit small demo datasets. Before using real applicant data, add individual identities, authorization, retention controls, HTTPS and scoped queries. Interviewers are identified by name. Scheduling is internal and sends no external invitations.

Typography and icons are served locally under the [Manrope](wwwroot/manrope-LICENSE.txt) and [Lucide](wwwroot/lucide-LICENSE.txt) licenses.
