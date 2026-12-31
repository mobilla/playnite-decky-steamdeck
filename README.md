# Playnite on Steam Deck

Browse a Windows PC's Playnite library full screen in Steam Deck Gaming Mode, start games with their Playnite play actions, and stream them with Moonlight. The Playnite extension serves the library on port 19821 by default. The Decky plugin connects through its Python backend.

- **Filters:** your Playnite presets appear as tabs, with the same games, counts and sort order as on the PC. You can also build filters on the Deck and save them as tabs.
- **Play:** the PC starts the game, finds the monitor it opened on, points Sunshine at that monitor, and the Deck opens Moonlight.
- **Without walking to the PC:** wake it, continue a recent game, install one, or quit the one that is running.

The code is split by where it runs: `decky-PlayniteDecky/` for the Steam Deck and `playnite-PlayniteDecky/` for the Windows PC.

## Build test packages

On Linux or WSL with the .NET SDK, Node.js, pnpm, and Python 3.11 or later:

```sh
./package.sh
```

This type-checks, tests, and builds both plugins, then writes to `release/`:

- `PlayniteDeckyExtension.pext` for Playnite
- `playnite-decky.zip` for Decky Loader
- `setup-windows.ps1`, the same Windows setup that the extension's settings can run

## Verify a release download

Download the package and `SHA256SUMS.txt` from the [same GitHub release](https://github.com/mobilla/playnite-decky-steamdeck/releases). Compare the appropriate line with the SHA-256 printed by PowerShell. Use the same checks for the Decky zip or the standalone setup script by substituting its filename.

```powershell
Get-FileHash .\PlayniteDeckyExtension.pext -Algorithm SHA256
gh attestation verify .\PlayniteDeckyExtension.pext --repo mobilla/playnite-decky-steamdeck
```

The attestation verifies the package's GitHub build provenance. Playnite's automatic updater uses the installer manifest and does not consult these checksums.

## Prepare a release

Write release notes under `## Unreleased` in [CHANGELOG.md](CHANGELOG.md). To prepare the next version, run this before opening the version-bump PR.

```sh
python .github/scripts/release-metadata.py prepare 1.1.0
```

The command moves those notes into `## 1.1.0` and updates both the Playnite and Decky package versions. Merge the version-bump PR into `main`, then tag the merged commit with `v1.1.0-rc1` for a candidate or `v1.1.0` for stable. The workflow checks both package versions against the tag and publishes that version's changelog section as the GitHub release notes. Both tags use the same changelog heading.

A release candidate skips the installer manifest job. For a stable release, open a PR from `release/vX.Y.Z` after the manifest job verifies and pushes the branch. Merging that PR makes the version available through the manifest. The **Release** workflow also accepts an already published stable tag for a manifest dry run on `main`.

If publishing fails after creating a draft, remove the leftover draft before retrying. Once an immutable release is published, use a new version for a correction.

## Install on Windows

1. Open `PlayniteDeckyExtension.pext`, confirm the install, and restart Playnite.
2. Open the extension's settings in Playnite, select **Set up Windows**, and accept the administrator prompt. This is needed once for each port. It:
   - creates a certificate for this PC and binds it to the port, so the connection is encrypted
   - reserves the listener URL for your account, because Playnite runs without administrator rights
   - allows inbound TCP 19821, and UDP 19821 for discovery, from the local subnet on private networks

The administrator prompt names Windows PowerShell. The extension checks the bytes of [`setup-windows.ps1`](setup-windows.ps1) against the SHA-256 built into the extension, then runs the verified bytes in memory. To inspect the installed copy first, select **Read the script before you run it** in the settings. The HTTPS reservation is for the account running Playnite, even if another Windows account approves the prompt.

The server needs an HTTPS certificate bound to its port. If it cannot start, select **Set up Windows** in the extension's settings.

You can also run `setup-windows.ps1` yourself, with Playnite closed. Pass `-Port` for another port, and `-Remove` to undo everything.

```powershell
powershell -ExecutionPolicy Bypass -File .\setup-windows.ps1
```

The settings page shows the running address or a startup error. **Restart server** uses the port on screen. Saving a new port restarts it too.

If you used an earlier version, update both plugins and pair again. Use **Set up Windows** if the PC needs an HTTPS certificate. Saved PCs keep their filters and streaming settings when you pair them again.

### Stream the monitor the game is on

Streaming needs [Sunshine](https://github.com/LizardByte/Sunshine) on the PC. To let the extension choose the monitor, open its settings in Playnite, enter the user name and password of Sunshine's web page, and select **Test connection**. The password is encrypted for your Windows account.

Sunshine reads its monitor setting only when it starts. If a game opens on a different monitor than the last one, the extension changes `output_name` and restarts Sunshine before the stream begins, which takes a few seconds. It never does this during a stream. Without the user name and password, games still stream, from whichever monitor Sunshine is set to.

## Install on the Steam Deck

1. Copy `playnite-decky.zip` to the Deck.
2. In Gaming Mode, open Decky's settings, enable Developer mode, and choose the install from ZIP option in the Developer section.
3. Open Playnite Decky and select your PC under **PCs on this network**. You can also enter the PC's name or IP address and select **Pair**. For a custom port, open **Advanced**. If the 4-digit numbers on the PC and Deck match, choose **Numbers match** on the PC. The Deck saves its own credential and the PC's certificate fingerprint.
4. Install Moonlight from Discover in Desktop Mode, open it once, and pair it with your PC.
5. Select **Open library** in the Playnite Decky panel.

**Resolution** and **Refresh rate** in the panel apply to the next game you start. They start at 1920 × 1080 and 60 Hz. The extension switches the PC's main monitor to that mode before it starts the game, and back once the game and the stream are over. If the monitor does not support the resolution, it keeps its own and the picture is scaled. For a game that opens on another monitor, Sunshine has to switch that one when the stream starts. This needs the Sunshine login in the extension's settings, and **Device configuration** under **Advanced display device options** in Sunshine's Audio/Video settings set to something other than disabled, which is its default (`dd_configuration_option`, for example `ensure_primary`), with resolution and refresh rate left on automatic. A game that picks its resolution only at startup then keeps the old one. If the stream uses another Sunshine app than Desktop, pick one that does not start Playnite: Sunshine closes what it started when the stream ends. The extension also brings the game's window to the front, because Windows opens games behind other windows when nobody clicked on the PC.

### Advanced streaming settings

**Advanced** under **Streaming** has HDR, bitrate, audio, where the sound plays, the PC screen mode, and Moonlight's location. HDR and audio start with Moonlight's own settings, and the bitrate with the one that Moonlight picks for the chosen mode. HDR needs an HDR screen on the Deck's side, and an HDR monitor or Apollo's virtual display on the PC.

**PC screen mode** decides what happens to the PC's monitor:

| Mode | The PC's monitor | The picture | Needs |
|------|------------------|-------------|-------|
| **Match the Deck** (default) | Switches to the chosen resolution and refresh rate, and back afterwards | Exact, if the monitor supports the mode | Sunshine or Apollo |
| **Leave the PC's screen alone** | Is not changed | Scaled, so it can be softer or have black bars | Sunshine or Apollo |
| **Virtual display (Apollo)** | Is not changed | Exact, on a screen that exists only for the stream | [Apollo](https://github.com/ClassicOldSong/Apollo) installed instead of Sunshine |

With a virtual display, the stream starts first and the game follows once the new screen is there. If none appears within a minute, or you select **Start the game now**, the game starts on the normal monitor. The Deck opens Apollo's **Virtual Display** entry, unless you entered another application than Desktop in the extension's settings. Windows has to use the new screen as its main display for games to open on it. It remembers that choice for each Deck. When the stream ends, the screen disappears and the game may move to a real monitor. The Sunshine user name and password in the extension's settings do not work with Apollo, whose web page has another login, so the extension cannot switch Apollo to another monitor in the first two modes.

**Moonlight's location** is for a Moonlight that is not the Flatpak, such as an AppImage. Choose its file, which must be executable.

### Playing

In the library, L1 and R1 switch tabs, X searches, and Y opens the filters. There, L1 and R1 switch between the kinds of filter, X clears the highlighted one, and Y goes back to the games. Everything that is switched on, including a changed sort order, is also listed above the games and the filters: select one to turn off just that one. The filters inside a Playnite preset can only be changed in Playnite. Changes apply right away. **Save as a tab** keeps them on this Deck.

**Quit game**, in the panel and on the game's page, asks the game to close, as if you had clicked the X of its window. If it stays open, the button becomes **Force quit**, which ends it without saving. It cannot close games that run as administrator, and it closes nothing if it cannot tell which program is the game, for example because several games share a folder.

**Options** on a game's page sets any of the streaming settings for that game alone. Each one can go back to the setting for all games by itself, and **Reset to defaults** clears them all, with the chosen window. If a launcher keeps covering a game, start the game, open **Options**, and choose its own window under **Game window**. The extension then prefers that program at every start.

**Install on PC** starts Playnite's own installation. Some stores then show a window on the PC that has to be confirmed there.

The first stream adds a hidden non-Steam shortcut named "Playnite Stream", which is how Steam runs Moonlight.

### Saved PCs

**Change PC** lists the saved PCs. If a PC gets another IP address, the Deck finds it again on the local network and keeps its filters and game options. Before it sends the token to the new address, the PC there has to prove that it knows it. **Delete** removes a PC with its filters and game options from the Deck.

### Wake the PC

The Deck learns how to wake the PC while it is connected to it. When the PC does not answer, **Wake PC** appears in the panel and in the library. For this to work:

- Turn on Wake on LAN in the PC's BIOS, and in Windows under Device Manager > your network adapter > Power Management and Advanced.
- Use sleep rather than shutdown, so that Playnite is still running afterwards. A network cable is more reliable than Wi-Fi.
- If Windows asks for a password after sleep, the stream shows the lock screen first.

After a request from the Deck, the extension keeps the PC from going to sleep for ten minutes.

### If something goes wrong

**Copy diagnostics** in the extension's settings in Playnite copies the monitors, Sunshine's display settings, and what happened during the latest launches. **Save diagnostics** in the Deck's panel writes the same with the Deck's part to `playnite-decky-diagnostics.txt` in its home folder. Neither holds passwords, tokens or network addresses, but both name your games and their programs.

The interface uses Steam's own controls, so it works with the D-pad. Selecting a text field opens the Steam keyboard.

## Network access and credentials

The Deck uses HTTPS for the Playnite API, UDP port 19821 to find PCs, and Wake-on-LAN when you ask to wake a saved PC. Windows setup limits incoming API and discovery traffic to the local subnet on Private networks. The Playnite extension talks to Sunshine on Windows loopback. Moonlight, Sunshine and Apollo are installed separately.

The pairing number covers the HTTPS certificate. After approval, the Deck pins that certificate and accepts only the pinned certificate on later requests. Windows protects per-Deck tokens and the Sunshine password with DPAPI for the Windows account running Playnite. The Deck stores its token, identifier and certificate fingerprint in the Decky plugin's local profile file. In Playnite, **Paired Decks → Revoke** immediately removes that Deck's access. Use **Pair again** beside the saved PC after a revocation or certificate change. A new approval replaces the previous token for that Deck and keeps its saved settings.

**Set up Windows** is the action that requests Windows administrator access. See [Windows installation](#install-on-windows) for the changes and the `-Remove` option, and [Verify a release download](#verify-a-release-download) for package and script verification.

## Development

### Push a change to the Steam Deck

One-time setup. On the Deck, in Desktop Mode, set a password and enable SSH:

```sh
passwd
sudo systemctl enable --now sshd
```

Then copy your public key from Windows, so uploads do not ask for a password:

```powershell
type $env:USERPROFILE\.ssh\id_rsa.pub | ssh deck@steamdeck "mkdir -p ~/.ssh && cat >> ~/.ssh/authorized_keys"
```

After each change:

```powershell
.\deploy-decky.ps1                        # or -DeckHost 192.168.1.50
```

It builds the plugin, copies it to the Deck, and restarts Decky Loader. `sudo` asks for the Deck password. Saved profiles are kept.

### Reload the Playnite extension

In Playnite, open **Settings > For developers** and add `playnite-PlayniteDecky\bin\Debug\net462` as an external extension. Uninstall the packaged extension first if it is installed. Then, for each change, close Playnite, run `dotnet build playnite-PlayniteDecky`, and start Playnite.

Run the C# tests on Windows with `dotnet restore playnite-PlayniteDecky.Tests --locked-mode` followed by `dotnet test playnite-PlayniteDecky.Tests --no-restore`. To run the Deck's network integration tests locally, use Python 3.11 and install `decky-PlayniteDecky/requirements-test.txt` with `python -m pip install --require-hashes -r decky-PlayniteDecky/requirements-test.txt` before running `package.sh`.

## Device smoke test

- Start Playnite as the account you normally use. Enable auto-start and connect from Gaming Mode. Pair, then try **Deny** on a second attempt: the Deck should say the PC declined, and the saved profile should still work. Do the whole test with the controller only.
- Open the library and switch through the tabs. Each preset should show the same games, count and order as in Playnite. Add a filter, save it, and check that it is still there after restarting Decky Loader. Open a game, go back, and verify that the tab and position are kept.
- Play a game on each monitor. Moonlight should show the monitor with the game. Quit the game and check that the stream ends. Quit Moonlight instead and check that **Resume stream** works.
- Quit a game from the panel during a stream. Put the PC to sleep and wake it from the Deck.
- Update an older installation, pair its saved PC again, and confirm its filters and game options are still present. Change the PC's IP address and check that the Deck finds it. Revoke one of two paired Decks and check that it asks to pair again and the other still connects.
- Try each PC screen mode, and a game option with **Reset to defaults**.
- Restart Playnite and Decky Loader. Verify that the saved connection opens the library and that the Playnite port and token persist. Stop the Windows host and check that Decky shows a connection error and offers a retry.

## API

API version 5 uses the `/api/v1` prefix over HTTPS. All routes except `/pair/*` and `/identify` expect a bearer token in `Authorization` and the paired Deck ID in `X-Playnite-Deck-Id`. Responses use camel-case JSON properties.

| Route | Purpose |
|--------|----------|
| `GET /status` | Health, versions, how to wake the PC, and whether Sunshine is set up |
| `POST /identify` | Takes `deckId` and `nonce`. Returns a proof using that Deck's token, or HTTP 401 if its pairing is unknown or revoked |
| `GET /games` | Paged library with `q`, `platform`, `installed`, `presetId`, `sort`, `sortAscending`, and JSON `filter` parameters |
| `GET /games/{id}` | Game metadata |
| `GET /games/{id}/image` | Cover or background as JPEG, with `kind` and `width` |
| `GET /games/{id}/actions` | Play actions, in Playnite's order |
| `POST /games/{id}/quit` | Ask the game to close, or end it with `force`. Needs the `runId` that `GET /play` or `GET /games/{id}` gives |
| `POST /games/{id}/install` | Start Playnite's installation |
| `GET /games/{id}/windows` | The running game's programs, and the one that was chosen |
| `POST /games/{id}/window` | Choose the game's `program`, or null to find it automatically |
| `GET /diagnostics` | The text of **Copy diagnostics** |
| `GET /filters`, `/sorts`, `/presets` | Choices for filters, sorting and tabs |
| `POST /play` | Start a game with `gameId`, an optional `actionIndex`, an optional `display` (`width`, `height`, `fps`), and a `screenMode` (`resize`, `leave` or `virtual`) |
| `GET /play` | Progress, the game's monitor, and whether Sunshine streams it |
| `POST /play/stream-now`, `/play/cancel` | Stop waiting for the window, or forget the session. Neither closes the game |

Discovery is a UDP broadcast to port 19821. The PC answers only senders on its own subnet, with its name, ID and HTTPS API port.

Pairing uses `POST /pair/request`, `POST /pair/confirm`, `GET /pair/status`, and `POST /pair/cancel`. Each side adds a random value, and the Deck commits to its own before it sees the PC's. One request can wait at a time. A confirmed request expires after two minutes, and denial, expiry or cancellation starts a 30-second cooldown. The Deck confirms with an ID specific to that PC and receives its token once after approval. Public request bodies are limited to 1 KiB and authenticated request bodies to 64 KiB. The Deck caps public JSON replies at 16 KiB and authenticated JSON replies at 16 MiB.

Without a sort parameter, a preset's own order applies, then the name. Hidden games are listed only if the preset or filter asks for them. The filter request combines its conditions with AND.

`package.sh` replaces the legacy PowerShell scripts in `playnite-PlayniteDecky/`, which target another project.

## License

MIT
