# Signal Flares for Sailwind

Parachute signal flares for **Sailwind** — built as a clean single-DLL BepInEx 5 plugin that works both in **single-player** and seamlessly across **SailwindCoop** multiplayer sessions (LAN/Steam P2P, Embedded Bubble Host, and Dedicated `.NET 10` multi-bubble servers).

This repository also serves as the **official reference example** for third-party modders integrating with **`SailwindCoop.ModApi`** via zero-dependency [`CoopModBridge.cs`](ModBridge/CoopModBridge.cs).

---

## Features

- **Four Maritime Signal Colors:**
  - **Distress Red** — emergency / man overboard / broken mast.
  - **Rendezvous Green** — safe harbor / convoy rallying point.
  - **Illumination White** — extended-range `1.35x` aerial flare for night navigation and reef spotting.
  - **Warning Amber** — squall warning / shoal / hazard nearby.
- **Deterministic Analytical Ballistics (`26.5 s` burn):**
  - Rockets climb to `~85–110 m` in `2.35 s` with aerodynamic drag, pop open a parachute canopy, and drift naturally with `Wind.currentWind` before quenching at sea level or burnout.
- **Cross-Horizon Multiplayer Visibility:**
  - In `SailwindCoop` dedicated multi-bubble worlds, flares travel via `RouteToAllSessionPeers`, making signals fired **2–8 km** away visible across separate ocean bubbles on the night horizon with distance-adaptive star glare.
  - Late-joining or reconnecting crewmates automatically reconstruct active mid-air flares from replicated `ScopePlayer` state even across asynchronous post-join teleports.
- **Zero External Assets:**
  - All meshes, glow textures, particle systems, and 3D sound effects (`Launch`, `IgnitionPop`, `BurnSizzleLoop` with zero-cutoff distance rolloff and game SFX mixer routing) are generated procedurally in C#.

---

## Controls & Configuration

| Action | Default Key | Config Key (`BepInEx/config/com.pander33.sailwind.signalflares.cfg`) |
|---|---|---|
| Fire flare | `K` | `Controls / FireFlareKey` |
| Cycle color | `J` *(or `Shift + K`)* | `Controls / CycleColorKey` |

Additional settings:
- `General / DefaultColor` — starting flare color (`DistressRed`, `RendezvousGreen`, `IlluminationWhite`, `WarningAmber`).
- `General / CooldownSeconds` — minimum firing interval (`1.5 s` default, `0.5..30 s`).
- `Visuals / LightIntensityMultiplier` — point-light intensity scale (`0.1..3.0`).
- `Audio / FlareVolume` — spatial flare audio volume (`0.0..1.0`).

---

## Installation

### Players (Mod Manager — Thunderstore / r2modman)
1. Install **SignalFlares** in r2modman / Thunderstore Mod Manager (depends automatically on `BepInExPack` `5.4.2100`).
2. *(Optional)* Install **SailwindCoop (Protocol 134+)** to see and share flares with other crews.

### Players (Manual BepInEx Zip)
1. Install **BepInEx 5.x (x64)** for Sailwind.
2. Extract the release `SignalFlares-<version>.zip` archive into your Sailwind game folder (places `SailwindSignalFlares.dll` into `BepInEx/plugins/SailwindSignalFlares/`).
3. *(Optional)* Install **SailwindCoop (Protocol 134+)** (`Full` or `Thunderstore` edition) to share flares in multiplayer. Because this mod registers as `ClientOptional`, solo players and even unmodded friends can still play together smoothly.

### Building from Source
1. Set `SAILWIND_DIR` (or override `-p:GameDir=...`) to your Sailwind installation directory if it is not `D:\SteamLibrary\steamapps\common\Sailwind`.
2. Build or deploy:
   ```powershell
   dotnet build SailwindSignalFlares.csproj -c Release
   # Optional: copy directly into BepInEx/plugins/SailwindSignalFlares/
   dotnet build SailwindSignalFlares.csproj -c Release -p:DeployToGame=true
   # Run headless unit & bridge-binding smoke tests:
   dotnet run --project Tools\FlareSmoke\FlareSmoke.csproj -c Release
   # Build release & Thunderstore archives into dist\:
   pwsh -NoProfile -File Tools\pack.ps1
   ```

