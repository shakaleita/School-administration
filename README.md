# School Administration


![School Administration — documented workflow diagram](docs/portfolio-cover.svg)


[العربية](README.ar.md) · English edition

<!-- DS9-discovery -->
**School management system in C# and .NET — source code, local demo and automated tests.**

School attendance tracking, revision-controlled corrections and attendance history using synthetic student identifiers. Includes a browser workspace, terminal mode and guided engineering tour. A focused learning and portfolio project, not a production management system.
<!-- /DS9-discovery -->

<!-- DS9-tour-intro -->
**Correct attendance records without silently erasing their history.**

Record fictional attendance, apply a revision and reject a stale correction. Verify that the correction history remains consistent.

[Download source ZIP](https://github.com/shakaleita/School-administration/archive/refs/heads/main.zip) · [Quick start](#quick-start) · [Live CI evidence](https://github.com/shakaleita/School-administration/actions)

## See the engineering before installing a database

With the .NET 10 SDK installed, run this from the extracted or cloned repository:

```bash
dotnet run --file app/DS9.cs -- --tour
```

The guided tour runs real domain logic in a fresh, in-memory synthetic scenario: successful operations, a deliberately rejected operation and a verified final query. It opens no local journal. To see the same tour in the browser, launch with `--web` and choose **Try the guided engineering tour** before unlocking the workspace.

If this project is useful, star it or share a reproducible improvement suggestion. Explore [the full DS9 portfolio](https://github.com/shakaleita) for related systems.
<!-- /DS9-tour-intro -->


**Digital Solution 9 / .NET 10 Local Workspace**

[DS9](https://digitalsolution9.com/) · [Engineering portfolio](https://digitalsolution9.com/portfolio/dotnet-engineering/) · [Build and security checks](https://github.com/shakaleita/School-administration/actions)

![Domain checks](https://github.com/shakaleita/School-administration/actions/workflows/domain-checks.yml/badge.svg) ![Local application checks](https://github.com/shakaleita/School-administration/actions/workflows/local-app.yml/badge.svg)

## Overview

An independently implemented C# local application for a focused school administration workflow. Includes a responsive browser workspace, a terminal interface, explicit business-rule validation, an operation journal and automated regression checks. It runs without an external database or third-party NuGet packages.

**Release scope:** a single-user, synthetic-data demonstration, not a complete migration of the archived application or a production service.

## Quick start

Install the [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0) and Git. From PowerShell or a terminal:

```bash
git clone https://github.com/shakaleita/School-administration.git
cd School-administration
dotnet run --file app/DS9.cs -- --web
```

Open the **127.0.0.1** address printed in the terminal, copy the temporary access key into the browser login form, and use the operation cards. The key changes each launch. Keep the terminal open; Ctrl+C stops the server. If a stale form is rejected, return to the root page and unlock again.

For a terminal-only session:

```bash
dotnet run --file app/DS9.cs
```

Type `help`, then enter one command at a time. Type `exit` to quit.

## Example workflow

Start with a fresh local workspace and use synthetic identifiers only. Dates are ISO format; timestamps are UTC; amounts use a decimal point.

```text
record|S1|2027-01-01|Absent
correct|S1|2027-01-01|1|Excused|Demo correction
history
```

Expected query result: **1 corrections**.

### Supported operations

- `record|student|date|status`
- `correct|student|date|revision|status|reason`
- `history`


## Recovery lab — export and verify before you need a backup

Stop the browser or terminal session, then export a new recovery copy to an existing directory outside the application workspace:

```powershell
dotnet run --file app/DS9.cs -- --backup recovery-copy.json
dotnet run --file app/DS9.cs -- --verify-backup recovery-copy.json
```

The export uses exclusive creation, a domain-specific schema and SHA-256 over the operations. Verification checks the checksum and replays the operations in an isolated domain session without opening or changing the live journal. It rejects corrupt checksums, mismatched application domains and existing export destinations. This is a plaintext synthetic-data recovery copy, not encrypted storage, a signed audit or an automated restore. Keep it private. Use a trusted destination outside the workspace and do not put any real personal data in the application. The application self-test includes the recovery regression checks.

## Storage and recovery

The application writes to the operating system's LocalApplicationData directory, under `DigitalSolution9/school-administration/journal-v1.json`. The exact directory is shown on startup. A process-exclusive file lock prevents simultaneous application sessions. Valid mutations are recorded before success is reported; the journal is replayed on launch. Local storage is bounded to 2,000 operations and 2 MB.

Stop the application before copying the journal to a private backup directory or restoring a backup. The journal is plaintext, not a database, not cryptographically tamper-evident, and not guaranteed to survive every power-loss scenario. Use a private OS account and a trusted local filesystem. Do not enter, upload, share or commit real records. No automatic backup rotation is provided.

## Verify

```bash
dotnet run --project tests/DS9.Domain.Checks/DS9.Domain.Checks.csproj
dotnet run --file app/DS9.cs -- --self-test
dotnet run --file app/DS9.cs -- --web-self-test
```

The workflows run domain checks and local application checks on Windows/Linux, including restart replay, rejected mutation, temporary access keys, host/origin restrictions and stale-form rejection. Refer to Actions for the actual result of the selected commit.

## Security boundaries

- Browser service binds to IPv4 loopback on an OS-assigned port; no external listener is intended. Never expose it via a proxy, port forwarding or public hosting.
- A random per-run access key is required before reading workspace operations or applying commands. Requests enforce loopback, exact host/port and origin restrictions; stale forms are rejected.
- Responses use no-store, framing restrictions and a restrictive content security policy. Dynamic text is HTML-encoded. Inputs and storage size are bounded.
- OS user isolation only; this is not multi-user identity, role-based authorization or an encrypted medical/financial/biometric records system.
- No production, clinical, regulatory, payment-gateway or biometric-device claims. Report suspected vulnerabilities privately through DS9; do not publish credentials or personal records in issues.

## Repository layout

| Path | Purpose |
| --- | --- |
| `app/DS9.cs` | Local browser and terminal application |
| `src/DS9.Domain/` | Domain invariants |
| `tests/DS9.Domain.Checks/` | Domain regression executable |
| `docs/ENGINEERING.md` | Original domain-layer decisions |
| `.github/workflows/` | Automated verification |

The original archived source remains separate pending redistribution-rights, dependency and security review. This new implementation does not claim authorship of the original archive or include its data, binaries or assets.
