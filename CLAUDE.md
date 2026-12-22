# Rivendell — notes for Claude Code

Rivendell is a FreeDNS-style web UI for a home BIND hidden primary that signs zones and publishes them,
through a packet-forwarding relay on a remote machine, to external secondaries (Hetzner and a second one).
**`docs/design.md` is the source of truth** — read it before changing anything structural, and keep it
up to date when a decision changes.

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
- **Layering (design §4.11):**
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

- **Never commit.** Ben signs his commits himself. Stage changes in sensible batches and propose a commit
  message (use the bfren/dotnet `commit` skill if it's available).
- Verify empirically — build, run, test — rather than trusting documentation. When a design assumption is
  confirmed or disproved, update `docs/design.md` (especially the §12 checklist).
- Tests: xUnit v3 (+ NSubstitute where a substitute genuinely helps); always pass
  `TestContext.Current.CancellationToken`. Domain code is tested without mocks.
- Docker Compose files use list syntax for `environment` (`- KEY=VAL`).
- UK English in docs, comments and UI text.

## Commands

```pwsh
dotnet build Rivendell.slnx
dotnet test --solution Rivendell.slnx
./scripts/aot-check.ps1                         # tests + Alpine Native AOT build + smoke test (linux/amd64)
./scripts/aot-check.ps1 -Platform linux/arm64   # run on an arm64 machine; emulated AOT builds are unreliable
./scripts/deploy-check.ps1                      # both ends of the tunnel from deploy/, with a pretend provider
```
