# Harbor distribution

Harbor ships one NativeAOT binary per RID. The release workflow publishes
`harbor-<rid>.tar.gz` for `linux-x64`, `osx-arm64`, and `osx-x64`, and
`harbor-<rid>.zip` for `win-x64` and `win-arm64`. Every archive carries
`Harbor.App.Cli` and `providers/*.json` beside it. The binary reads the
provider configs from that sibling directory.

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
