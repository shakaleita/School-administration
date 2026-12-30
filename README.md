# School Administration

**Digital Solution 9 | .NET Engineering Lab**

[DS9 website](https://digitalsolution9.com/) · [Engineering portfolio](https://github.com/shakaleita)

## Attendance register with explicit corrections

Independent C# domain-core modernization example. The archived C# application remains separate pending security, dependency and redistribution review. This is a focused engineering module, not a complete application.

| Component | Purpose |
| --- | --- |
| `src/DS9.Domain` | Explicit domain invariants and validation |
| `tests/DS9.Domain.Checks` | Executable positive and negative regression checks |
| `docs/ENGINEERING.md` | Design boundaries and migration plan |

## Build and verify

Requires .NET 10 SDK. No database, secrets or third-party NuGet dependencies.

```bash
dotnet run --configuration Release --project tests/DS9.Domain.Checks/DS9.Domain.Checks.csproj
```

GitHub Actions runs the same executable on pushes and pull requests. See the Actions tab for actual results. Synthetic data only; no production-readiness claims.
