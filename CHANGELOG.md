# Changelog

## 1.1.2
- Replaced procedural flare audio synthesis with embedded CC0 1.0 real recordings (mono 44.1 kHz 16-bit PCM WAV): two launch variations (tube pop + propellant whoosh), two open-air sky ignition pop variations, and a seamless burning road-flare sizzle loop.
- Added deterministic A/B clip variation and subtle natural pitch jitter per flare so consecutive or simultaneous flares sound organic.
- Added an offline `WavDecoder` and embedded audio verification in `FlareSmoke`.
- No changes to boxed stock, item IDs, prices, controls, or network protocol.

## 1.1.1
- Join or reconnect while a flare is in the air and you see it at its current stage, without a second launch sound. Expired flares and flares from a previous server run do not reappear.
- If the server clock is unavailable, the late-join replay is skipped rather than guessed. Cleaning up an expired flare no longer risks clearing a newer launch.
- No changes to boxed stock, item IDs, prices, controls, or live launch packets. Solo still requires only BepInEx. For multiplayer, update clients and the server to a SailwindCoop build that recognizes Signal Flares 1.1.1. Update any explicit mod version pins as well.

## 1.1.0
- Equipment merchants in the three capitals now sell boxes of eight colour-specific signals. Set a box down and use Activate with a free hand to take one.
- Individual signals can be carried on the belt. Activate or K now consumes a held signal; free launches and colour cycling are gone.
- New saved item types make this a required world mod. Use matching SailwindCoop clients and a server build with consumable support. See the README for migration and backup requirements.
- Multiplayer purchases, withdrawals and use wait for confirmation. Uncertain outcomes require reconciliation instead of automatic retries.

## 1.0.0
- Initial public release and official `SailwindCoop.ModApi` reference example.
- Added four parachute signal flare colors: **Distress Red**, **Rendezvous Green**, **Illumination White**, and **Warning Amber**.
- Implemented deterministic analytical ascent (`2.35 s`), parachute deployment (`~83–111 m`), wind drift via `Wind.currentWind`, and sea-level quench (`y <= 0.20 m` / `26.5 s` lifetime) with `NaN`/`Infinity` guards.
- Added procedural billboard star glare (`MaterialPropertyBlock`, deterministic render-queue layering, distance-adaptive horizon scaling), distance-culled point lighting, `Refs.shiftingWorld`-parented smoke & spark `ParticleSystem`s, procedural parachute dome + cords, and custom 0-cutoff 3D audio routed through Sailwind's SFX `AudioMixerGroup` with pause handling.
- Integrated `SailwindCoop` (`Protocol 134`) via zero-dependency `ModBridge/CoopModBridge.cs` (`PolicyClientOptional`, `RouteToAllSessionPeers`, pre-teleport-safe `FlarePendingQueue`, P2P-baseline-safe debounced `KeyPreferredColor`, auto-pruned `KeyLastActiveFlare`, and `ToRealPos` / `ToLocalPos` Floating Origin support).
