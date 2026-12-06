# Free Space

Real-time lecture-hall and lab availability for a college. An instructor scans the QR code on a room's door with an enrolled phone; the
room turns *occupied* on every board until they check out (or the scheduled slot ends). Administrators manage rooms, schedules, users,
devices and reports.

* **Back end:** C# / ASP.NET Core (minimal APIs), layered `Domain → Application → Infrastructure → Web`, no NuGet packages.
* **Database:** PostgreSQL 18.6 (schema in `src/FreeSpace.Infrastructure/Migrations/0001_initial_schema.sql`, applied automatically at start-up).
* **Front end:** hand-written HTML5, CSS3 and ES modules (no framework, no build step), one font family (Bricolage Grotesque, SIL OFL), warm red-brown palette, usable from phone to desktop.

## Contributors
abdelrahman-tech: عبد الرحمن هاني\
Ziad-amara: زياد محمد أماره\
sherifashour164: شريف عبد اللطيف بسيوني\
abdelhamedm7md:  عبد الحميد محمد عبد الحميد\
Dahoomshaheen: عبد الرحمن عبده شاهين\
Omar55-code:  عمر محمد صبحي عبد الهادي


## Versions, and one honest deviation

| Requested | Built and verified with | Note |
|-----------|------------------------|------|
| .NET 10.0.403 | **.NET SDK 10.0.114** | 10.0.403 could not be downloaded in the build sandbox. `global.json` pins 10.0.100 with `rollForward: latestFeature`, so it resolves to 10.0.403 on a machine that has it. The code uses no feature newer than 10.0.100. |
| PostgreSQL 18.6 | **PostgreSQL 18.6** | Real server, not a mock. |
| Npgsql, xUnit | **in-house PostgreSQL client (`src/FreeSpace.Infrastructure/Postgres`) and `tests/FreeSpace.TestKit`** | The sandbox's network allow-list blocks NuGet. The client speaks the PostgreSQL wire protocol itself (SCRAM-SHA-256, extended protocol with bound parameters, TLS, pooling). TestKit mirrors the xUnit attributes and assertions (`[Fact]`, `[Theory]`, `[InlineData]`, `Assert.*`, `IClassFixture<T>`). |

**Swapping in the standard packages later.** The Application and Web layers see only the repository interfaces (`IUserRepository`, `IRoomRepository`, …).
All PostgreSQL access goes through three small types in `Postgres/`: `PgDataSource.OpenSessionAsync()` → `PgSession` with `QueryAsync`, `ExecuteAsync`,
`RunScriptAsync` and `InTransactionAsync`. Re-implementing those over `NpgsqlDataSource` / `NpgsqlConnection` as a thin adapter (it must return the same `PgResultSet` row shape) leaves the
`Postgres*Repository` classes unchanged; the wire-protocol files (`PgConnection`, `PgWire`, `Scram`, `PgValues`) and their tests can then be deleted. In the test projects, replace the
`FreeSpace.TestKit` project reference with the `xunit` packages: the tests only use `[Fact]`, `[Theory]`, `[InlineData]`, `IClassFixture<T>` and the common `Assert` methods, whose names and argument orders match xUnit. Expect to adjust a few
assertion overloads and the test entry point (TestKit tests run as a console program).

User manual (users, developers, file hierarchy, document locations): `docs/Free-Space-User-Manual.pdf` (rebuild with `python3 tools/build_manual.py`).

## Run it on your own computer (and over Wi-Fi for a demo)

Needs PostgreSQL 18 running locally and the .NET SDK. From the project folder (the one holding `FreeSpace.slnx`):

```powershell
# 1. once: creates the database, a database user, the secret keys, the first administrator, and freespace.local.json
dotnet run --project src/FreeSpace.Web -c Release -- setup        # asks for the PostgreSQL "postgres" password
# 2. every time
dotnet run --project src/FreeSpace.Web -c Release
```

`setup` prints the administrator login once (only when the database has no accounts yet). Lost the password? `dotnet run --project src/FreeSpace.Web -c Release -- reset-admin` sets a new one. The start-up banner then shows the address for this computer and the one for phones
on the same Wi-Fi (for example `https://192.168.1.20:5443`).

* **Why HTTPS?** Phones only allow the browser's crypto features (used to register a phone and sign a check-in) on secure pages. The site makes its own
  certificate (`data/lan-certificate.pfx`), so every phone shows a one-time warning: choose *Advanced → continue*.
