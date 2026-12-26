# Harbor distribution

Harbor ships one NativeAOT binary per RID. The release workflow publishes
`harbor-<rid>.tar.gz` for `linux-x64`, `osx-arm64`, and `osx-x64`, and
`harbor-<rid>.zip` for `win-x64` and `win-arm64`. Every archive carries
`Harbor.App.Cli` (`Harbor.App.Cli.exe` in the Windows zips), `providers/*.json`
and the install/update scripts (`install.sh`, `install.ps1`) beside it. The
binary reads the provider configs from that sibling directory.

## Arch Linux (no local compile)

```sh
cd dist/arch && makepkg -si
systemctl --user enable --now harbor.service
harbor attach
```

The package installs `/usr/lib/harbor/Harbor.App.Cli`, its `providers/`
directory, the `/usr/bin/harbor` wrapper, and the user unit at
`/usr/lib/systemd/user/harbor.service`. The unit runs `harbor serve` and
restarts it on failure. Set provider keys in `~/.harbor/config.json` or in a
user environment file before enabling the service. Run
`loginctl enable-linger "$USER"` if the daemon must survive logout.

`harbor attach` opens the full-screen CellForge REPL against the running
daemon. Pass `--session <id>` to attach to an existing session. `harbor tui`
streams the daemon event feed as JSON lines for scripts.

## curl installer

```sh
curl -fsSL https://raw.githubusercontent.com/refusedguy/Harbor-Harness/dev/dist/install.sh | sh
```

The installer detects the RID, downloads `harbor-<rid>.tar.gz`, verifies it
against the release `SHA256SUMS.txt`, and installs into `$PREFIX/lib/harbor`
plus a `$PREFIX/bin/harbor` shim. The default prefix is `/usr/local`. Use
`--prefix ~/.local` for a rootless install, `--tag v0.4.0` to pin a release,
or `--no-checksum` to skip verification. A checksum mismatch fails closed.
The installer copies itself to `$PREFIX/lib/harbor/install.sh`.

### Update and uninstall (`install.sh`)

`--update` reuses the same download, checksum, staging and swap path against
an existing install. It resolves the install from `--prefix`, `--install-dir`
or `$HARBOR_INSTALL_DIR`, or auto-detects `~/.local/lib/harbor` then
`/usr/local/lib/harbor`. Before swapping it stops the active user systemd
unit `harbor.service` when present and stops running `Harbor.App.Cli`
processes from the install directory (the caller can be kept with
`--preserve-pid PID` or `$HARBOR_UPDATE_PRESERVE_PID`). It moves the old
directory aside, swaps the staged one in atomically, rewrites the shim,
smoke-tests the binary, restarts the service, and removes the backup. Any
failure after the swap restores the backup and restarts the old service.
`~/.harbor` is never modified. `--no-service` skips systemctl entirely, and
`--asset-url`/`--sums-url` (or `--base-url`) override release URLs.

```sh
sh ~/.local/lib/harbor/install.sh --update
sh ~/.local/lib/harbor/install.sh --update --tag v0.9.2 --prefix ~/.local
```

`--uninstall` stops active `harbor.service`, stops app processes from the
install directory, removes the owned `harbor.service` unit files under the
user config directory or `$PREFIX/lib/systemd/user` (foreign unit files are
left alone), removes the owned `$PREFIX/bin/harbor` shim, and removes
`$PREFIX/lib/harbor`. User config at `~/.harbor` (or `$HARBOR_HOME`) stays
unless `--purge` is passed.

```sh
sh ~/.local/lib/harbor/install.sh --uninstall --prefix ~/.local
sh ~/.local/lib/harbor/install.sh --uninstall --prefix ~/.local --purge
```

### Automatic updates

