# Fenrarr

Self-hosted service for Unraid that watches directories and extracts zip and rar archives. Built in phases; see
`README.md` once Phase 4 adds it. Phase 1 (core extraction and a CLI) exists so far.

## Commands
- Build: `dotnet build`
- Test: `dotnet test --project tests/Fenrarr.Tests`
- One archive: `dotnet run --project tools/Fenrarr.Cli -- extract <archive> --output <existing dir>`
  (password in `FENRARR_PASSWORD`)
- Linux behaviour (mounts, links, paths) must also be tested in `mcr.microsoft.com/dotnet/sdk:10.0` as `--user 99:100`

## Architecture
- `src/Fenrarr.Core`: volume grouping, path rules, limits, `IExtractor`. No web, EF or package dependencies.
- `src/Fenrarr.Infrastructure`: `SharpCompressExtractor` unpacks into a directory. `ExtractionRunner` handles staging,
  passwords and moving into place.
- `tools/Fenrarr.Cli`: manual harness. `Fenrarr.Web` (Blazor, hosted services) arrives in Phase 2.
- Pipeline: watcher + rescan -> stability check -> volume grouping -> persisted queue -> scheduler -> extract to staging
  -> move into place -> post-action

## Rules
- Archives are untrusted. Any unsafe entry fails the whole archive. Never create links. Count bytes written; never
  trust header sizes.
- Extract only to `<output>/.fenrarr-staging/<job-id>/`, and move with `AtomicMove`. `File.Move` and `File.Copy` are not
  allowed there because they copy across mounts.
- Never overwrite existing files.
- Post-actions (move, delete) run only when `IntegrityVerified` is true. Encrypted RAR5 is never verified, because
  SharpCompress does not check those checksums.
- Never log passwords or pass on library exception messages. Types that hold passwords are classes, not records.
- Keep SharpCompress off 1.0.0: it is a deprecated mis-publish of old code. Read its advisories before upgrading.
- Tests use temporary directories only. Do not skip or fake a required test. Ask before adding a major dependency.
- Work one phase at a time, commit locally, never push.