* **Phones cannot connect?** Allow the port once (administrator PowerShell): `netsh advfirewall firewall add rule name="Free Space" dir=in action=allow protocol=TCP localport=5443`.
* **QR codes contain the address.** If the computer's address changes (new Wi-Fi, router restart), printed codes stop working. Pin a stable one with
  `FreeSpace__Lan__Address=192.168.137.1` (the address Windows' *Mobile hotspot* always uses; also a reliable demo network) and print the codes after that.
* Extra setup options: `--host`, `--port`, `--superuser`, `--superuser-password` (or the `PGPASSWORD` variable), `--database`, `--role`, `--admin-username`, `--output`, `--force`.
* LAN settings: `FreeSpace:Lan:Enabled` (written by `setup`), `HttpsPort` (5443), `Address`, `CertificatePath`. Environment variables and the command line override `freespace.local.json`.

## Run it on a server


```bash
export FreeSpace__ConnectionString="Host=db.example;Database=freespace;Username=freespace;Password=<secret>"   # TLS is required for non-loopback hosts
export FreeSpace__PublicBaseUrl="https://freespace.college.edu"
export FreeSpace__SessionSigningKey="$(openssl rand -base64 48)"
export FreeSpace__Bootstrap__AdminUsername=admin FreeSpace__Bootstrap__AdminPassword='<long random>'   # creates the first administrator once
export AllowedHosts="freespace.college.edu"                                                          # required in production
dotnet run --project src/FreeSpace.Web -c Release
```

Development (`ASPNETCORE_ENVIRONMENT=Development`) uses `appsettings.Development.json`: any host name accepted, plain-HTTP cookies and a random per-process
signing key. It carries no database or administrator, so run `setup` first (or set them yourself). The sandbox role `freespace_app` is for this repository's tests only.

| Setting (`FreeSpace:…`) | Default | Meaning |
|---|---|---|
| `ConnectionString`, `PublicBaseUrl`, `SessionSigningKey` | required | Database, origin printed into QR codes, base64 HMAC key (≥ 32 bytes) |
| `TimeZoneId` | `Africa/Cairo` | Time zone of the weekly schedule |
| `SessionHours` | 8 | Session lifetime |
| `PasswordIterations` | 600 000 | PBKDF2-HMAC-SHA256 cost |
| `LoginRequestsPerMinute` / `ApiRequestsPerMinute` | 20 / 600 | Per client address |
| `AccountLockoutFailures` | 50 | Failures per username from all addresses before a 5-minute account lock (per-client lock is 5 failures / 15 min) |
| `MaximumLiveStreams`, `LiveStreamRecheckSeconds` | 500, 15 | Live-board connections and how often each re-checks its session |
| `AutoCheckoutIntervalSeconds` | 30 | Sweep that ends sessions after the scheduled slot |
| `SecureCookies` | true | Set false only for plain-HTTP development |
| `TrustForwardedHeaders` | false | Turn on behind a reverse proxy so limits and logs see the real client address |

Security events go to the log category `FreeSpace.Audit`; route it to your log store.

## Tests

PostgreSQL integration tests need a role that may `CREATE DATABASE`. Set `FREESPACE_TEST_DB` (and `FREESPACE_E2E_DB_SERVER` for the browser tests) to a connection string, or
start the sandbox cluster with `bash scripts/start-pg18-sandbox.sh` (port 54318, role `freespace_app` / `freespace-sandbox-pw`: a throw-away credential).

```bash
dotnet build FreeSpace.slnx -c Release
for project in Domain Application Infrastructure Web TestKit; do
  dotnet tests/FreeSpace.$project.Tests/bin/Release/net10.0/FreeSpace.$project.Tests.dll --quiet --tsv test-results/$project.tsv
  python3 tools/check_test_counts.py test-results/$project.tsv          # every tested method has 5–10 cases
done
cd tests/FreeSpace.Web.Client.Tests && npm install && npm test          # client unit tests (Node 22)
node --test --test-concurrency=1 e2e/journey.test.js                    # Chromium, full user journey (needs the Release build of src/FreeSpace.Web)
node --test --test-concurrency=1 e2e/layout.test.js                     # Chromium, 4 viewports, screenshots in test-results/ui
python3 tools/check_diagram_conformance.py /home/claude/class-diagram/domain.puml /home/claude/class-diagram/services.puml
```

Last full run: 3 357 .NET tests, 518 client unit tests, 23 journey steps, 25 layout checks, **all passing** (see `docs/security-review.md`).

`TestKit` flags: `--filter <text>` runs cases whose `Class.Method` contains the text; `--list` lists them; `--tsv <file>` writes results; `--timeout <seconds>`; `--quiet` prints only failures and the summary.

## Findings worth knowing

* **PostgreSQL 18 behaviour:** a violated `ON DELETE RESTRICT` reports SQLSTATE `23001` (`restrict_violation`), while `NO ACTION` still reports `23503`. The data layer maps both to a conflict; the original `schema_test.sql` expects `23503` and shows 2 expected mismatches on PG 18.
* **Migration 0001** was edited before the first release (no deployed database exists), so it differs from `schema.sql` by three deliberate improvements: `uuidv7()` defaults, occupant columns on `v_room_status`, case-insensitive unique room code.
* **Device authentication** replaces MAC addresses: each phone holds a private key, the server stores the public key and verifies a signature over a one-time challenge plus the scanned QR token.
* **UI colour exception:** room status uses sage (free) and brick (occupied) with distinct shapes and text, so the state is never conveyed by colour alone; everything else is in the red-brown range.
* The board shows times in the **browser's** time zone; the schedule uses `FreeSpace:TimeZoneId`.

## Known limitations

See *Known limitations* in `docs/security-review.md` (in-memory throttle and revocation list → single instance; a few non-atomic multi-row operations; no `LISTEN/NOTIFY` consumer; a photographed QR sign plus an approved phone still checks in).
