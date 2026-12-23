# Fenrarr

Fenrarr watches the folders you choose and extracts the zip and rar archives that land in them. It runs as a Docker
container, made for Unraid, with a web interface.

- Multi-volume rar sets (`.part1.rar` and `.rar` + `.r00`), in any arrival order. A missing volume is waited for.
- Encrypted archives, with a list of passwords for each folder
- Archives inside archives, up to three levels
- Afterwards the archive is kept, moved or deleted. It is only moved or deleted once the content is checked and in place.
- Every archive is treated as untrusted: no links, no paths that lead outside, and limits on size, file count and
  expansion

Not supported: split zips (`.z01`), 7z, and RAR5 archives with a dictionary over 1 GB.

## Install on Unraid

1. Add the container from Community Apps, or place `templates/fenrarr.xml` in
   `/boot/config/plugins/dockerMan/templates-user/` and choose it under **Docker > Add Container**.
2. Set **Downloads** to the parent of all folders you want to watch, for example `/mnt/user/downloads`.
3. Start it and open the web interface.

Leave the extra parameters as they are. They make the container run as `nobody:users` (99:100) and limit its memory.

## Install with Docker Compose

Create the settings folder first and give both folders to the user the container runs as:

```sh
mkdir -p /mnt/user/appdata/fenrarr
chown 99:100 /mnt/user/appdata/fenrarr
docker compose up -d
```

See [compose.yaml](compose.yaml) for the options.

## First start

Without a password in `FENRARR_ADMIN_PASSWORD`, the web page asks for a setup code. It is in the container's log:

```sh
docker logs fenrarr
```

Then add a folder. Archives that are already in it are listed but not extracted; start them from History if you want.

## Good to know

- **Same share.** Fenrarr never copies between mounts. Results are extracted into a hidden `.fenrarr-staging` folder at
  the destination and then moved with a rename. Keep watched, output and "move to" folders under the one `/data` mapping.
- **Ready means unchanged for 30 seconds.** If your downloader pauses for longer, raise this under Settings. An archive
  that was picked up too early fails, and is tried again when the file changes.
- **Nothing is overwritten.** A second folder with the same name becomes `Name (1)`.
- **Encrypted RAR5 archives** are extracted, but their checksums cannot be checked. They are marked with a warning and are
  never moved or deleted.
- **One bad entry** fails the whole archive.
- **Turning on "Include subfolders" later** lists what is already in them without extracting it, as for a new folder.

## Settings outside the web interface

| Variable | Default | Meaning |
|---|---|---|
| `TZ` | UTC | Time zone for the times shown. Unraid sets it for you. |
| `UMASK` | `002` | Permissions to leave out of new files. `002` lets other apps in the `users` group change them. |
| `FENRARR_ADMIN_PASSWORD` | | First password, at least 10 characters. Used only while none is set. |
| `FENRARR_RESET_PASSWORD` | | `true` replaces a forgotten password with the one above. |

There is no `PUID` or `PGID`. The container never runs as root; change the user with `--user` or `user:`.

## Security

- The web interface uses plain HTTP. On your network, others who can capture traffic could read the password and session.
  Do not open the port to the internet.
- `/config/keys` holds the keys for the stored archive passwords. Whoever can read `/config` can recover them, so protect
  that folder and its backups. The admin password is stored only as a hash.
- A password in a container variable can be seen by anyone who can inspect the container. Remove it after the first start,
  or use the setup code.
- **Keep the memory limit.** A tiny hostile archive can ask for 1 GB of memory. With the limit its job fails and the
  service carries on. Several archives with very large dictionaries at once can reach the limit too; retry them one by one.
- The image has no shell, so Unraid's **Console** does not work.

## Backup, update and reset

- **Backup:** stop the container and copy `/mnt/user/appdata/fenrarr`.
- **Update:** pull the new image. The database is upgraded at the start, and cannot be used with an older version
  afterwards, so make a backup first. Jobs that were running start again.
- **Forgotten password:** set `FENRARR_ADMIN_PASSWORD` to a new one and `FENRARR_RESET_PASSWORD` to `true`, start once,
  then remove both.

## When something is wrong

| What you see | What to do |
|---|---|
| The container stops with "cannot read and write" | Give the named folder to the user in the message, usually `chown 99:100`. |
| A job fails with "different mounts" | Put the output folder on the same share as the archive. |
| An archive is not noticed | Press **Scan now**. Files written directly to a disk or the cache are found by the scan every 5 minutes. |
| "Not enough free space" | Fenrarr keeps 10 GiB free. Change this under Settings. |
| "Needs too much memory" | Retry it alone, or raise the memory limit. |

**Logs** in the web interface and `docker logs fenrarr` have the details.

## Check it on your server

These cannot be tested without a real Unraid server. Try them with archives you can lose, before you turn on moving or
deleting:

1. Extract to a share that uses a cache pool, then again after the mover has run. Both must work without "different
   mounts".
2. Copy an archive straight to `/mnt/cache/downloads` or `/mnt/disk1/downloads`. It must appear within 5 minutes.
3. Stop the array during a large extraction and start it again. The job must finish, with no `.fenrarr-staging` left.

## Development

[CLAUDE.md](CLAUDE.md) has the commands and architecture. To build the image yourself:

```sh
docker build -t fenrarr .
```

Fenrarr is under the [MIT licence](LICENSE) and uses [SharpCompress](https://github.com/adamhathcock/sharpcompress).
