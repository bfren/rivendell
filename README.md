# Rivendell

A small, self-hosted web interface for managing authoritative DNS zones on a hidden-primary BIND server,
published to external secondary providers. See [docs/design.md](docs/design.md).

## Layout

| Project | Role |
|---|---|
| `Rivendell.Domain` | Pure: types, parsing, validation, rendering, serials |
| `Rivendell.Bind` | Effects: zone files, `named-checkzone`, `named-checkconf`, `rndc`, `dig` |
| `Rivendell.Data` | Effects: SQLite |
| `Rivendell.App` | Host-agnostic handlers, view models, the background publisher, composition (Pure.DI) |
| `Rivendell.Web` | ASP.NET adapter: route table, parsing, `Result` → response, RazorSlices views |

## Build and test

Requires the .NET 11 SDK. Open `rivendell.code-workspace` in VS Code, or `Rivendell.slnx` in Visual Studio.

```pwsh
dotnet build Rivendell.slnx
dotnet test --solution Rivendell.slnx
```

`Tests.Rivendell.Bind` runs real BIND in a container. Without Docker those tests are skipped, except in CI, where they
fail. On Windows without Docker Desktop, they use the Docker engine in the default WSL distribution.

## AOT check

Requires the .NET 11 SDK, Docker and PowerShell 7. On Windows without Docker Desktop, the script uses the Docker
engine in the default WSL distribution.

```pwsh
./scripts/aot-check.ps1
```

## Vendored front-end files

Pinned copies in `src/Rivendell.Web/wwwroot/lib/`, unmodified from the npm packages:

| File | npm package | Version | Licence |
|---|---|---|---|
| `tabler/tabler.min.css` | `@tabler/core` | 1.8.4 | MIT |
| `htmx/htmx.min.js` | `htmx.org` | 4.0.2 | 0BSD |
| `bootstrap-icons/bootstrap-icons.svg` | `bootstrap-icons` | 1.13.2 | MIT |

htmx 4 is on npm's `next` tag; `latest` is still htmx 2.