On startup Harbor checks the latest GitHub Release in the background and
compares its tag with the running version. Ctrl+P → **About** shows version,
author, license, repository/releases links, install path, platform/RID,
update state, last check, latest version, errors, and Check now / Install
actions. When a newer release has a matching asset and the install directory
is writable, Harbor runs the installed `install.sh --update` (or
`install.ps1 -Update` on Windows) automatically and reports the result. An
available update shows as `↑ Update available vX.Y.Z` at the bottom of the
expanded left sidebar and as a pinned bottom-left `↑` on the 5-column rail.
Offline checks and blocked installs are non-fatal and appear in About.
`HARBOR_UPDATE_DISABLED=1` disables automatic check/apply,
`HARBOR_UPDATE_AUTO_APPLY=0` disables automatic install, `HARBOR_UPDATE_API`
overrides the release JSON URL, and `HARBOR_UPDATE_SCRIPT` overrides the
script path.

> **macOS Gatekeeper**: release binaries are unsigned and not notarized, so
> macOS may block the first run. Right-click `Harbor.App.Cli` in Finder and
> choose **Open** once, or clear the quarantine attribute (adjust the path
> to your prefix; `/usr/local` is the default):
>
> ```sh
> xattr -d com.apple.quarantine /usr/local/lib/harbor/Harbor.App.Cli
> ```

## PowerShell installer (Windows)

```powershell
irm https://raw.githubusercontent.com/refusedguy/Harbor-Harness/dev/dist/install.ps1 | iex
```

`dist/install.ps1` works in Windows PowerShell 5.1 and PowerShell 7. It
detects `win-x64` or `win-arm64`, downloads `harbor-<rid>.zip`, verifies it
against the release `SHA256SUMS.txt`, and installs `Harbor.App.Cli.exe`
plus `providers\` into `%LOCALAPPDATA%\Programs\Harbor` with a `harbor.cmd`
shim beside the binary. It adds the install directory to the User PATH
idempotently; no administrator rights are needed and user configuration
under `~/.harbor` is never touched. Open a new terminal afterwards so the
PATH change applies.

Pin a release or change the destination by saving the script first:

```powershell
Invoke-WebRequest https://raw.githubusercontent.com/refusedguy/Harbor-Harness/dev/dist/install.ps1 -OutFile .\install.ps1
powershell -ExecutionPolicy Bypass -File .\install.ps1 -Tag v0.8.0 -InstallDir "$env:LOCALAPPDATA\Programs\Harbor"
```

Parameters: `-Tag`/`-Version` (default latest), `-InstallDir`, `-Rid`,
`-Repo`, `-NoPath` (skip the User PATH update), `-NoChecksum` (skip
verification, not recommended; a mismatch otherwise fails closed),
`-BaseUrl` (mirror override), `-AssetUrl`/`-SumsUrl` (exact release URLs),
`-ArchivePath` with `-Sha256SumsPath` for offline or CI installs from a
local zip, `-Update` (update an existing install in place, stopping running
`Harbor.App.Cli.exe` processes from the install directory and rolling back
on failure; `-PreservePid` keeps the caller), `-Uninstall` (remove install
directory, shim and User PATH entry; keeps `%USERPROFILE%\.harbor`), and
`-Purge` (with `-Uninstall`, also removes the Harbor config directory).
`install.ps1` copies itself into the install directory as `install.ps1`
beside `Harbor.App.Cli.exe`.

## systemd user unit

`dist/systemd/harbor.service` runs `harbor serve` as a user service. The unit
resolves `harbor` from `%h/.local/bin`, `/usr/local/bin`, `/usr/bin`, or
`/bin`. Copy it to `~/.config/systemd/user/harbor.service` for a rootless
install, then run:

```sh
systemctl --user daemon-reload
systemctl --user enable --now harbor.service
```

## Cutting the first GitHub Release

The release workflow triggers on a pushed `v*` tag. The first release for
version `0.4.0` is cut with one command:

```sh
git tag -s v0.4.0 -m "Harbor v0.4.0" && git push origin v0.4.0
```

The workflow builds every RID, creates the GitHub Release, and attaches the
archives plus `SHA256SUMS.txt`. Run `gh workflow run release.yml --ref dev`
first to validate the matrix without creating a Release.
