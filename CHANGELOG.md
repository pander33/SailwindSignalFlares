# Changelog

## 1.0.0
- Initial public release and official `SailwindCoop.ModApi` reference example.
- Added four parachute signal flare colors: **Distress Red**, **Rendezvous Green**, **Illumination White**, and **Warning Amber**.
- Implemented deterministic analytical ascent (`2.35 s`), parachute deployment (`~83–111 m`), wind drift via `Wind.currentWind`, and sea-level quench (`y <= 0.20 m` / `26.5 s` lifetime) with `NaN`/`Infinity` guards.
- Added procedural billboard star glare (`MaterialPropertyBlock`, deterministic render-queue layering, distance-adaptive horizon scaling), distance-culled point lighting, `Refs.shiftingWorld`-parented smoke & spark `ParticleSystem`s, procedural parachute dome + cords, and custom 0-cutoff 3D audio routed through Sailwind's SFX `AudioMixerGroup` with pause handling.
- Integrated `SailwindCoop` (`Protocol 134`) via zero-dependency `ModBridge/CoopModBridge.cs` (`PolicyClientOptional`, `RouteToAllSessionPeers`, pre-teleport-safe `FlarePendingQueue`, P2P-baseline-safe debounced `KeyPreferredColor`, auto-pruned `KeyLastActiveFlare`, and `ToRealPos` / `ToLocalPos` Floating Origin support).
