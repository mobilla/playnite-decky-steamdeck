# Playnite on Steam Deck

Browse a Windows PC's Playnite library from Steam Deck Gaming Mode. The Playnite extension serves the library on port 19821 by default. The Decky plugin connects through its Python backend and displays the library, search results, filters, read-only Playnite presets, and game details.

## Milestones

1. **Read-only LAN preview.** Build both plugins and run the [device smoke test](#device-smoke-test) with a Windows Playnite host and a Steam Deck. Record the first supported Playnite and Decky Loader versions. This is the current milestone.
2. **Browse beta.** Add authenticated cover delivery, verify controller focus and Steam keyboard behavior, and produce installable artifacts from a clean checkout. Use fixture-based API contract tests for pagination, filter and preset composition, and error responses. Verify certificate setup and trust on the Deck before broader distribution.
3. **Host streaming.** Verify MoonDeckBuddy's control protocol and the end-to-end path into Moonlight or Sunshine. Start with one installed Windows game and show success or failure in the Decky UI. This milestone depends on the Windows and Deck setup from the preview.
4. **Install and launch.** Decide whether each action targets the Windows host or the Deck. For Deck-local actions, prove one launcher integration before adding others. Enable each action once the target, compatibility requirements, and observable result are tested.

## Build test packages

On Linux or WSL with the .NET SDK, Node.js, pnpm, and Python 3.11 or later:

```sh
./package.sh
```

This type-checks, tests, and builds both plugins, then writes to `release/`:

- `PlayniteDeckyExtension.pext` for Playnite
- `playnite-decky.zip` for Decky Loader
- `setup-windows.ps1` for the Windows listener and firewall

## Install on Windows

1. Playnite runs without administrator rights, so Windows must reserve the listener URL for your account. In PowerShell, run `setup-windows.ps1` and accept the administrator prompt. It also allows inbound TCP 19821 from the local subnet on private networks.

   ```powershell
   powershell -ExecutionPolicy Bypass -File .\setup-windows.ps1
   ```

   Pass `-Port` if you change the port in the extension settings. Pass `-Remove` to undo both changes.
2. Open `PlayniteDeckyExtension.pext`, confirm the install, and restart Playnite.
3. Open the extension's settings in Playnite and copy the bearer token.

Restart Playnite after changing the listener port, HTTPS, or auto-start. If the API cannot start, Playnite shows a notification with the reason. "Access is denied" means the URL reservation is missing.

## Install on the Steam Deck

1. Copy `playnite-decky.zip` to the Deck.
2. In Gaming Mode, open Decky's settings, enable Developer mode, and choose the install from ZIP option in the Developer section.
3. Open Playnite Decky and enter the Windows PC's IP address, port, and token. Decky saves the profile after the host accepts the credentials.

The current interface uses plain web controls. Use the touchscreen, and press Steam + X for the keyboard. Controller navigation is part of the browse beta.

The default listener uses HTTP and sends the bearer token in clear text, so test on a private network. Use HTTPS for shared networks. To use the HTTPS setting, bind a Windows HTTP.sys certificate to the listener, reserve the `https` URL, and make its issuing CA trusted by the Deck. [Microsoft HTTP.sys certificate bindings](https://learn.microsoft.com/en-us/windows-server/administration/windows-commands/netsh-http)

## Device smoke test

- Start Playnite as the account you normally use. Enable auto-start and connect from Gaming Mode. A wrong token should show an authentication message and leave the previously saved profile usable.
- Use a library with more than 50 games to exercise pagination. Apply a Playnite preset, search within it, and add a filter. The results should match all selected criteria. Open a game, go back, and verify that the page and query remain selected.
- Restart Playnite and Decky Loader. Verify that the saved connection opens the library and that the Playnite port and token persist. Stop the Windows host and check that Decky shows a connection error and offers a retry.

## Read-only API

All routes use the `/api/v1` prefix and expect the bearer token in the `Authorization` header. Responses use camel-case JSON properties.

| GET route | Purpose |
|--------|----------|
| `/status` | Health and Playnite version |
| `/games` | Paged library with `q`, `platform`, `installed`, `presetId`, and JSON `filter` parameters |
| `/games/{id}` | Game metadata |
| `/platforms` | Available platforms |
| `/filters` | Supported fields and operators |
| `/presets` | Playnite preset summaries |
| `/settings` | Host configuration |

Library pages sort by Playnite sorting name, with a game-ID tie-breaker. Presets contribute their Playnite filter criteria. The filter request combines its conditions with AND. The host supports name, platforms, genres, source, install status, favorite, playtime in seconds, release year, and user score on a 0–100 scale.

The launcher, install, launch, and stream routes are prototypes. The current Decky interface exposes library browsing and connection management. `package.sh` replaces the legacy PowerShell scripts in `PlayniteDeckyExtension/`, which target another project.

## License

MIT
