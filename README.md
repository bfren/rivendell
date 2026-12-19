# Rivendell

A small, self-hosted web interface for managing authoritative DNS zones on a hidden-primary BIND server,
published to external secondary providers. See [docs/design.md](docs/design.md).

## Layout

| Project | Role |
|---|---|
| `Rivendell.Domain` | Pure: types, parsing, validation, rendering, serials |
| `Rivendell.Bind` | Effects: zone files, `named-checkzone`, `rndc`, `dig` |
| `Rivendell.Data` | Effects: SQLite |
| `Rivendell.App` | Host-agnostic handlers, view models, composition (Pure.DI) |
| `Rivendell.Web` | ASP.NET adapter: route table, parsing, `Result` → response, RazorSlices views |

## AOT check

Requires the .NET 11 SDK, Docker and PowerShell 7.

```pwsh
./scripts/aot-check.ps1
```

## Vendored front-end files

Not committed yet. Place pinned copies in `src/Rivendell.Web/wwwroot/lib/`:

- `tabler/tabler.min.css` (and `tabler.min.js` if needed)
- `htmx/htmx.min.js` (htmx 4)
- `bootstrap-icons/bootstrap-icons.svg`