---

## SailwindCoop `ModApi` Reference Walkthrough

Mod authors can study this repository as a production-hardened template for adding `SailwindCoop` multiplayer sync without creating a hard compile-time dependency on `SailwindCoop.dll`:

1. **Zero Compile-Time Coupling ([`ModBridge/CoopModBridge.cs`](ModBridge/CoopModBridge.cs), [`SignalFlaresPlugin.cs`](SignalFlaresPlugin.cs)):**
   - Declare `[BepInDependency("com.sailwind.coop", BepInDependency.DependencyFlags.SoftDependency)]` and do **not** reference `SailwindCoop.dll` in `.csproj`.
   - Attach your runtime `MonoBehaviour` to a dedicated `DontDestroyOnLoad` + `HideFlags.HideAndDontSave` runner object so `Update()` / `LateUpdate()` / `OnGUI()` remain active even when `HideManagerGameObject = true` is set in `BepInEx.cfg`.
   - Drop `CoopModBridge.cs` from SailwindCoop's `Tools/ModApiSdk/` straight into your project. It binds `Delegate.CreateDelegate` once on startup and transparently falls back to no-op/in-memory behavior when `SailwindCoop` is absent.
2. **Compatibility Policy (`PolicyClientOptional`):**
   - Visual/cosmetic or quality-of-life mods register with `CoopModBridge.PolicyClientOptional`. `SailwindCoop` automatically routes packets and replicated keys only to compatible peers who also have `com.pander33.sailwind.signalflares` at matching `SchemaVersion`.
3. **Cross-Bubble Broadcasting (`RouteToAllSessionPeers`):**
   - For world events that must be seen miles away beyond the local simulation bubble (distress flares, lighthouse beacons, regional weather flares), pass `CoopModBridge.RouteToAllSessionPeers` instead of restricting to `RouteToBubbleMembers`.
4. **Conquering Sailwind's Floating Origin ([`Core/FlareCoords.cs`](Core/FlareCoords.cs), [`Visuals/FlareVisualController.cs`](Visuals/FlareVisualController.cs)):**
   - Never send raw `transform.position` over the wire: each peer's `FloatingOriginManager` shifts independently. Convert outbound open-world coordinates with `FlareCoords.ToReal(...)` (`CoopModBridge.ToRealPos`) and convert back with `FlareCoords.ToLocal(...)` (`CoopModBridge.ToLocalPos`).
   - Parent open-world effect roots to `Refs.shiftingWorld` **and** bind `ParticleSystemSimulationSpace.Custom` to `Refs.shiftingWorld` so world visuals and emitted smoke shift atomically on `FloatingOriginManager` frames without `1000 m` emitter streaks; align camera-facing billboards in `LateUpdate()`.
5. **Pre-Teleport & Baseline-Safe State Sync ([`Core/FlareSessionState.cs`](Core/FlareSessionState.cs)):**
   - Do **not** blindly overwrite missing `OwnerOnly` preferences inside `SessionStarted` with local defaults (in Legacy P2P, baselines may arrive slightly after `SessionStarted` when RTT > 500 ms), and ignore non-baseline self-echoes while local preference changes are pending flush.
   - Defer live/baseline world effects through a pending queue (`FlarePendingQueue`) until loading finishes and post-join teleports settle before evaluating horizon culling or burning deduplication IDs.
   - Actively delete ephemeral `ScopePlayer` keys (`SetState(..., value: null)`) once their lifetime expires (`27.5 s`) — or immediately on reconnect if the local player had disconnected earlier — so burned-out transient events never linger permanently in world saves or join baselines.
6. **Exception & Engine Discipline (`RunGuarded`):**
   - Wrap network handlers, `StateChanged` callbacks, and user triggers in `_coop.RunGuarded(...)`, and enforce explicit `!= null` checks on all `UnityEngine.Object` references (never `?.` or `??`).

---

## License

[MIT](LICENSE)
