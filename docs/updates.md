# Updates

Sagaro Review updates itself from this repository's GitHub releases through [Velopack](https://velopack.io). No
update server is involved: the release workflow attaches the packages and a small feed to each release, and the app
reads them with GitHub's public API.

## What a release carries

[.github/workflows/release.yml](../.github/workflows/release.yml) runs on a `v*.*.*` tag. It publishes the app and
the engine self-contained for Windows x64, then `vpk pack` produces:

| File | What it is for |
| --- | --- |
| `SagaroReview-win-Setup.exe` | Installs per user into `%LOCALAPPDATA%\SagaroReview` with Start menu and desktop shortcuts. No admin rights needed. |
| `SagaroReview-win-Portable.zip` | Unzip anywhere and run `Sagaro Review.exe`. It updates itself in place, like the installed copy. |
| `SagaroReview-<version>-full.nupkg` | The whole app, for a first update or when a delta can't be used. |
| `SagaroReview-<version>-delta.nupkg` | Only what changed since the previous release (usually a few hundred KB instead of about 115 MB). |
| `releases.win.json` | The feed the app reads to find versions. |

Before packing, the workflow downloads the previous release's full package so `vpk` can build the delta. The first
Velopack release has no earlier package, so it ships full packages only.

The Velopack NuGet package (`src/Lumen.App/Lumen.App.csproj`) and the `vpk` tool version in the workflow must stay
the same.

## What the app does

- **At start**, `VelopackApp.Build().Run()` runs first in `Program.Main`. Velopack's install, update and uninstall
  hooks run there and exit.
- **Checking.** When *Check at start* is on (the default), the app asks GitHub for the newest of the last ten releases. A
  newer version downloads in the background. That is one anonymous API call per start, well under GitHub's 60 an hour.
- **Restarting.** Nothing is installed until the reviewer chooses **Restart to update** in the title bar, in the command
  palette or in Settings → Updates. That closes the open review and stops the engine (`engine\` would otherwise keep
  its files locked). The new version is then copied in and started.
- **Channel.** *Stable* skips prereleases. *Prereleases* also offers tags like `v0.4.0-beta.1`. Switching back to Stable
  never downgrades; it waits for the next stable release.
- **Copies that can't update.** A development build (`dotnet run`, or a copy from the old plain zip) isn't a Velopack
  install. Settings → Updates says so and offers nothing. Fixture replays and `--capture` runs never check.
- **Settings and data.** These live in `%LOCALAPPDATA%\Lumen`, outside the install folder, so updates keep them.

## Testing an update locally

`SAGARO_UPDATE_SOURCE` points the app at a folder of `vpk pack` output instead of GitHub:

```powershell
dotnet tool install -g vpk --version 1.2.161
# publish and pack an old and a new version into the same folder (see the workflow for the publish steps)
vpk pack -u SagaroReview -v 0.0.1 -p <publish-0.0.1> -e Lumen.exe -r win-x64 -o old
vpk pack -u SagaroReview -v 0.0.2 -p <publish-0.0.2> -e Lumen.exe -r win-x64 -o new   # copy old\*-full.nupkg into new\ first for a delta
Expand-Archive old\SagaroReview-win-Portable.zip portable
$env:SAGARO_UPDATE_SOURCE = "$PWD\new"; .\portable\"Sagaro Review.exe"
```

The title bar offers *Restart to update to 0.0.2* once the download finishes.

## Not covered

- **Signing.** The builds aren't code-signed, so Windows SmartScreen warns on the first run of `Setup.exe` or of the
  portable copy. Updates themselves don't prompt. `vpk pack --signParams` adds signing once a certificate exists.
- **Copies from before Velopack.** A copy unzipped from the old `SagaroReview-<version>-win-x64-portable.zip` can't
  update itself. Install once with `Setup.exe`, or use the new portable zip.
