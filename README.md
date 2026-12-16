# Signal Flares for Sailwind

Carry a box of eight signals, share it with your crew, and send a coloured light above the water. Each signal is a single-use inventory item. The box and its remaining supply stay in your save.

## Buy and use a box

1. Visit the **equipment merchant near the fishing hooks** in **Gold Rock City**, **Dragon Cliffs**, or **Fort Aestrin** during shop hours.
2. Choose a box: **red** for distress, **green** for rendezvous, **white** for illumination, or **amber** for warnings. Each box contains eight of the same colour. Buy it like any other shop item. Multiplayer price: **80 local currency units**. Solo uses the shop's price.
3. Put the purchased box on deck or on the ground. With an **empty hand**, look at it and press **Activate** (secondary action) to take one. The count on the box drops by one. You can carry the individual signal on your belt.
4. Hold the individual signal and press **Activate** or **K**. The signal disappears from your hand and the light drifts with the wind. Other crews can see the effect in multiplayer.

You cannot take from unpaid stock, refill an empty box by reloading, or resell these items. **K** no longer creates a free signal. The colour comes from the item, not the old **J** / **Shift+K** selector.

## Install

Back up your world first. Close the game, install **BepInEx 5.x x64**, then put a single copy of `SailwindSignalFlares.dll` in `BepInEx/plugins/SailwindSignalFlares/`. Remove older copies before starting Sailwind. **Solo play does not require SailwindCoop.** Keep the mod installed when loading a save that contains its items.

**Playing together:** everyone, including a Classic host, needs Signal Flares **1.1.0** and a matching SailwindCoop build with the **consumables API**. Unlike 1.0, this is a required world mod. The protocol number alone does not guarantee support. On a dedicated server, update the server build too. Do not put the Unity plugin in the headless server's plugin directory.

### Dedicated server owners

- For an existing pinned world, stop the server. Back up the entire world directory, configuration and plugins. Upgrade all binaries together. If using a mod-sharing catalog or required version list, update the entry to 1.1.0.
- Set `"AddSignalFlaresConsumablesToWorld": true` in the active `server.config.json`, restart, and keep it enabled through the first successful join and save. On a fresh world, enable this flag to require the mod from the first join.
- Removing the flag does **not** remove the saved requirement. To roll back, restore the complete backup and matching binaries together.

### If an action doesn't work

- **No boxes:** check the named stall during opening hours. Stock takes about two minutes to return after a purchase. Check the BepInEx log for a prefab ID conflict if the stalls never appear.
- **No signal:** take one from a paid box, equip that individual item and wait for the cooldown. Pressing **K** with an empty hand or a box won't work.
- **Waiting for confirmation:** the host or server must approve purchases, withdrawals and use. If asked to reconnect, reconnect and check your hand, the box count and your balance before trying again. An unconfirmed request isn't automatically repeated.

## Settings

Edit `BepInEx/config/com.pander33.sailwind.signalflares.cfg` after the first launch.

| Setting | Default | What it changes |
|---|---|---|
| Controls / FireFlareKey | K | Shortcut for a held signal; use None to disable the shortcut |
| General / CooldownSeconds | 1.5 | Minimum interval between uses |
| Visuals / LightIntensityMultiplier | 1.0 | Light cast on decks and waves |
| Audio / FlareVolume | 0.85 | Effect volume |

## Build and verify

Set `SAILWIND_DIR` to your Sailwind installation and `SAILWINDCOOP_DLL` to the updated client DLL for the bridge tests. The plugin itself has no compile-time reference to SailwindCoop.

```powershell
dotnet build SailwindSignalFlares.csproj -c Release -p:DeployToGame=false
dotnet run --project Tools\FlareSmoke\FlareSmoke.csproj -c Release
pwsh -NoProfile -File Tools\pack.ps1
```

[FlareStock](Core/FlareStock.cs) defines fixed prefab IDs 24560–24563 (boxes) and 24564–24567 (singles) in red, green, white, amber order. The catalog uses schema 2 and config fingerprint `0x53460208`. [The soft bridge](ModBridge/Consumables.cs) binds the SailwindCoop extensions at runtime. [Transactions](FlareTransactions.cs) reconcile granted network IDs before displaying a result. The launch payload is a separate visual event, never an item grant.

The headless checks do not run Unity. Before a release, check the following on disposable test worlds:

- Solo: inspect all three stalls and four colours, price, opening hours and restock. Buy a box, take one, save and reload at 7 and 0, and test belt storage and use.
- Classic and dedicated: have two players try the same offer and the last item in the same box. Confirm a single debit or withdrawal and matching inventories. Test use with both controls in one frame, a missing balance, a reconnect during a request, a late join and a server restart.
- Verify that an incompatible client cannot enter a pinned world. Check the opt-in migration and rollback on a copy, never the only save.

[Changelog](CHANGELOG.md) · [MIT license](LICENSE)
