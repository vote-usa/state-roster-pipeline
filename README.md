# state-roster-pipeline

Reusable collector for U.S. state ballot rosters: upcoming elections, candidates,
ballot measures, county elections office directory, and per-county ballots.

Currently implemented:
1. Washington (WA)
2. California (CA)
3. Texas (TX)
4. West Virginia (WV)
5. Maryland (MD)
6. North Carolina (NC)
7. Wyoming (WY)
8. Hawaii (HI)
9. Mississippi (MS)
10. Nebraska (NE)
11. Colorado (CO)
12. Vermont (VT)
13. Virginia (VA)
14. New Mexico (NM)
15. South Carolina (SC)
16. South Dakota (SD)
17. Montana (MT)

The structure is designed so additional states plug in without touching the shared code.
For the full architecture (config-driven surfaces, shared parsing/fetch primitives, the
mapper-class convention) and per-state implementation detail, see
[`configDrivenPipelineInfo.md`](configDrivenPipelineInfo.md). For what's next (remaining
states, fetch-strategy tiering, the field-mapping engine), see
[`configDrivenPipelinePlan.md`](configDrivenPipelinePlan.md).

Published roster snapshots: [vote-usa/state-roster-data](https://github.com/vote-usa/state-roster-data)
(pointer: [`data/input/snapshot.json`](data/input/snapshot.json)).

## Structure

```
state-roster-pipeline/
  src/
    StateBallot.Core/        # models, output DTOs, catalog, discovery, filters/sort,
                             # HttpFetcher, ResultWriter, OcdDivisionId, generic
                             # CSV/XLSX parsers, WebFormsPostback, config loaders
    StateBallot.Core.Tests/  # tests for the shared Core primitives above
    StateBallot.States.{Xx}/ # scrapers, selectors, source config, mapper, collector,
                             # schedule - one project per implemented state
    StateBallot.States.{Xx}.Tests/  # mapper/parsing tests - one project per state
    StateBallot.Cli/         # args + catalog/discovery runner
    StateBallot.Api/         # API for the run console: reads staging, queues and runs jobs
  data/
    input/
      state_catalog.json     # all 50 states + DC (implemented | unimplemented)
      ca/ wa/ …               # source_links.json (URLs + hand-kept ids, seeds the
                              # SourceLinks table), county_fips.json, plus
                              # per-state date_formats.json / selectors.json /
                              # election_type_names.json / candidate_field_map.json
                              # where that state uses them
    output/
      ca/ wa/ …               # generated roster outputs (gitignored)
```

## Usage

```bash
cd state-roster-pipeline/src
dotnet run --project StateBallot.Cli                       # WA, current year
dotnet run --project StateBallot.Cli -- --state TX --dry-run   # fetch + counts, no writes
dotnet run --project StateBallot.Cli -- --year 2028        # back-fill a specific year
dotnet run --project StateBallot.Cli -- --out /tmp/ballots # alternate data root (input/ + output/)
```

### Capture, then normalize

Every run has two stages. **Capture** fetches every source page for the state and year and saves each one to a file before anything parses it, under `data/raw/<xx>/<capture id>/` (or `dry-<utc stamp>/` for a dry run), with a `fetch_log.json` recording method, URL, the role and keys the collector tagged it with, request body hash, status, content type, size, and duration. Failed fetches are logged too, with no payload. The same entries go into the `Captures` and `CaptureFetches` tables. **Normalize** then builds the roster from the saved capture alone and stores it as a pass with one run per election. Each entry in the pass's `SourcesJson` lists the hashes of the payloads it came from.

Each state also has an **extractor** (`XxExtractor`, beside its collector, found by `ExtractorDiscovery`) that reads a saved capture's data payloads (CSV, XLSX, HTML tables, JSON, CA's certified-list PDF) into tables exactly as the source has them, with the source's own headers and untouched cell text, one table per fetch role and worksheet or JSON path. Fetch keys such as the election or type become leading `(key)` columns. This is the input for column mapping. It reads only the capture and changes nothing about normalize. Pages a collector only scrapes for dates or links are not extracted. See `StateBallot.Core/Extraction`.

