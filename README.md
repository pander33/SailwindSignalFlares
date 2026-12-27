<p align="center">
  <img src="https://raw.githubusercontent.com/pander33/SailwindSignalFlares/main/icon.png" alt="Signal Flares for Sailwind" width="112" />
</p>

<h1 align="center">🚨 Signal Flares for Sailwind</h1>

<p align="center">
  <strong>Stock your ship with boxed parachute signal flares — light up the night sky, mark your position, or call for help across the sea.</strong>
</p>

<p align="center">
  <a href="https://github.com/pander33/SailwindSignalFlares/releases/latest"><img src="https://img.shields.io/github/v/release/pander33/SailwindSignalFlares?label=version&color=blue" alt="Version" /></a>
  <a href="https://store.steampowered.com/app/1764530/"><img src="https://img.shields.io/badge/game-Sailwind-1b2838?logo=steam&logoColor=white" alt="Sailwind" /></a>
  <a href="https://github.com/BepInEx/BepInEx/releases"><img src="https://img.shields.io/badge/BepInEx-5.x-orange" alt="BepInEx 5.x" /></a>
  <a href="https://github.com/pander33/SailwindCoop"><img src="https://img.shields.io/badge/play-solo%20%2F%20co--op-2ea44f" alt="Solo and Co-op" /></a>
  <a href="https://github.com/pander33/SailwindSignalFlares/blob/main/LICENSE"><img src="https://img.shields.io/badge/license-MIT-green" alt="MIT License" /></a>
</p>

---

**Signal Flares** adds physical boxes of parachute flares to Sailwind's capital equipment shops. Keep a box stowed on deck, clip a single flare to your belt for emergencies, and send a bright coloured light drifting high above the waves — solo or with other crews in **SailwindCoop**.

---

## ✨ Features

- 🎨 **Four Signal Colours** — Choose **Distress Red**, **Rendezvous Green**, **Illumination White**, or **Warning Amber** depending on the message you want to send.
- 📦 **Physical Boxes of Eight** — Buy colour-coded boxes at capital equipment stalls, store them on deck, and share the supply with your crew.
- 🪢 **Belt-Ready Singles** — Pull a single flare out of a box and carry it on your belt so it's always within reach during a storm or night approach.
- 🪂 **Parachute Drift & Deck Lighting** — Launched flares climb high into the sky, pop a parachute, illuminate nearby decks and waves, and drift naturally with the wind before quenching at sea level.
- 💾 **Saved With Your World** — Boxes, remaining counts, and individual flares persist in your save file.
- ⛵ **Solo & Co-op Ready** — Works in single-player with BepInEx alone, and syncs purchases, boxes, and sky-high launches across crews in **SailwindCoop**.

---

## ⚡ Quick Start

Already installed? Here's how to fire your first flare:

1. Visit the **equipment merchant near the fishing hooks** in **Gold Rock City**, **Dragon Cliffs**, or **Fort Aestrin** during shop hours.
2. Buy a box of flares in the colour you want and set it down on deck or on the ground.
3. With an **empty hand**, look at the box and press **Activate** (secondary action) to take out a single flare.
4. Hold the flare and press **Activate** or <kbd>K</kbd> to launch it into the sky.

---

## 📦 Installation

