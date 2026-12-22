# HireTrack

[![HireTrack checks](https://github.com/gorkemdinler1/HireTrack/actions/workflows/checks.yml/badge.svg)](https://github.com/gorkemdinler1/HireTrack/actions/workflows/checks.yml)

A Turkish-language applicant tracking system built with **C# · ASP.NET Core 10 · EF Core · PostgreSQL 17**. Personal accounts use JWT authentication, rotating refresh tokens and role-based authorization. A recruiter can open a role, review applications on a Kanban board, schedule interviews and record a hiring decision.

![Dashboard showing applications over time, the interview agenda and open positions](overview.png)

[Mobile preview](mobile.png) · [API and integration checks](tests/Program.cs) · [Browser checks](tests/browser.py)

## Run locally

Requires Docker with Compose v2. From a fresh checkout, generate two local secrets in a Bash shell with OpenSSL.

```bash
export POSTGRES_PASSWORD="$(openssl rand -hex 24)"
export HireTrack__AdminPassword="$(openssl rand -hex 16)"
docker compose up --build -d --wait
```

Sign in at [HireTrack](http://127.0.0.1:5080) as **admin** using the value of `HireTrack__AdminPassword`. This variable creates the first account once. Change your password under **Hesabım → Parolamı değiştir**. Changing the environment variable later cannot reset an existing password. Keep the environment values private and out of Git. Compose expects them on every run.

**Upgrading from the shared-password release?** Keep your current `POSTGRES_PASSWORD` and database volume. Replace the old `HireTrack__Password` variable with a new, private `HireTrack__AdminPassword` of 12–128 characters. Rebuild with the Compose command above. Existing jobs and interviews are retained. Prior session cookies no longer work. Earlier interviews have a display name only. Assign an account explicitly to grant access.

- Compose binds the app to localhost. Migrations run on startup.
- Demo mode populates an empty workspace with 6 jobs, 45 fictional applicants and 16 interviews. Set `HireTrack__Demo=false` before the first run for an empty workspace. Changing this flag preserves existing data.
- Stop with `docker compose down`. The named volume retains records.

## Accounts and permissions

In **Kullanıcılar → Kullanıcı ekle**, create an HR account and an Interviewer account. To try different accounts simultaneously, use separate browser profiles. Tabs in one profile share cookies.

| Role | Permissions |
| --- | --- |
| Admin | Manage recruiting and accounts, assign roles, reset another user's password, activate or deactivate accounts. |
| HR | Manage jobs, candidates, applications, notes and scheduling. View interviewer feedback. |
| Interviewer | See only assigned, non-cancelled interviews and the linked application, role and limited candidate profile. Record feedback and complete an interview after it starts. |

![Administration screen with role descriptions and account controls](users.png)

All three roles can change their own password. Admins cannot disable or demote themselves. Interviewers cannot see contact information, applicant source, private notes or other reviewers' feedback. PostgreSQL queries enforce assignment scope before serialization. Cancelling or reassigning a meeting removes the previous interviewer's access to that meeting. Review pending assignments when disabling or changing a reviewer's role.

### Session lifecycle

- The API checks a signed 10-minute JWT and a live database session. Signing out revokes that session. Editing an account or changing a password revokes all of that user's sessions.
- Sessions last at most seven days from login. Each successful refresh consumes a single-use token and issues a replacement. Reuse of a spent token revokes its session family. Independent device sessions stay active. PostgreSQL stores refresh digests and ASP.NET Core Identity password hashes.
- The browser receives `hiretrack.access` and `hiretrack.refresh` in HttpOnly, SameSite=Strict cookies scoped to `/api` and `/api/session`. HTTPS requests also set Secure. A 401 triggers one coordinated refresh and retry. The browser never needs to read either token.
- The single-instance demo generates a random signing key on startup. A restart requires a refresh. For a stable key, set `HireTrack__JwtKey` to 64 random hex characters from `openssl rand -hex 32` before starting the service.

## Try the workflow

1. Open **İlanlar → Yeni ilan**. Create a job, then select **Aday ekle**. You can reuse an existing profile across jobs.
2. On **Adaylar**, drag an application to **Mülakat** or open the card and choose a stage. Record a screening note. Use the list view to filter by role or stage.
3. Select **Mülakat planla** and choose a reviewer account or enter an external name. An external name grants no login access. Use **Görüşmeci ata** to assign an existing meeting. Try booking the same interviewer into an overlapping slot. The second booking returns a conflict. Adjacent interviews are allowed.
4. Record **İşe alındı** or **Reddedildi**. This closes that application, cancels its pending interviews and records the decision. Other applications by the same candidate remain independent.

![Candidate board grouped by application stage](pipeline.png)

Use **Ctrl+K** or **⌘K** to find a candidate or job. The dashboard groups new applications by Istanbul calendar day and shows the next four scheduled interviews. The graph covers 7, 14 or 30 days.

## Design decisions

- **Candidate and application have different lifetimes.** A normalized email identifies a profile. A unique database index allows one application per candidate and posting. Notes, stage changes and interview events belong to the application.
- **Concurrent writes.** An endpoint filter opens a PostgreSQL transaction and acquires a transaction-scoped advisory lock before any business checks. The transaction commits before returning success. Competing stage changes carry the stage last seen by the client. A stale move returns HTTP 409.
- **Booking rules.** Times arrive with an explicit UTC offset, are stored in UTC and displayed in Türkiye time. Overlap checks use half-open intervals for both the candidate and the interviewer account ID. External names use normalized name matching for conflicts. A booking lasts 15–180 minutes.
- **Read consistency.** The UI loads one repeatable-read snapshot after login and each write. Use refresh to see other sessions' changes. The dashboard and filters run locally without a charting service.

| File | Responsibility |
| --- | --- |
| [Program.cs](Program.cs) | HTTP pipeline, transactions and database startup |
| [HireDb.cs](HireDb.cs) | EF Core entities, relationships and constraints |
| [Hiring.cs](Hiring.cs) | Posting, application and interview commands |
| [WorkspaceAccess.cs](WorkspaceAccess.cs) | JWT validation, refresh rotation and logout |
| [Accounts.cs](Accounts.cs) | Account provisioning, password changes and revocation |
| [Workspace.cs](Workspace.cs) | Role-scoped queries and contact redaction |
| [wwwroot](wwwroot) | Responsive HTML, CSS, JavaScript and SVG |

## API

Send JSON with `X-HireTrack: 1` on every write, including login. Preserve both cookies in a cookie jar. Business errors return a Turkish `detail` message.

| Method | Path | Purpose |
| --- | --- | --- |
| POST / DELETE | `/api/session` | Sign in with username and password or sign out |
| POST | `/api/session/refresh` | Rotate the refresh cookie and issue a JWT |
| PUT | `/api/session/password` | Send currentPassword and newPassword, then sign in again |
| GET / POST | `/api/users` | List or create accounts as Admin |
| PUT | `/api/users/{id}` | Update fullName, role, active and optionally password as Admin |
| GET | `/api/workspace` | Read jobs, candidates, applications, interviews and activities |
| POST | `/api/jobs` | Open a position |
| PUT | `/api/jobs/{id}/status` | Close or reopen for new applications |
| POST | `/api/applications` | Apply with a new profile or an existing candidate ID |
| PUT | `/api/applications/{id}/stage` | Submit a stage and expectedStage |
| POST | `/api/applications/{id}/notes` | Append a note |
| POST | `/api/interviews` | Schedule with interviewerId or an external interviewer name |
| PUT | `/api/interviews/{id}/assignment` | Assign an active interviewerId |
| POST | `/api/interviews/{id}/feedback` | Submit feedback text as the assigned Interviewer |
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

The [C# access checks](tests/AccessChecks.cs) cover refresh rotation, replay, revocation, role restrictions, feedback and private fields. The recruiting suite checks simultaneous stage changes and scheduling conflicts. Playwright tests all three roles, automatic refresh, mobile layouts and drag-and-drop.

This portfolio demo supports one organization. The snapshot and single write lock suit small datasets. Before using real applicant data, configure end-to-end HTTPS, secure secret management, account recovery and retention policies. Scheduling is internal and sends no external invitations.

Typography and icons are served locally under the [Manrope](wwwroot/manrope-LICENSE.txt) and [Lucide](wwwroot/lucide-LICENSE.txt) licenses.
