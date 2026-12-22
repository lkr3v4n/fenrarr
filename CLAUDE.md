# Fenrarr

Self-hosted service for Unraid that watches directories and extracts zip and rar archives. Built in phases; see
`README.md` once Phase 4 adds it. Phases 1 (core extraction, CLI) and 2 (the service, without a UI) exist so far.

## Commands
- Build: `dotnet build`
- Test: `dotnet test --project tests/Fenrarr.Tests`
- One archive: `dotnet run --project tools/Fenrarr.Cli -- extract <archive> --output <existing dir>`
  (password in `FENRARR_PASSWORD`)
- Run the service: `dotnet run --project src/Fenrarr.Web` with `Fenrarr__ConfigPath`, `Fenrarr__DataPath` and
  `Fenrarr__Folders__0__Path` set to temporary directories. Folders and `Fenrarr__Settings__*` are read only into an
  empty database.
- New migration: `dotnet tool restore`, then
  `dotnet ef migrations add <Name> -p src/Fenrarr.Infrastructure -s src/Fenrarr.Web -o Data/Migrations`
- Linux behaviour (mounts, links, paths) must also be tested in `mcr.microsoft.com/dotnet/sdk:10.0` as `--user 99:100`

## Architecture
- `src/Fenrarr.Core`: volume grouping, path, folder and limit rules, job states. No web, EF or package dependencies.
- `src/Fenrarr.Infrastructure`: everything that touches disk or database.
  - `SharpCompressExtractor` unpacks into a directory. `ExtractionRunner` handles staging, passwords, nesting and
    planning and making the final moves.
  - `Jobs/JobScanner` compares the disk with the database up to Queued. `JobScheduler` claims jobs. `JobProcessor` runs
    one to its end. `JobRecovery` repairs interrupted jobs at startup.
- `src/Fenrarr.Web`: composition root and thin background loops over the classes above. UI arrives in Phase 3.
- `tools/Fenrarr.Cli`: manual harness for one archive.
- Pipeline: watcher + rescan -> stability check -> volume grouping -> persisted queue -> scheduler -> extract to staging
  -> move into place -> post-action

## Rules
- Archives are untrusted. Any unsafe entry fails the whole archive. Never create links. Count bytes written; never
  trust header sizes.
- Extract only to `<output>/.fenrarr-staging/<job-id>/`, and move with `AtomicMove`. `File.Move` and `File.Copy` are not
  allowed there because they copy across mounts.
- Change the database only through `JobStore.ChangeAsync`, with no file access inside it. Change job states only with
  `Job.ChangeState`.
- Save the intended moves (`Placements`) before making them, and results that are archives (`ProducedArchives`) too, or
  the scanner will extract them again.
- File events are only a hint. Everything must work with `UseWatcher` off.
- Never overwrite existing files.
- Post-actions (move, delete) run only when `IntegrityVerified` is true and the job has no warnings. Encrypted RAR5 is never verified, because
  SharpCompress does not check those checksums.
- Never log passwords or pass on library exception messages. Types that hold passwords are classes, not records.
- Keep SharpCompress off 1.0.0: it is a deprecated mis-publish of old code. Read its advisories before upgrading.
- Tests use temporary directories only. Do not skip or fake a required test. Ask before adding a major dependency.
- Work one phase at a time, commit locally, never push.