> **Requirements:** [BepInEx 5 (Windows x64)](https://github.com/BepInEx/BepInEx/releases) is required. [SailwindCoop](https://github.com/pander33/SailwindCoop) is **not** required for solo play.

> 💡 **Back up your save first.** Because flare boxes and singles are saved in your world, keep this mod installed whenever you load a save that contains them.

1. **Close Sailwind.**
2. Install through a Thunderstore mod manager from the [Thunderstore page](https://thunderstore.io/c/sailwind/p/pander33/SignalFlares/), **or** download `SignalFlares-<version>.zip` from [GitHub Releases](https://github.com/pander33/SailwindSignalFlares/releases/latest) for a manual install.
   - *Skip **Source code** — that's not for players.*
3. For a manual install, in Steam right-click **Sailwind** → **Manage** → **Browse local files**.
4. Extract the ZIP into your Sailwind folder (next to `Sailwind.exe`), merging folders when asked.
   - *Updating? Replace the old DLL rather than keeping two copies.*
5. Make sure this file exists, then launch Sailwind:
   ```text
   Sailwind/BepInEx/plugins/SailwindSignalFlares/SailwindSignalFlares.dll
   ```

### 👥 Playing With Friends (SailwindCoop)

- **Solo:** Works out of the box with BepInEx 5 alone.
- **Multiplayer:** Install **Signal Flares 1.1.2** on the host and all guests. Use a matching **SailwindCoop** build that explicitly supports the 1.1.2 boxed flares. Co-op builds that accept only 1.1.0 are not compatible.
- **Dedicated Servers:** Update the server build as well, and see the dedicated server setup section below. *(Do **not** put `SailwindSignalFlares.dll` in the headless server's plugin folder.)*

---

## 🔥 How to Buy & Use Flares

### 🏪 Where to Buy

Signal flare racks are stocked at the **equipment merchant near the fishing hooks** in the three capitals during normal shop hours:

- **Gold Rock City**
- **Dragon Cliffs**
- **Fort Aestrin**

Each box holds **8 single-use flares** of one colour. In multiplayer, a box costs **80** local currency units; in solo play, it uses the shop's local price. Bought stock takes about **2 minutes** to restock.

### 🎨 Flare Colours

| Colour | Typical Use |
| --- | --- |
| 🔴 **Distress Red** | Call for help, mark an emergency, or signal a ship in trouble. |
| 🟢 **Rendezvous Green** | Mark your position for friendly ships or confirm an all-clear. |
| ⚪ **Illumination White** | Cast a wider, brighter light over decks, harbors, and dark seas. |
| 🟠 **Warning Amber** | Warn nearby crews of hazards, shoals, or approaching storms. |

### 🧭 Rules & Tips

- **Carry on your belt:** Individual flares fit on your belt, so you can keep one ready while leaving the rest of the box safely below deck.
- **No unpaid takeaways or reselling:** You can only pull flares from a **purchased** box. Empty boxes cannot be refilled by reloading, and flare boxes/singles cannot be sold back to shops.
- **Upgrading from v1.0?** Pressing <kbd>K</kbd> no longer creates a free flare, and the old <kbd>J</kbd> / <kbd>Shift</kbd>+<kbd>K</kbd> colour-cycling keys have been removed — each flare's colour comes from the box you bought.

---

## 🎮 Controls

| Action | Key / Input |
| --- | --- |
| 📦 Take one flare from a placed box | Look at a purchased box with an **empty hand** and press **Activate** (secondary action) |
| 🚨 Launch a held flare | Hold a single flare and press **Activate** or <kbd>K</kbd> |

---

## 🛠️ Troubleshooting

- **I can't find any flare boxes in the shop**
  Check the **equipment merchant near the fishing hooks** in **Gold Rock City**, **Dragon Cliffs**, or **Fort Aestrin** during daytime shop hours. After buying a box, wait about **2 minutes** for it to restock. If the rack never appears, check `BepInEx/LogOutput.log` for `[SignalFlares] Initialized` or any startup warnings.
- **Pressing <kbd>K</kbd> does nothing**
  Make sure you have taken a **single flare** out of a purchased box, are holding that flare in your hand, and aren't in a menu or on cooldown. Pressing <kbd>K</kbd> with an empty hand or while holding a box will not fire a flare.
- **My purchase or flare launch didn't go through in multiplayer**
  In co-op, the host or server confirms purchases, withdrawals, and launches before updating your inventory. If your connection hiccups and you're asked to reconnect, check your hand, the box count, and your coin balance before trying again — unconfirmed actions aren't automatically retried.
- **Friends can't join or can't see my flares**
  Check that all players have **Signal Flares 1.1.2** and matching **SailwindCoop** builds that support it. If using a dedicated server, update the server build and any pinned mod version too. Do not copy the Unity plugin to the headless server.

Found a bug? Report it on [GitHub Issues](https://github.com/pander33/SailwindSignalFlares/issues) with your Sailwind version, mod version, and `BepInEx/LogOutput.log`.

---

## ⚙️ Advanced & Server Setup

<details>
<summary><strong>🔧 Client Settings (keybind, cooldown, brightness, volume)</strong></summary>

After launching Sailwind once with the mod installed, close the game and edit:

```text
BepInEx/config/com.pander33.sailwind.signalflares.cfg
```

| Setting | Default | What it changes |
| --- | --- | --- |
| `Controls / FireFlareKey` | `K` | Shortcut for launching a held flare (`None` disables the shortcut) |
| `General / CooldownSeconds` | `1.5` | Minimum delay in seconds between firing flares (`0.5`–`30`) |
| `Visuals / LightIntensityMultiplier` | `1.0` | Brightness of the light cast on decks and waves (`0.1`–`3.0`) |
| `Audio / FlareVolume` | `0.85` | Volume of flare launch, pop, and burn sounds (`0.0`–`1.0`) |

Save the file and restart Sailwind.

</details>

<details>
<summary><strong>🖥️ Dedicated Server Owners</strong></summary>

- **Existing worlds:** Stop the server and back up the entire world directory, configuration, and plugins before upgrading. Upgrade the server and all clients together. If you use a mod-sharing catalog or required version list, update Signal Flares to `1.1.2`.
- **Enable consumables on the world:** Set `"AddSignalFlaresConsumablesToWorld": true` in your active `server.config.json`, restart the server, and keep it enabled through the first successful join and save. On a fresh world, enable this flag before the first join to require the mod from the start.
- **No Unity DLL on the server:** Do **not** place `SailwindSignalFlares.dll` in the headless server's plugin folder.
- **Rollback:** Removing the config flag does **not** remove the saved world requirement. To roll back, restore the complete world backup and matching binaries together.

</details>

<details>
<summary><strong>🛠️ Building from Source & Technical Notes</strong></summary>

Set `SAILWIND_DIR` to your Sailwind installation (and `SAILWINDCOOP_DLL` to a matching SailwindCoop client DLL for bridge tests). The plugin itself has no compile-time reference to SailwindCoop.

```powershell
dotnet build SailwindSignalFlares.csproj -c Release -p:DeployToGame=false
# Solo checks require no SailwindCoop DLL:
dotnet run --project Tools\FlareSmoke\FlareSmoke.csproj -c Release -- --solo
# Full checks also load the SailwindCoop DLL:
dotnet run --project Tools\FlareSmoke\FlareSmoke.csproj -c Release
pwsh -NoProfile -File Tools\pack.ps1
```

- [Core/FlareStock.cs](https://github.com/pander33/SailwindSignalFlares/blob/main/Core/FlareStock.cs) defines fixed prefab IDs `24560–24563` (boxes) and `24564–24567` (singles) in red, green, white, amber order (schema `2`, config fingerprint `0x53460208`).
- [ModBridge/Consumables.cs](https://github.com/pander33/SailwindSignalFlares/blob/main/ModBridge/Consumables.cs) binds the SailwindCoop consumables extensions at runtime without a hard assembly dependency.
- [FlareTransactions.cs](https://github.com/pander33/SailwindSignalFlares/blob/main/FlareTransactions.cs) reconciles granted network IDs before displaying a result; the launch payload is a separate visual event, never an item grant.

</details>

---

<p align="center">
  <a href="https://github.com/pander33/SailwindSignalFlares/blob/main/CHANGELOG.md">Changelog</a> · Released under the <a href="https://github.com/pander33/SailwindSignalFlares/blob/main/LICENSE">MIT License</a>.
</p>
