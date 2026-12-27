# Rivendell — notes for Claude Code

Rivendell is a FreeDNS-style web UI for a home BIND hidden primary that signs zones and publishes them,
through a packet-forwarding relay on a remote machine, to external secondaries (Hetzner and a second one).
The code is the source of truth. `docs/design.md` has only what no single file can say: read it before changing
anything structural, and keep it that short. A reason goes beside the code, and a plan in an issue.

## Shared rules

The shared bfren .NET rules come from the `dotnet` plugin in [bfren/dotnet](https://github.com/bfren/dotnet), turned on in
`.claude/settings.json`. This file adds only what is specific to Rivendell.

## Non-negotiables

- **Native AOT from day one.** Any trim/AOT warning (IL2xxx/IL3xxx) is a bug: fix it, never suppress it without
  asking Ben. In practice:
  - no reflection-based APIs; no ASP.NET model binding or endpoints — routes are Merlin handlers in the route table
    (`Routes`), which read typed values from the request (`req.Route<long>("zone")`);
  - no configuration binding to objects (read keys with the indexer);
  - JSON only with a source-generated `JsonSerializerContext`;
  - no Dapper or EF — Microsoft.Data.Sqlite with hand-written mapping functions.
- **Layering:**
  - `Rivendell.Domain` is pure: no IO, no clock, no randomness (pass them in).
  - `Rivendell.App` references no Merlin or ASP.NET types. Handlers are plain functions:
    typed request + dependencies → `Task<Result<TViewModel>>`. Dependencies are records of functions.
  - `Rivendell.Web` is the only project that knows about Merlin and ASP.NET: route table, `Respond` (Result → reply),
    views.
  - Merlin templates (`.plume`) are logic-free: they render a fully prepared view model.
- **Functional style** throughout: small composable functions, Wrap `Result`/`Maybe` (`using Wrap;`,
  `using Wrap.Extensions;`), immutable records. Avoid classes with behaviour unless there's a reason.
- **Front end:** Tabler + htmx 4 + Bootstrap Icons, vendored and pinned under `src/Rivendell.Web/wwwroot/lib/`
  — never a CDN.
- **Packages** are centrally managed in `Directory.Packages.props`, with pinned versions.

## Working conventions

- **Never commit, except in the `task-to-pr` and `prep-release` skills**, which make signed commits as they say.
  Otherwise Ben signs his commits himself: stage changes in sensible batches and propose a commit message (use the
  bfren/dotnet `commit` skill if it's available).
- Verify empirically — build, run, test — rather than trusting documentation. When an assumption is
  confirmed or disproved, record it in its issue, or beside the code that relies on it.
- Tests: xUnit v3 (+ NSubstitute where a substitute genuinely helps); always pass
  `TestContext.Current.CancellationToken`. Domain code is tested without mocks.
- Docker Compose files use list syntax for `environment` (`- KEY=VAL`).
- UK English in docs, comments and UI text.

## Commands

```pwsh
dotnet build Rivendell.slnx
dotnet test --solution Rivendell.slnx
./scripts/run.ps1                               # the app at http://127.0.0.1:8099, in a container with BIND's tools
./scripts/aot-check.ps1                         # tests + Alpine Native AOT build + smoke test (linux/amd64)
./scripts/aot-check.ps1 -Platform linux/arm64   # run on an arm64 machine; emulated AOT builds are unreliable
./scripts/setup-check.ps1                       # the setup image and ./rv, with a pretend Docker; takes seconds
./scripts/deploy-check.ps1                      # both ends of the tunnel from deploy/, with a pretend provider
```

To look at a page without Docker, run the app from the build, with its data in a scratch folder. Saving a zone needs
`run.ps1`, because Windows has no BIND tools.

```bash
# in the background; $S is the scratchpad, as C:/…
cd src/Rivendell.Web && ASPNETCORE_ENVIRONMENT=Development Rivendell__DevUser=ben Rivendell__Relay=http://127.0.0.1:1 \
  Rivendell__Database="$S/dev.db" Rivendell__BindDirectory="$S/bind" \
  dotnet run --no-build --no-launch-profile --urls http://127.0.0.1:8123
# then a screenshot
"/c/Program Files (x86)/Microsoft/Edge/Application/msedge.exe" --headless --user-data-dir="$S/edge" \
  --window-size=1200,800 --screenshot="$S/page.png" http://127.0.0.1:8123/
```
