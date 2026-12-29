# Versus

Versus is a RimWorld multiplayer mod where each player runs their own colony on the same map. It's a fork of [Multiplayer](https://github.com/rwmt/Multiplayer) for RimWorld 1.7.

- Choose one of seven [colony kits](docs/multiplayer-rules.md#colony-kits) or start with Crashlanded.
- Colonies start neutral. Players can form alliances to share storage and work and speed up research, or go to war.
- Each colony has its own storyteller, letters, research and faction relations.
- You can only give orders to your own colonists and buildings.
- You can ping the map and chat with everyone or only your allies.

See [Multiplayer rules](docs/multiplayer-rules.md) for what's shared, what's separate and how alliances work.

This is an unofficial fork. Please report Versus problems [here](https://github.com/Rettend/RimWorldVersus/issues), not to the Multiplayer team.

## Requirements

- 64-bit Windows
- RimWorld 1.7.5028
- For the modpack: Royalty, Ideology, Biotech and Odyssey

Everyone needs the same game version, expansions and mods. Versus has been tested with GOG copies of the game. The Steam version hasn't been tested. The modpack leaves Anomaly off.

## Install

Download `RimWorld-Versus.zip` from the [latest release](https://github.com/Rettend/RimWorldVersus/releases/latest) and extract it. It has Versus and a setup for the modpack.

### With the modpack

The modpack has Versus and [126 other mods](modpack/MODS.md) that work with it. Setup makes a separate copy of RimWorld, so your usual game, mods and saves stay as they are.

**Upgrading from v0.2.0?** Install Ideology in your original RimWorld installation through GOG or Steam first. Run `Setup.cmd` from the extracted download once. Setup keeps your saves and personal settings, and later versions install themselves.

1. Double-click `Setup.cmd`. If Windows shows a warning, choose **More info**, then **Run anyway**.
2. Setup finds GOG and Steam installations of RimWorld. If it can't find yours, paste the folder that contains `RimWorld.exe`.
3. If you're joining a friend, paste the address they gave you. If you're the host, press Enter.
4. Wait for **Everything matches**, then start the game from the **RimWorld Versus** shortcut on your desktop or in the Start menu.

Setup downloads the other mods from the Steam Workshop. You don't need a Steam account. If a download fails, run Setup again.

Versus updates itself after this. Each time you open the **RimWorld Versus** shortcut, it installs the latest version if there is one, then starts the game. Your saves and settings stay as they are. If you're offline, the game starts with the version you have.

Everyone gets the exact mod versions that Versus was tested with, even if a mod has been updated since. Newer mod versions come with Versus updates.

### With your own mods

1. Install [Harmony](https://steamcommunity.com/sharedfiles/filedetails/?id=2009463077).
2. Copy the `Versus` folder from the zip into RimWorld's `Mods` folder. To update later, replace this folder with the one from the latest release.
3. Turn off the original Multiplayer mod. Versus replaces it, and they can't be used together.
4. Turn on Harmony and Versus, with Versus after Harmony.

Mods outside the modpack haven't been tested and can cause desyncs.

## Connect over the internet

[Tailscale](https://tailscale.com/download/windows) is the easiest way to connect without changing your router. It's free for personal use.

1. The host and every friend install Tailscale and sign in with their own accounts.
2. The host opens the [Tailscale machines page](https://login.tailscale.com/admin/machines), chooses **... > Share** next to their PC, and sends each friend an invite link. Sharing lets friends reach the PC over the network, so only share it with people you trust.
3. The host gives friends the PC's Tailscale address with the port, such as `100.101.102.103:30502`.
4. The host opens PowerShell as administrator and runs this once:

   ```powershell
   New-NetFirewallRule -DisplayName "RimWorld Versus" -Direction Inbound -Program "$env:LOCALAPPDATA\VersusPlay\Game\RimWorld.exe" -Protocol UDP -LocalPort 30502 -RemoteAddress 100.64.0.0/10 -Action Allow
   ```

   If you use your own mods, use the path of your own `RimWorld.exe`.

## Play

**Host:** Start a new game with the **Versus** scenario. On the **Create world** screen, pick a **Map size** for the number of players. It can't be changed later. Once you're on the map, open the menu and choose to host. Turn on **Multifaction** and **Direct**.

**Everyone else:** Open **Multiplayer > Direct**, check the address and click **Connect**. If the game asks to use the host's settings, accept and restart it. After joining, open the world map, select the host's settlement and click **Settle Faction** to create your colony on the same map.

Your colony is saved under your player name. If you want a new name, change it in the chat window during a game and your colony moves with you. To continue later, the host opens **Multiplayer > Host** and picks the save.

| Action | Default control |
| --- | --- |
| Ping | Tap Numpad 0 or the forward mouse button |
| Choose a ping | Hold the ping key, move the mouse and let go |
| Ping only your allies | Hold Shift while pinging |
| Jump to a ping | Back mouse button |
| Chat | `=` |

## Known limits

- Versus works only with RimWorld 1.7.5028. A game update can break it.
- Start Versus with a new game. Saves from version 0.1 still open, but a new game works best. Saves from the original Multiplayer mod don't load.
- Most mod settings are locked during a multiplayer game. Change them before you host.
- If you use your own mods, a mod update can stop you from hosting or joining. The message names the mod.

## Build from source

See [Build Versus](docs/local-build.md). To make the release zip from a build, run `powershell -ExecutionPolicy Bypass -File modpack\Package.ps1 artifacts\local-mod\Multiplayer -Version 0.3.0` with the new version number. The release tag must match it, such as `v0.3.0`.

To move the modpack to the latest Workshop versions:

1. Run `modpack\Update-Pack.ps1`, then `Package.ps1` with `-Untested`.
2. Extract the zip, run its `Setup.ps1` with `-Record -HomeFolder <test folder>`, and test the game.
3. Copy `tested.txt` from the extracted folder back to `modpack`, then run `Package.ps1` again without `-Untested`.

## Credits

Versus is built on [Multiplayer](https://github.com/rwmt/Multiplayer) by Zetrith, NotFood, Sokyran and its other contributors. The RimWorld 1.7 support started from [romangr's pull request](https://github.com/rwmt/Multiplayer/pull/1000). You can [support the Multiplayer developers](https://github.com/rwmt/Multiplayer#donations).

Thanks to Pardeike for [Harmony](https://github.com/pardeike/Harmony), RevenantX for [LiteNetLib](https://github.com/RevenantX/LiteNetLib), and the authors of every mod in the modpack.

Versus uses the [MIT license](LICENSE). The mods in the modpack belong to their authors and are downloaded from their Workshop pages.