`--capture-only` stops after the first stage. `--normalize <capture id>` re-runs the second stage on an existing capture and stores a new pass, which is the fast way to test a parser change. The year and the "today" used for upcoming elections come from the capture, so normalizing later gives the same result. `data/raw/` is gitignored. `--keep-raw <n>` keeps the newest n captures per state (default 3, `0` keeps all). The `CaptureFetches` rows are kept after the files are pruned.

```bash
dotnet run --project src/StateBallot.Cli -- --state WV                  # capture 1 to data/raw/wv/1/, then normalize it
dotnet run --project src/StateBallot.Cli -- --state WV --capture-only   # capture only
dotnet run --project src/StateBallot.Cli -- --state WV --normalize 1    # normalize capture 1 again, offline
```

### Backtesting against the Wayback Machine

`--wayback <timestamp>` replays a run against web.archive.org captures instead of
the live sources - useful for testing scraper resilience against past versions of
a state's site. Every fetch is rewritten to
`https://web.archive.org/web/<timestamp>id_/<original-url>` (the `id_` suffix asks
for the raw capture, without Wayback's injected toolbar); Wayback serves the
capture nearest the timestamp (`yyyyMMdd` or `yyyyMMddHHmmss`).

```bash
# Replay CA's November 2024 cycle from captures near Oct 1, 2024
dotnet run --project StateBallot.Cli -- --state CA --year 2024 --wayback 20241001 --dry-run
```

Caveats:

- Works best for HTML/PDF GET sources (CA, and the WA SoS pages). POST APIs
  (TX, WV) and query-string APIs (WA's voters' guide) are rarely captured, and
  Wayback matches query strings exactly - expect gaps or 404 failures there.
- API-backed states usually don't need Wayback at all: VoteWA's election list
  and voters' guide serve past years directly, so `--state WA --year 2024`
  back-fills against the live API (verified back to 2020).
- Check capture coverage first via the CDX API, e.g.
  `https://web.archive.org/cdx/search/cdx?url=<url>&fl=timestamp,statuscode`.
- Pair `--wayback` with `--year` matching the era being replayed, and `--dry-run`
  to avoid overwriting current outputs with historical data.

Requires .NET 8 SDK. Roster outputs under `data/output/<xx>/` are gitignored —
re-run the collector to refresh them. Tracked inputs live under `data/input/`
(`state_catalog.json`, and per-state `source_links.json`, `county_fips.json`, and
whichever of `date_formats.json` / `selectors.json` / `election_type_names.json` /
`candidate_field_map.json` that state's collector loads - see
`configDrivenPipelineInfo.md` for which).

## Docker

The image builds the CLI with the .NET 8 SDK and runs it on the .NET 8 runtime,
so no local SDK is needed. `data/` is bind-mounted, so outputs land on the host
exactly as with a local run. The `collector` service is commented out in `docker-compose.yml` because the run console doesn't need it, so uncomment it first.

```bash
docker compose build
docker compose run --rm collector --help
docker compose run --rm collector --state TX --dry-run
docker compose run --rm collector --state WA --year 2024
```

Everything after `collector` is passed to the CLI unchanged.

The container runs as the image's non-root `app` user. On Linux hosts make
sure `data/` is writable by that uid (1654), or add `user: "${UID}:${GID}"`
to the service.

## Run console

A web view of the staging database: every state's captures, normalizations and per-election runs, with the candidates, measures, county ballots, gaps, sources and logs of each run. The console calls a capture a "retrieve". "Start a run" queues a retrieve, a normalization of an existing retrieve, or both, and the API runs queued jobs one at a time through the same code as the CLI. Runs made from the CLI show up too.

With Docker, one command builds and starts the console, its API and the database:

```bash
docker compose up -d --build web              # then open http://localhost:5173
```

Or run the two halves on the host, which reloads as you edit:

```bash
docker compose up -d --wait mysql
dotnet run --project src/StateBallot.Api      # http://localhost:5080, reads ROSTER_STAGING_CONNECTION
cd ../state-roster-client && npm ci && npm run dev   # http://localhost:5173, see that repo's README
```

Both ways use ports 5080 and 5173, so stop one before starting the other (`docker compose stop web api`).
The database can keep running when you switch. `docker compose down -v` deletes the MySQL volume and all its data.

If something fails:

- **API returns 503, or `/me` returns 500:** check `docker compose logs api` and that MySQL is running.
- **Port 5173 cannot be bound:** check for a port conflict or Docker Desktop/WSL port forwarding.
- **Frontend image does not build:** check that `../state-roster-client` exists.

A state's page also keeps Overview and Roster URLs for the state, or for counties and a city in it. People add, edit, delete and revert them there, and every change is kept as a version (`RegionUrls`, `RegionUrlVersions`). A whole-state roster URL can replace one of the links a retrieve fetches, and retrieves then use it (see "Source links" in `db/README.md`). The National – US States index lists a state's saved URLs, or the links its latest good run fetched when it has none saved in a column. The endpoints are in `src/StateBallot.Api/RegionUrlApi.cs`.

The API applies pending migrations and seeds source links when it starts, the same as `--migrate`, so a fresh database needs no separate step.

The API has no authentication. It listens on localhost only, and the compose services publish their ports to this machine only. Do not expose it.

## Tests

xUnit projects are located beside the code they cover: `StateBallot.Core.Tests`, `StateBallot.Staging.Tests`,
`StateBallot.States.Tx.Tests`, `StateBallot.States.Wv.Tests`. They run offline
against fixtures and never hit the source sites or the database.

```bash
dotnet test state-ballot-roster.sln                                   # everything
dotnet test src/StateBallot.Staging.Tests                             # one project
dotnet test src/StateBallot.Staging.Tests --filter "FullyQualifiedName~RunWriter"   # one class
```

## Published data repo

Published snapshots go to
[vote-usa/state-roster-data](https://github.com/vote-usa/state-roster-data)
(`ca/`, `wa/`, … at the repo root). This repo keeps a pointer at
`data/input/snapshot.json`.

The manual GitHub Action **Publish roster data** collects into that repo and
can push when `push` is checked. Pushing requires the `ROSTER_DATA_TOKEN` repo
secret (a PAT with Contents write on `vote-usa/state-roster-data`).

```bash
# Sync local data/output into ../state-roster-data, commit, update snapshot.json
# (does not push)
./scripts/sync-roster-data.sh

# Or collect straight into the data-repo checkout
dotnet run --project src/StateBallot.Cli -- \
  --state CA --input-root ./data --output-root ../state-roster-data
```

## Adding a test user

You need a test user to use the console, whether you run it locally or with Docker. From the repository root, with .NET 8 SDK installed:

```bash
docker compose up -d --wait mysql
dotnet run --project src/StateBallot.Cli -- --add-user test_username
```

Replace `test_username` with the username you want to create.

## Adding a state

1. Flip the state to `implemented` in [`data/input/state_catalog.json`](data/input/state_catalog.json).
2. Create `StateBallot.States.<Xx>` with a `SourceConfig` (named accessors over the
   state's links, derived from `SourceConfigBase`), a `Selectors` class (CSS
   selectors/regexes), a mapper (`ToElection`/`ToCandidateRow`, pure functions - see
   the mapper-class convention in `configDrivenPipelineInfo.md`), a
   `[StateCode("XX")]` collector derived from `StateCollectorBase<XxSourceConfig>`,
   and an `IPublishSchedule`; reference it from the Cli project (`CollectorDiscovery`
   finds it via reflection - see `StateCollectorBase`'s doc comment for the
   one-line constructor it needs). Add a `[StateCode("XX")]` `XxExtractor : StateExtractor`
   whose `SourceTables` lists each fetch role that holds data and how to read it,
   e.g. `SourceTableSpec.Csv(XxCollector.CandidateListRole)`.
3. Add `data/input/<xx>/source_links.json` with every URL the collector fetches
   (keyed by the fetch role it tags the download with) and a `home` link; then
   `--migrate` to seed it into the database
   (see "Source links" in [`db/README.md`](db/README.md)). Add
   `date_formats.json` (required - `DateFormatConfig.Load` fails loudly if it's
   missing/empty) and `county_fips.json`.
4. If the source is a flat CSV/TSV or XLSX file, use `DelimitedTableParser` /
   `XlsxTableParser` (Core) rather than writing a new parser. If it's
   bot-blocked behind a WebForms postback (not a plain static file), see
   `WebFormsPostback` (Core).
5. Use Core helpers (`ElectionFilters`, `CollectResultSorter`, `SourcesManifest`,
   `RowHelpers`, `ScrapeGuard`, `TextNormalization`, `AddressFormatting`,
   `DateParsing`) - do not copy another state's private methods.
6. Write a `StateBallot.States.<Xx>.Tests` project covering the mapper logic,
   and live-verify the collector against the real source (dry-run + a real
   write, field-by-field) before considering the state done.

Conventions every state collector must follow:

- Target year is a parameter, never hardcoded; use `ElectionFilters` for "upcoming".
- County lists come from data files or the state's site at runtime, not code.
- CSS selectors/regexes centralized in one `Selectors` class; URLs in `source_links.json`,
  read through one config class - never a URL literal in collector code.
- Fail loudly (naming URL + selector) when a page yields zero rows; never write empty
  outputs silently. Data not yet published is recorded in `CollectResult.Gaps`.
- Outputs deterministic via `CollectResultSorter.Sort`.
- Ballotpedia is never a data source (verification only).
- Unknown values are null - never invented.

## Sources by state

Full per-state detail (fetch mechanism, format quirks, what's out of scope) is in
[`configDrivenPipelineInfo.md`](configDrivenPipelineInfo.md#2-implemented-states).
Quick reference:

| State | Data | Source | Format |
| --- | --- | --- | --- |
| WA | Elections + county codes | `voter.votewa.gov/CandidateList.aspx` | HTML |
| WA | Candidates + local measures | `voter.votewa.gov/elections/voterguide.ashx` | JSON |
| WA | Statewide measures | `sos.wa.gov/so/node/12667` | HTML → PDF |
| WA | County elections offices | `sos.wa.gov/.../county-elections-offices` | HTML |
| CA | Statewide + special elections | `sos.ca.gov/elections/upcoming-elections` | HTML |
| CA | Candidates | `elections.cdn.sos.ca.gov/.../cert-list-candidates.pdf` | PDF |
| CA | Statewide measures | `sos.ca.gov/elections/ballot-measures/qualified-ballot-measures` | HTML → PDF |
| CA | County-administered elections + offices | `sos.ca.gov/elections/...` | HTML |
| TX | Elections | `goelect.txelections.civixapps.com` `getElectionsByYear` | JSON |
| TX | Candidates | `goelect.txelections.civixapps.com` `findQualifiedCandidates` | JSON (POST) |
| WV | Candidates (elections derived) | `candidates.wvsos.gov/candidate-web-api/candidates` | JSON (POST, paginated) |
| MD | Candidates (primary + general) | `elections.maryland.gov/elections/{year}/...` | CSV |
| MD | Election dates | `elections.maryland.gov/elections/{year}/index.html` | HTML |
| NC | Candidates + county ballots | `s3.amazonaws.com/dl.ncsbe.gov/Elections/{year}/...` | CSV |
| WY | Candidates (primary + general) | `.../2026_WY_{Primary,General}_Election_Candidates.csv` | CSV |
| WY | Election dates | Elections info page's embedded JSON-LD | HTML (JSON-LD) |
| HI | Candidates (single export) | `olvr.hawaii.gov/Controls/CandidateFiling.aspx`, "Export to CSV" | CSV (via WebForms POST) |
| HI | Election dates | `elections.hawaii.gov` home-page text widget | HTML |
| MS | Candidates (single export, elections derived) | `sos.ms.gov/content/CandidateQualifying/default.aspx`, "Download CSV" | CSV (via WebForms POST) |
| NE | Candidates + judicial retention (elections derived) | `sos.nebraska.gov/.../Statewide_Candidate_Filing_List.xlsx` | XLSX |
| NE | Election dates | `sos.nebraska.gov/elections` page text | HTML |
| CO | Candidates (primary + general) | `sos.state.co.us/.../{year}{Primary,General}CandidateList{Official,Unofficial}.xlsx` | XLSX |
| CO | Election dates | `sos.state.co.us/.../{year}ElectionCalendar.pdf` | HTML → PDF |
| VT | Candidates (primary + general) | `outside.vermont.gov/.../{year}_{statewide_primary,general_election}_qualified_candidates.xlsx` | XLSX |
| VT | Election dates | `sos.vermont.gov/elections/election-info-resources/candidates` page text | HTML |
| VA | Candidates (general only) | `elections.virginia.gov/casting-a-ballot/candidate-list/` → linked `.xlsx` | HTML → XLSX |
| VA | Election dates | Candidate list page's own `<title>` | HTML |
| NM | Candidates + judicial retention (general only) | `candidateportal.servis.sos.state.nm.us/CandidateList.aspx?eid=…` "Excel (xls)" export button | HTML table (mislabeled `.xls`) |
| NM | Election dates | `sos.nm.gov/voting-and-elections/view-all-elections/` page text | HTML |
| SC | Candidates (primary + general) | `vrems.scvotes.sc.gov/Candidate/CandidateSearch/` (POST `ElectionId`) | HTML table |
| SC | Elections + dates | `vrems.scvotes.sc.gov/Candidate/GetElections?electionType=General&year=…` | JSON |
| SD | Candidates (primary + general) | `vip.sdsos.gov/candidatelist.aspx?eid=…`, "Export to CSV" RadGrid button | CSV |
| SD | Election dates | `sdsos.gov/.../*-candidate-calendar.aspx` page text | HTML |
| MT | Candidates + elections + dates (primary + general) | `candidatefiling.mt.gov/candidatefiling/CandidateList.aspx?e=…`, "Export to CSV" RadGrid button | CSV |

Notable per-state quirks (see `configDrivenPipelineInfo.md` for the rest):

- **TX** is Cloudflare-fronted and needs browser-like headers
  (`TxSourceConfig.ExtraHeaders`); no county/district attribution; `party` is
  the raw single-letter code, not expanded.
- **WV** has no election-catalog endpoint - elections are derived by grouping
  candidates on their own `electionId`.
- **CA** reconciles two separate election sources and is the one state whose
  mapper logic is *not* centralized into one file (see the mapper-class
  convention exception, documented on `CaSelectors`).
- **HI** and **MS** are fetched via a simulated WebForms form-POST rather
  than a plain GET against a static file (see `WebFormsPostback`, Core).
- **MS** sits behind a bot rule that blocks realistic browser User-Agent
  strings (the opposite of TX's Cloudflare check, which blocks the *absence*
  of one) - `MsSourceConfig.ExtraHeaders` overrides the UA to a curl-like
  string instead.
- **NE** is the first state read from a second worksheet in the same
  workbook (`XlsxTableParser`'s `sheetIndex` parameter) - judicial retention
  questions live on sheet 1 and map to `StatewideProposedMeasures`, not
  `CandidateRow`.
- **CO**'s two candidate-list pages/XLSX files are never year-parameterized -
  they always reflect whatever the current cycle is - so the collector
  cross-checks each page's own "20NN Primary/General Election ... Candidate
  List" heading against the requested year before trusting its data;
  back-filling a past year isn't supported by this source. Both XLSX files
  also end with a literal "End of Data" sentinel footer row, filtered out by
  requiring a non-blank Office. v1 scope is candidates only (name/office/
  district/party) - no filing date, address, or contact info at all.
- **VT**'s two candidate XLSX files *are* year-templated and stable
  back to at least 2024, unlike CO's - but the election-dates page they're
  linked from is evergreen (current-cycle-only text), so only the current
  cycle's dates are available even when a past year's candidate roster is.
  VT's legislative districts are compound county-abbreviation + number codes
  ("ADD 1", "CHI CT 1", "BEN RUT") kept verbatim rather than digit-extracted -
  see `OcdDivisionId.HasDistrict` in Core, tightened here to require the
  *whole* value be numeric rather than merely contain a digit, since
  digit-extracting these would have silently merged every county's own
  district "1" onto the same wrong `sldu`/`sldl` id.
- **VA**'s candidate-list page/XLSX are discovered by scraping an evergreen
  index (no year-templatable URL exists anywhere in this source, and
  filenames carry ad hoc revision-date suffixes); v1 scope is the general
  election only - a primary, when VA runs one, is split into separate
  per-party/per-scope files with no consistent naming, unlike the single
  general "All Offices" list. The export repeats every federal/statewide race
  once per Virginia locality (~133 of them); `VaCandidateMapper` collapses
  that back to one row per candidacy, joining genuinely multi-locality local
  races (e.g. a town straddling two counties) with `"; "` per the county-list
  convention above. Also surfaced a real regression in `OcdDivisionId`: VA's
  federal "Member, House of Representatives" has no "US"/"United States"
  qualifier at all, so an earlier CO-motivated loosening of the state-house
  matcher was wrongly claiming it - `IsUsHouse`/`IsStateHouse` now key off an
  explicit `"state house of representatives"` qualifier instead.
- **NM**'s ASP.NET candidate portal exposes no discoverable index of its own
  election ids (no dropdown, no sibling links) and no live source for a
  *past* election's date once it's passed (the SOS site removes per-election
  date/results pages once they're no longer current) - so v1 scope is the
  general election only, with its id hand-maintained as the `election-id`
  source parameter (`data/input/nm/source_links.json`, editable in the
  `SourceParameters` table) rather than derived from the year. The
  export's own CSV option has a real data-quality bug (unescaped commas in
  some fields shift every later column on that row, ~13% of rows) fixed by
  exporting "Excel (xls)" instead - actually a plain HTML `<table>` wearing a
  misleading extension (a common Telerik RadGrid trick), read via a new
  `HtmlTableParser` (Core) rather than a real spreadsheet library. Judicial
  retention rows map to `StatewideProposedMeasures` like NE's, not
  `CandidateRow` (no opponent, no party).
- **SC** is the simplest state onboarded since the earliest ones: one JSON
  call (`Candidate/GetElections`) gives both the primary's and general's own
  id *and* real date directly, no separate date source needed at all - and
  the candidate search itself needs no session/cookie/antiforgery-token
  setup despite looking, from a browser, like a stateful multi-step flow.
  Also a second confirmed case of the same lesson NM's own onboarding
  taught: the research CSV listed SC's source as split by party (two rows,
  Democratic/Republican, same URL) but the real API returns both parties
  together in one unified response - not a mandatory per-party split like
  AL/MA's real separate files. Oregon, checked in the same session, is the
  opposite lesson: its shell search page loads fine, but its actual data
  endpoints return a real, well-defended block page disguised as a normal
  `200` - the earlier "OR is open" call (status + byte count only) was
  wrong; see `configDrivenPipelinePlan.md`'s "Confirmed blocked" table.
- **SD**'s "Export to CSV" button on its Telerik RadGrid is `type="button"`
  wired to a client-side-only `__doPostBack(...)`, not a genuine
  `type="submit"` the existing `WebFormsPostback.ClickButtonAsync` could
  replay - `WebFormsPostback.TriggerPostbackAsync` (Core) was added for this,
  setting `__EVENTTARGET`/`__EVENTARGUMENT` directly rather than a named
  button field. Both election ids are hand-maintained
  (`election-id` source parameters, same reason and mechanism as NM's) -
  VIP has no discoverable index of its own elections either - but unlike NM,
  both the primary's and general's real dates stay live and scrapable from
  the election-calendar page even after the primary has passed, so v1 scope
  covers both elections here, not just the general. The single "District/
  County" column is heavily overloaded and inconsistently formatted even
  within one office (`"Aurora-1"` vs `"Deuel - District 1"` vs `"Lyman -
  District 3-4-5"`, all County Commissioner) - `SdCandidateMapper` splits
  the two clean, single-number shapes and deliberately leaves the compound
  multi-district case (`"3-4-5"`) unsplit rather than guessing.
- **MT** is the third state (after NM, SD) on the same underlying Telerik
  RadGrid platform, but the first needing no hand-maintained election id at
  all: the bare candidate-list URL redirects to whatever's current, and
  *that* page's own election dropdown lists every election - id, name, and
  real date all in one option's text - so a single fetch discovers
  everything. No county-level offices exist in this export at all (filed
  with county clerks, not the SOS). Office/district splitting needed a
  per-`District Type` dispatch rather than one regex: the district number
  lives in a different place depending on race type - absent from the Race
  text entirely for US House (both districts share the bare "UNITED STATES
  REPRESENTATIVE", the number only in a separate column), a "#N" seat suffix
  for Supreme Court Justice, and a "DISTRICT N, DEPT M" suffix worth keeping
  whole for District Court Judge (more than one judge can share a numbered
  judicial district).

## Outputs (`data/output/<state>/`) and inputs (`data/input/`)

Roster outputs (gitignored): `elections.json|csv`, `candidates.json|csv`,
`measures.json|csv`, `county_directory.json`, `county_ballots.json|csv`, and
`sources.json` (the URLs the run used + format per data group, payload hashes, known
gaps, and a machine-readable `next_run` recommendation; the pass's `SourcesJson`
column holds the same).

Tracked inputs: `data/input/state_catalog.json`, and per state `source_links.json`
(every URL the collector fetches, its home link, and hand-maintained
parameters such as election ids - the seed for the `SourceLinks` table) and
`county_fips.json` - plus, for states that use them, `date_formats.json`,
`selectors.json`, `election_type_names.json`, and `candidate_field_map.json` (see
`configDrivenPipelineInfo.md` for what each does and its fail-loud/permissive policy).

`candidates.*` carries a canonical set of fields across every state (see
`StateBallot.Core/Models.cs`'s `CandidateRow`): `source_candidate_id`, `filing_date`,
`email`, `phone`, `campaign_phone`, `website`, `occupation`, mailing/residential
address fields, and `status` (raw source text, e.g. `"Withdrawn - 02/19/2026"` -
not normalized into a closed set, since the vocabulary varies per state) -
populated where a state's source publishes them, null otherwise.

Notes on semantics:

- `county` is null for statewide/federal/legislative/judicial rows; local races that
  span counties list all counties joined with `"; "`.
- `ocd_division_id` is an [Open Civic Data](https://github.com/opencivicdata/ocd-division-ids)
  division identifier derived from state/office/district/county/jurisdiction (e.g.
  `ocd-division/country:us/state:ca/cd:14`). Null when the row's jurisdiction cannot
  be mapped confidently (underspecified local elections).
- `incumbent` is null where the source does not publish incumbency (VoteWA does not).
- `party` reflects each state's own source vocabulary as-published (e.g. WA's full
  "Democratic Party"/"No Party Preference" strings, TX's raw single-letter code);
  judicial and most local offices are nonpartisan (null).
- Statewide proposed measures have a null `election_date` until certified to a ballot.