# Changelog

## 1.0.0
- Initial public release and official `SailwindCoop.ModApi` reference example.
- Added four parachute signal flare colors: **Distress Red**, **Rendezvous Green**, **Illumination White**, and **Warning Amber**.
- Implemented deterministic analytical ascent (`2.35 s`) and wind-drifted parachute descent (`26.5 s` total lifetime, sea-level quench at `y <= 0.20 m`).
- Added procedural billboard star glare (distance-adaptive horizon scaling), point lighting, shifting-origin-safe smoke & spark `ParticleSystem`s, procedural parachute canopy, and synthesized 3D audio (`Launch`, `IgnitionPop`, `BurnSizzleLoop`) with zero AssetBundles.
- Integrated `SailwindCoop` (`Protocol 134`) via zero-dependency `ModBridge/CoopModBridge.cs` (`PolicyClientOptional`, cross-bubble `RouteToAllSessionPeers` broadcast, `ScopePlayer` `VisibilityOwnerOnly` color preference persistence, `VisibilityPublic` late-join mid-air flare sync, and `ToRealPos` / `ToLocalPos` Floating Origin support).
