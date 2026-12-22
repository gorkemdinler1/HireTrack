# HireTrack

[![HireTrack checks](https://github.com/gorkemdinler1/HireTrack/actions/workflows/checks.yml/badge.svg)](https://github.com/gorkemdinler1/HireTrack/actions/workflows/checks.yml)

HireTrack is a Turkish-language applicant tracking system built with **C# and ASP.NET Core 10**. Recruiters can move applications through a Kanban pipeline, review résumés, book interviews and compare feedback. Hiring managers can measure conversion and time to hire by department.

**Clean Architecture · CQRS · MediatR · FluentValidation · EF Core · PostgreSQL 17**

[Architecture](#backend-architecture) · [Run locally](#run-locally) · [Try the workflow](#try-the-workflow) · [API](#api) · [Tests](#verification-and-scope)

![Dashboard showing applications over time, the interview agenda and open positions](overview.png)

[Audit history](audit.png) · [Analytics](analytics.png) · [Email delivery](notifications.png) · [Comparison](comparison.png) · [Interview evaluation](evaluation.png) · [Mobile preview](mobile.png) · [API and integration checks](tests/Program.cs) · [Browser checks](tests/browser.py)

## Backend architecture

Open [HireTrack.slnx](HireTrack.slnx) to inspect four production projects and the test runner. The arrows show compile-time project references.

```mermaid
flowchart TD
    Web["HireTrack · ASP.NET Core"] --> App["HireTrack.Application"]
    Web --> Infra["HireTrack.Infrastructure"]
    Infra --> App
    App --> Domain["HireTrack.Domain"]
```

| Project | Responsibility | Start reading |
| --- | --- | --- |
| [Domain](Domain) | Entities, stage history, scoring and scheduling rules. No external packages. | [Overlapping and adjacent interviews](Domain/RecruitingRules.cs) |
| [Application](Application) | Typed commands and queries, handlers, validators and interfaces for storage and external services. | [MediatR pipeline](Application/Messaging.cs) and [recruiting commands](Application/RecruitingCommands.cs) |
| [Infrastructure](Infrastructure) | EF Core stores, read projections, account credentials and the PostgreSQL mail outbox. | [Recruiting store](Infrastructure/RecruitingStore.cs) and [analytics reader](Infrastructure/AnalyticsReader.cs) |
| [Web host](HireTrack.csproj) | Minimal API routes, JWT and cookies, authorization, transaction scope, file handling, Serilog and Hangfire. | [Composition root](Program.cs) and [transaction behavior](RequestPipeline.cs) |

### Follow one request

1. An HR user moves an application from screening to interview. [The HTTP route](Hiring.cs) combines the route ID and the submitted stages into a `MoveApplicationCommand` and sends it through MediatR.
2. [FluentValidation](Application/RecruitingValidation.cs) checks both stage names before the database transaction opens. Invalid inputs return HTTP 400 with an `errors` dictionary keyed by field, the existing Turkish `detail` and a trace ID.
3. The transaction behavior acquires the write lock and rechecks the session. The handler compares the expected stage with the stored stage. A stale move returns HTTP 409.
4. A successful change commits the stage, timeline, audit record and any mail outbox changes together. Hangfire receives queued IDs after commit. A recovery job picks up work interrupted between commit and scheduling.
5. The browser requests a fresh workspace. [The query handler](Application/WorkspaceQuery.cs) selects the visibility rules and [the reader](Infrastructure/WorkspaceReader.cs) applies them in SQL. Protected reads that require an audit entry record it after the read transaction and before returning data.

CQRS here separates **20 commands and 8 queries** over one PostgreSQL database. Queries run in read-only, repeatable-read transactions. Both use the same data, so a refresh immediately after a successful change sees the committed result. The health check, bootstrap and background jobs run outside the MediatR pipeline.

## Run locally

Requires Docker with Compose v2. From a fresh checkout, generate two local secrets in a Bash shell with OpenSSL.

```bash
export POSTGRES_PASSWORD="$(openssl rand -hex 24)"
export HireTrack__AdminPassword="$(openssl rand -hex 16)"
docker compose up --build -d --wait
```

Sign in at [HireTrack](http://127.0.0.1:5080) as **admin** using the value of `HireTrack__AdminPassword`. This variable creates the first account once. Change your password under **Hesabım → Parolamı değiştir**. Changing the environment variable later cannot reset an existing password. Keep the environment values private and out of Git. Compose expects them on every run.

**Upgrading from the shared-password release?** Keep your current `POSTGRES_PASSWORD` and database volume. Replace the old `HireTrack__Password` variable with a new, private `HireTrack__AdminPassword` of 12–128 characters. Rebuild with the Compose command above. Existing jobs and interviews are retained. Prior session cookies no longer work. Earlier interviews have a display name only. Assign an account explicitly to grant access.

- Compose binds the app to localhost. Migrations run on startup. To upgrade, retain your existing secrets and volume and run `docker compose up --build -d --wait`. Existing interviews stay unrated until someone evaluates them.
- The Docker image includes Poppler, fonts and util-linux. For a native Linux installation, provide `/usr/bin/pdfinfo`, `/usr/bin/pdftoppm` and `/usr/bin/prlimit`.
- Demo mode populates an empty workspace with 6 jobs, 45 fictional applicants, 18 interviews and 4 evaluations. Set `HireTrack__Demo=false` before the first run for an empty workspace. Changing this flag preserves existing data.
- Stop with `docker compose down`. The named volume retains records.

## Accounts and permissions

In **Kullanıcılar → Kullanıcı ekle**, create an HR account and an Interviewer account. To try different accounts simultaneously, use separate browser profiles. Tabs in one profile share cookies.

| Role | Permissions |
| --- | --- |
| Admin | Read the audit history, manage recruiting and accounts, assign roles, reset another user's password, activate or deactivate accounts. |
| HR | Manage jobs, candidates, applications, notes and scheduling. View feedback, compare applicants and record external interview results. |
| Interviewer | See only assigned, non-cancelled interviews and the linked application, role and limited candidate profile. Record feedback, complete a started interview and evaluate it. |

![Administration screen with role descriptions and account controls](users.png)

All three roles can change their own password. Admins cannot disable or demote themselves. Interviewers cannot see contact information, applicant source, CVs, private notes or other reviewers' feedback. They can read the skills of assigned candidates. PostgreSQL queries enforce assignment scope before serialization. Cancelling or reassigning a meeting removes the previous interviewer's access to that meeting. Review pending assignments when disabling or changing a reviewer's role.

### Session lifecycle

- The API checks a signed 10-minute JWT and a live database session. Signing out revokes that session. Editing an account or changing a password revokes all of that user's sessions.
- Sessions last at most seven days from login. Each successful refresh consumes a single-use token and issues a replacement. Reuse of a spent token revokes its session family. Independent device sessions stay active. PostgreSQL stores refresh digests and ASP.NET Core Identity password hashes.
- The browser receives `hiretrack.access` and `hiretrack.refresh` in HttpOnly, SameSite=Strict cookies scoped to `/api` and `/api/session`. HTTPS requests also set Secure. A 401 triggers one coordinated refresh and retry. The browser never needs to read either token.
- The single-instance demo generates a random signing key on startup. A restart requires a refresh. For a stable key, set `HireTrack__JwtKey` to 64 random hex characters from `openssl rand -hex 32` before starting the service.

## Audit history and diagnostics

Sign in as **Admin** and open **Kullanıcılar → İşlem geçmişi**. Select a row to see the action, actor and role at the time of the event, target ID, result, timestamp and trace ID. For a stage change the summary includes both stages. Filter by category, account, result, date range in Türkiye time or a trace ID. Older installations start recording on upgrade and keep their existing application timelines.

![Admin history viewer showing account activity, CV access and background delivery](audit.png)

- **Scope.** The history covers sessions, accounts, recruiting changes, interviews, assessments, CV access, skills, reports and mail operations. Background deliveries use a system actor and share a trace across attempts for a given notification. Ordinary workspace reads and successful history pagination appear only in the operational logs. Denied attempts to open the history appear in the audit trail.
- **Consistency.** A write, its outbox changes and its audit row commit together. A failed audit insert rolls back the write. For rejected or rolled-back requests, a separate short-lived database context attempts to record the outcome. If PostgreSQL is unavailable, Serilog records the failure. Protected reads such as a CV download are logged before sending the response.
- **Storage.** A PostgreSQL trigger rejects updates, deletes and truncation of the audit table. Schema owners can change the trigger. There is no automatic audit purge. Restrict administrative access, separate migration privileges and establish a retention and archival policy before using real data.
- **Errors.** The global ASP.NET Core exception handler and status code pages return Turkish Problem Details. Copy the server-generated `X-Trace-Id` response header or the matching `traceId` in the error body into the history filter. Unhandled errors expose a generic message. The browser surfaces the trace ID on server errors.
- **Privacy.** Audit entries use identifiers and predefined summaries. Serilog records route templates, action, status, duration, exception type and trace ID. The logging pipeline excludes request bodies, query strings, authentication cookies, tokens, SQL, raw exceptions, note text and CV contents.

### Find an event in Loki

Compose sends structured JSON to stdout and to a local Grafana Loki instance. Move an application to another stage and run the following command. Replace `application.stage` with the trace ID from the history to narrow the result to a single request.

```bash
curl -fsSG http://127.0.0.1:3100/loki/api/v1/query_range \
  --data-urlencode 'query={app="hiretrack"} |= "application.stage"' \
  --data-urlencode 'limit=10'
```

[Loki configuration](loki.yaml) sets a seven-day retention period for operational logs in the `hire-logs` volume. Delivery is buffered and best effort. The local service uses no authentication and publishes port 3100 only on loopback. Keep it private and protect any remote deployment with TLS and access controls. Outside Compose, set `Logging__LokiUrl` to the Loki base URL to enable forwarding. With no URL, Serilog writes to stdout only.

## Try the workflow

1. Open **İlanlar → Yeni ilan**. Create a job, then select **Aday ekle**. You can reuse an existing profile across jobs.
2. On **Adaylar**, drag an application to **Mülakat** or open the card and choose a stage. Record a screening note. Use the list view to filter by role or stage.
3. Select **Mülakat planla** and choose a reviewer account or enter an external name. An external name grants no login access. Use **Görüşmeci ata** to assign an existing meeting. Try booking the same interviewer into an overlapping slot. The second booking returns a conflict. Adjacent interviews are allowed.
4. Record **İşe alındı** or **Reddedildi**. This closes that application, cancels its pending interviews and records the decision. Other applications by the same candidate remain independent.

![Candidate board grouped by application stage](pipeline.png)

Use **Ctrl+K** or **⌘K** to find a candidate or job. The dashboard groups new applications by Istanbul calendar day and shows the next four scheduled interviews. The graph covers 7, 14 or 30 days.

## Recruiting analytics

Sign in as Admin or HR and open **Analitik**. Choose a department and a period of up to 366 days. The default covers the last 30 calendar days including today in Istanbul. The chart switches between daily and cumulative totals. Hover, tap or use the arrow keys to inspect a day. The information button beside the dates explains the calculations in Turkish.

![Recruiting analytics for the fictional workspace with a daily trend, stage conversions and department results](analytics.png)

The report groups applications by **when they were submitted** and shows their outcomes as of the latest refresh. A hire decided in March for a February application contributes to the February cohort. Recent cohorts may have many undecided applications. Open and closed listings both count.

| Measure | Calculation |
| --- | --- |
| Applications and candidates | Each application belongs to one job. Each person counts once per group, even if they applied twice. Distinct candidate counts across departments can overlap. |
| Hire rate | Hired applications divided by all applications in the selection, including active and rejected ones. |
| Stage reach | Percentage of applications that ever reached a particular stage. Entering the interview stage counts independently of the number of interviews booked. A skipped stage contributes nothing. |
| Previous-stage conversion | Of the applications that reached the preceding stage, how many later reached the target stage? Repeated visits count once. A direct hire still counts as hired but cannot create an offer acceptance. |
| Time to hire | Elapsed time in 24-hour days from application creation to the first recorded hiring decision. The mean and median use only hires with a known decision time. Later notes have no effect. Missing results are shown as a dash. |

In **Performans raporu**, switch between departments and recruiting sources. Sort by a column, select a department name to filter the dashboard, or download **CSV indir** for the summary and both breakdowns. The UTF-8 CSV uses semicolons and decimal commas. It contains aggregate metrics only.

On a fresh demo, the 30-day report starts with **45 applications**, **3 hires** and a **6.7% hire rate**. Decisions after 9, 12 and 16 days yield a 12.3-day mean and a 12-day median. Existing databases keep their original dates. A one-time migration adds structured stage keys to recognized historical events and leaves free-text notes alone.

## Interview email and reminders

Compose starts a local [Mailpit inbox](http://127.0.0.1:8025) in **sandbox** mode. It captures email on the Docker network. Only the inbox UI and API are published on loopback. Use fictional data on a trusted development machine.

1. Sign in as Admin. Under **Kullanıcılar**, give an Interviewer account an optional email address.
2. Add a new application and schedule a meeting at least 25 hours ahead with that account. The candidate receives a receipt. The candidate and interviewer each receive a separate invitation with a `mulakat.ics` calendar attachment. External interviewer names alone have no delivery address.
3. Open **Mülakatlar → E-postalar** as Admin or HR. Select **Yenile** to refresh delivery states, then filter by recipient, notification type or status. The applicant profile has a log for that application only. Each view shows up to 250 recent entries.
4. Expect four scheduled reminders for this example, one per recipient **24 hours** and **1 hour** before the interview. Booking inside either window skips that reminder. Messages show Türkiye time. Calendar entries use UTC.
5. Cancel the interview after the invitations arrive. Pending reminders are skipped. Each cancellation refers to the recipient's original calendar event. Reassignment updates the reviewer invitations without duplicating the candidate's event. Closing an application cancels its pending interviews.

![HireTrack delivery log showing invitations and scheduled reminders for fictional recipients](notifications.png)

### Delivery settings

| `Mail__Mode` | Behavior |
| --- | --- |
| `sandbox` | Compose default. Uses `mailpit:1025` in Compose or `127.0.0.1:1025` for a native run. Ignores SMTP credentials and relay host overrides. |
| `off` | Native default. Does not start workers or create new mail. Stored jobs remain in PostgreSQL. |
| `smtp` | Sends real mail. Supply `Mail__Host`, `Mail__Port`, `Mail__Sender`, `Mail__Username` and `Mail__Password` through the deployment environment. Port 465 uses implicit TLS. Other ports require STARTTLS, with 587 as the default. |

Keep credentials outside source control. For live delivery use a separate database with demo data disabled, a verified sender and reviewed recipient addresses. The migration and demo seed send no mail. Changing delivery mode cannot convert sandbox mail into live deliveries.

### Background processing

The recruiting change and its outbox rows commit together. Hangfire stores jobs in PostgreSQL and receives only notification IDs. Two workers run in the web process. A startup and once-per-minute scan requeues due records if scheduling was interrupted. Workers check the delivery mode, appointment and reviewer again before sending. Reminders require a successful invitation before the reminder window.

MailKit retries failed submissions after 15 and 60 seconds through Hangfire. After three attempts, Admin or HR can use **Tekrar dene** to start another cycle in the same mode. A row lock prevents concurrent jobs from sending the same pending entry. **Gönderildi** means the SMTP server accepted the message. A crash after acceptance and before the database commit can still cause a duplicate. Each retry keeps the same message ID.

## Candidate profiles and shortlisting

**Admin and HR** can open a candidate in **Adaylar** and select **Yetenek ekle**. Enter a skill with Enter, paste a comma-separated list or pick a suggestion. The profile holds up to 20 distinct tags, each up to 40 characters. A person's skills and current CV appear across all their applications.

In **Adaylar → Filtreler**, choose **C#** and **PostgreSQL** with **Tümü** to require both skills. **En az biri** matches either one. Combine this with job, stage, application source, CV availability and an inclusive application date range in Türkiye time. Sort by application date, name or last application update. The board and list keep the same filters. The counter counts applications, so one candidate can appear under several jobs.

![Shortlist of applications matching both selected skills](filters.png)

Use **CV yükle** to attach one unencrypted PDF up to 5 MiB and 10 pages. Choose **Görüntüle** to turn pages and zoom, or **İndir** to download the original. Replacing or deleting the CV affects every application by that candidate. The demo uses fictional data and includes no preloaded CV files.

<details>
<summary>PDF viewer with a fictional two-page CV</summary>

![First page of an example CV with page controls, zoom and download](resume.png)

</details>

## Interview evaluation and candidate comparison

Open **Karşılaştır** as Admin or HR. A fresh demo starts with three .NET applicants and four assessments. Select two to four applicants for the same job, or use **Karşılaştır** on a profile to start with that application. Click a name in the comparison to open its interview history. Search covers names and profile skills.

![Three applicants for the same job, with technical averages, skill ratings and reviewer notes](comparison.png)

### Record an assessment

1. Under **Mülakatlar**, mark a started interview complete. Use **Değerlendir** from the meeting or candidate profile. To try this immediately on a fresh demo, open **Berk Duman** as Admin. His completed interview has an external interviewer and no assessment yet.
2. Rate technical knowledge, problem solving, practical work and communication from 1 (beginner) to 5 (expert). Score individual skills only when observed. Record a concrete strength and a development area.
3. Save to update the profile and comparison. Each interview has one current assessment. The assigned interviewer writes it. For an external interview with no assigned account, Admin or HR records it. Only its original author can revise it. Each save adds an event to the application timeline.

![Turkish assessment form with four criteria, optional skill ratings and written observations](evaluation.png)

### Read the scores

- **Technical score** is the mean of knowledge, problem solving and practical work across evaluated rounds for that application. For example, a round with 5, 4 and 4 gives **4.33 / 5**. Calculations use the original scores, rounded only for the final result.
- **Communication and individual skills** have their own averages. Each skill includes only rounds where it was rated. A dash or **Puan yok** means the rating is missing. The comparison includes the number of assessed rounds and the most recently saved notes.
- **Scope** stays within one job. Separate applications by the same person have independent scores. Interviewers can read their own evaluations only. The comparison preserves selection order. Saving a score never changes a hiring stage or issues a hiring decision.

## Design decisions

- **Candidate and application have different lifetimes.** A normalized email identifies a profile. A unique database index allows one application per candidate and posting. Notes, stage changes and interview events belong to the application.
- **Private documents.** Only Admin and HR may access CV metadata, preview pages and original files. Poppler renders JPEG pages with CPU, memory, output and time limits before the write lock is taken. Each successful upload atomically replaces the previous document and its previews in PostgreSQL. The workspace response contains only metadata. Each download or preview checks authorization and both candidate and document IDs, so old links expire on replacement.
- **Concurrent writes.** A MediatR behavior opens a PostgreSQL transaction and acquires a transaction-scoped advisory lock before modifying records. The transaction commits before returning success. Competing stage changes carry the stage last seen by the client. A stale move returns HTTP 409.
- **Booking rules.** Times arrive with an explicit UTC offset, are stored in UTC and displayed in Türkiye time. Overlap checks use half-open intervals for both the candidate and the interviewer account ID. External names use normalized name matching for conflicts. A booking lasts 15–180 minutes.
- **Read consistency.** The UI loads one repeatable-read snapshot after login and each write. Use refresh to see other sessions' changes. The dashboard and filters run locally without a charting service.

### Code guide

| Feature | Implementation |
| --- | --- |
| Account provisioning, password changes and session revocation | [Account handlers](Application/AccountManagement.cs), [session handlers](Application/SessionManagement.cs) and [JWT cookies](WorkspaceAccess.cs) |
| Résumés and skills | [HTTP upload limits](CandidateProfiles.cs), [PDF preview](PdfPreview.cs) and [document handlers](Application/CandidateDocuments.cs) |
| Evaluation and comparison | [Assessment commands](Application/EvaluationCommands.cs) and [comparison queries](Application/EvaluationQueries.cs) |
| Reporting | [Analytics](Application/AnalyticsQuery.cs) and [audit history](Application/AuditQuery.cs) |
| Email | [PostgreSQL outbox](Infrastructure/NotificationOutbox.cs), [Hangfire workers](MailJobs.cs) and [iCalendar messages](MessageComposer.cs) |
| Diagnostics | [Audit events](AuditTrail.cs), [Serilog sinks](OperationalLogs.cs) and [exception handling](ApiExceptionHandler.cs) |
| Persistence | [EF context](HireDb.cs) and [existing migrations](Migrations) are linked into the [Infrastructure project](Infrastructure/HireTrack.Infrastructure.csproj) |
| Browser | [HTML, CSS, JavaScript and SVG](wwwroot) |

## API

Include `X-HireTrack: 1` on every write, including login. Use JSON for request bodies except for the multipart CV upload. Preserve both cookies in a cookie jar. API errors use `application/problem+json` with `status`, `title`, `detail` and `traceId`.

| Method | Path | Purpose |
| --- | --- | --- |
| POST / DELETE | `/api/session` | Sign in with username and password or sign out |
| POST | `/api/session/refresh` | Rotate the refresh cookie and issue a JWT |
| PUT | `/api/session/password` | Send currentPassword and newPassword, then sign in again |
| GET / POST | `/api/users` | List or create accounts as Admin. Interviewers accept an optional email |
| PUT | `/api/users/{id}` | Update fullName, role, active, interviewer email and optionally password as Admin |
| GET | `/api/workspace` | Read jobs, candidates, applications, interviews and activities |
| POST | `/api/jobs` | Open a position |
| PUT | `/api/jobs/{id}/status` | Close or reopen for new applications |
| PUT | `/api/candidates/{id}/skills` | Replace tags with `{"skills":["C#","SQL"]}` or clear with `{"skills":[]}` |
| PUT | `/api/candidates/{id}/resume` | Send a single `multipart/form-data` field named `file` with type `application/pdf`. Returns document metadata and a new ID |
| GET | `/api/candidates/{id}/resume/{resumeId}` | Download the original PDF as an attachment |
| GET | `/api/candidates/{id}/resume/{resumeId}/pages/{page}` | Fetch a JPEG preview, starting at page 1 |
| DELETE | `/api/candidates/{id}/resume/{resumeId}` | Remove the current file and its pages |
| POST | `/api/applications` | Apply with a new profile or an existing candidate ID |
| PUT | `/api/applications/{id}/stage` | Submit a stage and expectedStage |
| POST | `/api/applications/{id}/notes` | Append a note |
| POST | `/api/interviews` | Schedule with interviewerId or an external interviewer name |
| PUT | `/api/interviews/{id}/assignment` | Assign an active interviewerId |
| POST | `/api/interviews/{id}/feedback` | Submit feedback text as the assigned Interviewer |
| PUT | `/api/interviews/{id}/status` | Complete or cancel an interview |
| PUT | `/api/interviews/{id}/evaluation` | Create or revise an assessment for a completed interview |
| GET | `/api/audit` | Admin only. Filter by `category`, `actorId`, `outcome` (success, denied, failed), `traceId`, inclusive `from` and `to` dates. Pass the previous `nextBefore` as `before` for older entries. Default `limit` is 25, maximum 100. |
| GET | `/api/analytics` | Read aggregate results as Admin or HR. Optional inclusive `from` and `to` dates in `YYYY-MM-DD` format and an exact `department` name. Example query `?from=2026-12-01&to=2026-12-22&department=Tasarım` |
| GET | `/api/notifications` | Read mode and latest 250 entries as Admin or HR. Optionally filter by `?applicationId=30` |
| POST | `/api/notifications/{id}/retry` | Retry a failed message in the same mode as Admin or HR |
| GET | `/api/comparisons?ids=30,33,37` | Compare 2–4 distinct application IDs for one job as Admin or HR. Use IDs from your workspace |
| GET | `/health` | Check PostgreSQL connectivity |

### Evaluation request

Use `revision: 0` for the first submission. On edits send the current revision from `workspace.evaluations` and the complete list of ratings to retain. Each success returns the saved evaluation and its incremented revision. A stale edit returns HTTP 409. Refresh and review the latest version before submitting again.

```json
{
  "revision": 0,
  "knowledge": 5,
  "problemSolving": 4,
  "practical": 4,
  "communication": 5,
  "skillScores": [
    { "skill": "React", "score": 5 },
    { "skill": "TypeScript", "score": 4 }
  ],
  "strengths": "Identified unnecessary renders using the React profiler.",
  "improvements": "Add component tests for failure cases."
}
```

New skill ratings must match a profile tag. Earlier ratings survive profile tag changes. Each assessment accepts up to 20 distinct skills, plus two required notes of up to 1,000 characters each.

## Verification and scope

With the .NET 10 SDK, run [architecture checks](tests/ArchitectureChecks.cs) without starting any services. They verify dependency boundaries, handler registrations, interview overlap rules and MediatR dispatch with a test store. The full suite also checks correlated validation errors over HTTP.

```bash
dotnet build HireTrack.slnx -c Release
dotnet run --project tests/Checks.csproj -c Release --no-build -- --architecture
```

GitHub Actions builds the Docker image and starts disposable PostgreSQL, Mailpit and Loki services for every run. To reproduce the checks locally, use a **fresh demo database and empty Mailpit inbox** in sandbox mode with the credentials exported above, .NET 10 SDK and Python 3.12. Both suites create records and require sandbox mode.

```bash
python -m pip install playwright
python -m playwright install chromium
python tests/browser.py
dotnet run --project tests/Checks.csproj -c Release
```

The [audit checks](tests/AuditChecks.cs) verify role restrictions, session attribution, redaction, trace correlation, malformed JSON, rejected updates and cursor pagination. Playwright also matches a denied request to its record in the admin viewer and in Loki, and checks that a private query marker never reaches the log.

The [C# access checks](tests/AccessChecks.cs) cover refresh rotation, replay, revocation, role restrictions, feedback and private fields. The recruiting suite checks simultaneous stage changes and scheduling conflicts. The [profile checks](tests/ProfileChecks.cs) verify tag limits, PDF validation, download integrity, access restrictions and document replacement. The [evaluation checks](tests/EvaluationChecks.cs) test authorship, competing edits, skill changes, multiple rounds, missing ratings and job boundaries. The [mail checks](tests/MailChecks.cs) exercise scheduled delivery, notification access, reassignment and cancellation. The [analytics checks](tests/AnalyticsChecks.cs) cover authorization, date windows, skipped and revisited stages, multiple applications per person and empty cohorts. Playwright verifies dashboard filters, keyboard navigation, sorting and the exported CSV. It inspects actual Mailpit messages and matching calendar event IDs. It also exercises all three roles, automatic refresh, mobile layouts, drag-and-drop, a generated two-page CV, filters, assessment editing and comparison.

This portfolio demo supports one organization. The snapshot and single write lock suit small datasets. Before using real applicant data, configure end-to-end HTTPS, secure secret management, account recovery, malware scanning and retention policies. PDF validation and page rendering do not constitute a malware scan. Email notifications do not track bounces or calendar replies.

Typography and icons are served locally under the [Manrope](wwwroot/manrope-LICENSE.txt) and [Lucide](wwwroot/lucide-LICENSE.txt) licenses.
