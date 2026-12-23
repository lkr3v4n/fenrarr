# Fenrarr

Self-hosted service for Unraid that watches directories and extracts zip and rar archives. `README.md`
is for users; this file is for development.

## Commands
- Build: `dotnet build`
- Test: `dotnet test --project tests/Fenrarr.Tests`
- One archive: `dotnet run --project tools/Fenrarr.Cli -- extract <archive> --output <existing dir>`
  (password in `FENRARR_PASSWORD`)
- Run the service: `dotnet run --project src/Fenrarr.Web` with `Fenrarr__ConfigPath`, `Fenrarr__DataPath` and
  `Fenrarr__Folders__0__Path` set to temporary directories. Folders and `Fenrarr__Settings__*` are read only into an
  empty database.
- Look at the UI: `dotnet publish src/Fenrarr.Web -c Release -o <temp dir>`, then run `Fenrarr.Web.dll` with
  `--contentRoot=<temp dir>`. `dotnet run` in Production mode serves no styles. Without `FENRARR_ADMIN_PASSWORD`, the
  setup code is on the console.
- New migration: `dotnet tool restore`, then
  `dotnet ef migrations add <Name> -p src/Fenrarr.Infrastructure -s src/Fenrarr.Web -o Data/Migrations`
- Image: `docker build -t fenrarr:check .`, then `scripts/check-image.sh fenrarr:check` runs it with the options from
  `compose.yaml` and checks it. The image has no shell, so inspect its volumes from another container.
- Release: set the version in `Directory.Build.props` and both `ARG VERSION` lines, then the user pushes a `v1.2.3` tag
- Linux behaviour (mounts, links, paths) must also be tested in `mcr.microsoft.com/dotnet/sdk:10.0` as `--user 99:100`

## Architecture
- `src/Fenrarr.Core`: volume grouping, path, folder and limit rules, job states. No web, EF or package dependencies.
- `src/Fenrarr.Infrastructure`: everything that touches disk or database.
  - `SharpCompressExtractor` unpacks into a directory. `ExtractionRunner` handles staging, passwords, nesting and
    planning and making the final moves.
  - `Jobs/JobScanner` compares the disk with the database up to Queued. `JobScheduler` claims jobs. `JobProcessor` runs
    one to its end. `JobRecovery` repairs interrupted jobs at startup.
- `src/Fenrarr.Web`: composition root, thin background loops, and the Blazor UI (Interactive Server, no prerendering).
  - `Security`: single admin login, setup code, throttling, origin check. The fallback policy closes every endpoint that
    is not marked `[AllowAnonymous]`.
  - `Hosting`: umask, folder checks and the `--healthcheck` option, because the image has no shell or curl.
  - `Components`: pages call the services above and hold no rules. Login, setup and password are static pages, because
    only a normal response can set cookies. `LivePage` reloads on `JobStore.Changed`.
- `tools/Fenrarr.Cli`: manual harness for one archive.
- `Dockerfile`, `compose.yaml` and `templates/fenrarr.xml` must agree on port, paths, variables and user.
  `ReleaseTests` checks this.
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
- Post-actions (move, delete) run only when `IntegrityVerified` is true and the job has no warnings. Encrypted RAR5 is
  never verified, because SharpCompress does not check those checksums.
- Show file, entry and archive names through `SafeText.Printable`. Never send stored passwords to the browser.
- No inline scripts or styles: the content security policy blocks them.
- Delete a job only through `HistoryCleaner`: its record may be all that stops an archive from being extracted again.
- Never log passwords or pass on library exception messages. Types that hold passwords are classes, not records.
- SharpCompress refuses RAR5 dictionaries over 64 MiB by default. Fenrarr allows 1 GiB, and relies on the container's
  memory limit to stop hostile ones. Do not raise one without the other.
- An empty environment variable means "not set", because Unraid passes every field.
- Keep SharpCompress off 1.0.0: it is a deprecated mis-publish of old code. Read its advisories before upgrading.
- Tests use temporary directories only. Do not skip or fake a required test. Ask before adding a major dependency.
- Commit locally, never push.
