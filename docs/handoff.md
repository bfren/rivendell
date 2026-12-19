# Handoff: first Claude Code session

*Written 19 December 2026, at the end of the design conversation. Delete this file once its tasks are done.*

## Where things stand

- `docs/design.md` (draft 3) is settled for v1. Stack: .NET 11 Native AOT, ASP.NET Core minimal APIs
  (`CreateSlimBuilder`), RazorSlices, htmx 4, Tabler, Microsoft.Data.Sqlite, Pure.DI, Wrap. Merlin and Sassy are v2.
- The solution skeleton exists but **has never been compiled** — it was written without access to NuGet or a .NET SDK.
  Package versions in `Directory.Packages.props` were checked against nuget.org on 19 December 2026.
- Infrastructure (galadriel relay, WireGuard, home BIND — design §10 "Phase 0") is separate work Ben does by hand;
  it is not part of this session.

## Tasks

1. **Make it build.** `dotnet build Rivendell.slnx` with zero warnings. The parts most likely to need fixing:
   - Wrap 2.0.0: `switch` expressions with only `Ok<T>` / `Failure` arms assume the union is seen as exhaustive;
     `R.Fail(string)` converting implicitly to `Result<T>` (including in a conditional with a `T` branch).
   - Pure.DI: `DI.Setup(nameof(Composition)).Arg<Settings>("settings")…To((Settings settings) => …)` syntax and the
     generated constructor / `StatusDeps` root property.
   - RazorSlices: generated proxy names (`Rivendell.Web.Slices.Status` etc.), `@implements IUsesLayout<MainLayout>`,
     `RazorLayoutSlice`.
   - `SQLitePCL.Batteries_V2.Init()` being reachable transitively through Microsoft.Data.Sqlite.
   Keep the design rules in `CLAUDE.md` while fixing — e.g. don't solve an AOT warning by switching to reflection.
2. **Make the tests pass.** `dotnet test Rivendell.slnx`.
3. **Make the AOT check pass.** `./scripts/aot-check.ps1` on linux/amd64. If the `sdk:11.0-alpine` /
   `runtime-deps:11.0-alpine` tags or Alpine package names differ, fix the Dockerfile. The check must prove: no AOT
   warnings, `aot=yes`, SQLite native library loads, `dig` runs, the status page renders with its layout, invalid
   input returns 400.
4. **Vendor the front-end files** (pinned; record the versions in the README): Tabler CSS, htmx 4, Bootstrap Icons
   sprite. Confirm the status page is styled.
5. **Update the design doc** with what was learned: tick the "AOT spike" item in §12, and note anything that changed
   (e.g. a package swap) in the relevant section.
6. **Stop and report** to Ben: what changed and why, anything that needed a workaround, and the staged commit batches
   with proposed messages.

## After this session (for reference, not now)

Next is v1 app work (design §10): the domain model and pure functions in §4.4, validation (§4.6) and zone rendering
(§4.7), with round-trip and golden-file tests — before any UI beyond the status page.
