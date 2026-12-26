# Rulix

Make your own rules for Salt and Sanctuary and Salt and Sacrifice by connecting nodes, and change them while you play.
For example: On Kill, wait 2 seconds, spawn another monster.

This is an early version. More nodes are coming.

## Installing

1. Install BepInEx for [Salt and Sanctuary](https://www.nexusmods.com/saltandsanctuary/mods/109) or [Salt and Sacrifice](https://www.nexusmods.com/saltandsacrifice/mods/43).
2. Download the `-github` file for Windows, Linux or macOS from the [latest release](https://github.com/xamionex/rulix/releases/latest), unpack it anywhere and start it.
   On macOS, Rulix only works with Salt and Sanctuary, because Salt and Sacrifice is a different Unity build there.
3. Press Install mod at the top of the app, then start the game.

The mods are inside the app. When you start a newer Rulix, it updates the mods in both games by itself.
The version from GitHub can also check for a newer Rulix, which makes 1 call to GitHub at every start, and install it by itself. It asks you first.
To change your answers, use the Updates menu at the top of the app. The `-nexus` version never goes online for updates.
After an update it shows what changed, and the Changelog button at the top shows it again.

## How it works

- The Rulix app is where you make rules. It finds your games by itself.
- A small BepInEx mod in each game (SaS1Rulix or SaS2Rulix) runs the rules. Changes in the app reach the running game right away.
- The Examples menu has about 30 ready-made rules to start from, like Second chance, Explosive kills or Double salt.
- On Key Press takes keys, controller buttons and combos like L3+R3. The app warns you when the game, another mod or another rule already uses them.
- Before Damage and Before Death start before it happens, so a rule can change the damage or cancel it.
- Nodes light up when they run, and mistakes are marked on the node that has them.
- Rules are saved in `BepInEx/config/Rulix/rules.json` and also work without the app.
- F8 switches all rules off and on. You can change the key in the config of the mod.

Rules can change your character for real.
Before they start, the mod copies the save of that character to a `Rulix backups` folder and keeps the newest 10 copies of each slot.
On Windows it is in `Documents\Salt and Sanctuary` or `Documents\Salt and Sacrifice`, next to `savedata`. In the Linux version of Salt and Sanctuary it is in `~/.local/share/SaltAndSanctuary`, and on macOS in `~/Library/Application Support/SaltAndSanctuary`.
Copies that an older version made in the game folder are moved there.

## Playing online

Rules only run when everyone has Rulix with the same rules. Otherwise they pause and the app says why.
To get the same rules, choose Share, Copy all rules that are on, and send the code to your friend.
Your friend chooses Share, Paste a code, and Use only these. Other rules stay in the list, switched off.
The game of the host runs them for everyone. In Salt and Sanctuary this needs SaSTogether.
Rules are off during invasions and in the Colosseum.

## Building

App: `cargo build --release`, or `./local_build.sh build` to use the checkouts of sas-parser, sas-ui and xnb-rs next to this folder.

Mods, in `mods/SaS1Rulix` or `mods/SaS2Rulix`:

1. Put the game and BepInEx dlls in `lib`.
2. Write the path of your game folder in `.gamelocation` to copy the mod there after every build.
3. Run `dotnet build -c Release`.

This also copies the mod to `mods/dist`, which the app has built in, so build the mods before the app and commit that folder.
The app and the mods share the version in `Cargo.toml`. Pushing a tag like `v0.2.0` makes a release on GitHub.
Add the changes of a new version to the top of `CHANGELOG.md`. The popup and the GitHub release use it, and the build fails without an entry.
Start a line with `GitHub version: ` to leave it out of the `-nexus` version.

Tests: `./local_build.sh test` for the app and `dotnet run --project mods/tests` for the part of the mods that runs the rules.

## Adding a node

Describe it in `nodes.json`, which the app and both mods share, and add its code in `mods/shared` or `mods/core`.
The mod writes a line in the BepInEx log when a node has no code.
