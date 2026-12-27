using System;
using System.Collections.Generic;
using BepInEx.Logging;
using SailwindSignalFlares.Core;
using UnityEngine;

namespace SailwindSignalFlares.Visuals
{
    /// <summary>
    /// Owns active procedural signal flare effects (billboard star glare, point light, smoke & spark
    /// ParticleSystems parented to Refs.shiftingWorld, procedural parachute canopy, and 3D sizzle audio).
    /// Zero per-flare Material allocations and zero AssetBundles required.
    /// </summary>
    public sealed class FlareVisualController : IDisposable
    {
        public const int MaxConcurrentFlares = 24;
        public const float ObserverHorizonCullMeters = 8000f;
        private const float PointLightMaxRangeMeters = 650f;
        private const float SmokeDrainSeconds = 6.0f;

        private static readonly int ColorPropId = Shader.PropertyToID("_Color");

        private sealed class ActiveFlare
        {
            public FlareLaunchData Launch;
            public float AgeSeconds;
            public bool WasParachuteDeployed;
            public bool Extinguished;
            public float ExtinguishedElapsed;
            public float CurrentLuminosity;
            public Transform LastSimSpace;
            public float LastSmokeRate = -1f;
            public float LastSparkRate = -1f;

            public GameObject Root;
            public Transform StarPivot;
            public Transform CoreQuad;
            public Transform HaloQuad;
            public Transform ParachutePivot;
            public MeshRenderer CoreRenderer;
            public MeshRenderer HaloRenderer;
            public MeshRenderer CanopyRenderer;
            public Light FlareLight;
            public ParticleSystem SmokeParticles;
            public ParticleSystem SparkParticles;
            public AudioSource BurnAudio;
        }

        private readonly ManualLogSource _logger;
        private readonly List<ActiveFlare> _flares = new List<ActiveFlare>();

        private Mesh _quadMesh;
        private Mesh _canopyMesh;
        private Texture2D _coreTex;
        private Texture2D _haloTex;
        private Texture2D _smokeTex;
        private Shader _spriteShader;
        private Material _coreMaterial;
        private Material _haloMaterial;
        private Material _canopyMaterial;
        private Material _smokeMaterial;
        private Material _sparkMaterial;
        private MaterialPropertyBlock _propBlock;
        private AnimationCurve _smokeSizeCurve;
        private Gradient _smokeColorGradient;
        private Gradient _sparkColorGradient;
        private bool _assetsInitialized;
        private bool _disposed;

        public FlareVisualController(ManualLogSource logger)
        {
            _logger = logger;
        }

        public int ActiveCount => _flares.Count;

        public bool SpawnFlare(
            in FlareLaunchData launch,
            float initialAgeSeconds,
            bool playLaunchSound,
            float audioVolume,
            float lightIntensityMultiplier)
        {
            if (_disposed) return false;
            if (initialAgeSeconds >= FlareBallistics.TotalDurationSeconds)
                return true;

            EnsureSharedAssets();
            if (_spriteShader == null || _quadMesh == null)
                return false;

            FlareKinematicsSample initialSample = FlareBallistics.Evaluate(launch, Mathf.Max(0f, initialAgeSeconds));
            if (initialSample.ExpiredOrQuenched)
                return true;

            Vector3 initialLocalPos = FlareCoords.ToLocal(FlareCoords.ToUnity(initialSample.RealPosition));
            Camera cam = FlareCoords.ResolveActiveCamera();
            if (cam != null && (cam.transform.position - initialLocalPos).sqrMagnitude > ObserverHorizonCullMeters * ObserverHorizonCullMeters)
                return false;

            EnsureCapacity();

            ActiveFlare flare = BuildFlareObject(launch, initialAgeSeconds, initialLocalPos, initialSample, audioVolume, lightIntensityMultiplier);
            if (flare == null)
                return false;

            _flares.Add(flare);

            if (playLaunchSound && initialAgeSeconds < 0.35f)
            {
                Vector3 muzzleLocal = FlareCoords.ToLocal(FlareCoords.ToUnity(launch.OriginReal));
                float launchPitch = FlareAudio.ComputeNaturalPitch(launch.FlareUid, 0u, 0.05f);
                FlareAudio.PlayOneShot3D(
                    FlareAudio.GetLaunchClip(launch.FlareUid),
                    muzzleLocal,
                    audioVolume * 0.90f,
                    minDistance: 6f,
                    maxDistance: 220f,
                    pitch: launchPitch);
            }
            return true;
        }

        public void Tick(float dt, float audioVolume, float lightIntensityMultiplier)
        {
            if (_disposed || _flares.Count == 0)
                return;

            Camera cam = FlareCoords.ResolveActiveCamera();
            Transform simSpace = Refs.shiftingWorld;
            bool worldPaused = Time.timeScale <= 0.0001f;

            for (int i = _flares.Count - 1; i >= 0; i--)
            {
                ActiveFlare flare = _flares[i];
                if (flare.Root == null)
                {
                    _flares.RemoveAt(i);
                    continue;
                }

                // Keep Root parented inside Refs.shiftingWorld so origin shifts move Root + simulation space atomically
                if (simSpace != null && flare.Root.transform.parent != simSpace)
                    flare.Root.transform.SetParent(simSpace, worldPositionStays: true);

                if (flare.Extinguished)
                {
                    SyncSimulationSpaceIfChanged(flare, simSpace);
                    flare.ExtinguishedElapsed += dt;
                    if (flare.ExtinguishedElapsed >= SmokeDrainSeconds)
                    {
                        DestroyFlareObject(flare);
                        _flares.RemoveAt(i);
                    }
                    continue;
                }

                flare.AgeSeconds += dt;
                FlareKinematicsSample sample = FlareBallistics.Evaluate(flare.Launch, flare.AgeSeconds);
                Vector3 localPos = FlareCoords.ToLocal(FlareCoords.ToUnity(sample.RealPosition));
                flare.Root.transform.position = localPos;
                flare.CurrentLuminosity = sample.Luminosity;

                if (sample.ExpiredOrQuenched)
                {
                    ExtinguishFlare(flare);
                    continue;
                }

                bool deployedThisFrame = sample.ParachuteDeployed && !flare.WasParachuteDeployed;
                flare.WasParachuteDeployed = sample.ParachuteDeployed;

                if (deployedThisFrame)
                {
                    if (flare.ParachutePivot != null)
                        flare.ParachutePivot.gameObject.SetActive(true);
                    float popPitch = FlareAudio.ComputeNaturalPitch(flare.Launch.FlareUid, 1u, 0.06f);
                    FlareAudio.PlayOneShot3D(
                        FlareAudio.GetIgnitionPopClip(flare.Launch.FlareUid),
                        localPos,
                        audioVolume * 0.85f,
                        minDistance: 10f,
                        maxDistance: 350f,
                        pitch: popPitch);
                }

                UpdateFlareSimulation(flare, sample, localPos, cam, simSpace, audioVolume, lightIntensityMultiplier, worldPaused);
            }
        }

        public void LateTick()
        {
            if (_disposed || _flares.Count == 0)
                return;

            Camera cam = FlareCoords.ResolveActiveCamera();
            if (cam == null) return;

            Quaternion camRot = cam.transform.rotation;
            Vector3 camPos = cam.transform.position;

            for (int i = 0; i < _flares.Count; i++)
            {
                ActiveFlare flare = _flares[i];
                if (flare.Extinguished || flare.Root == null)
                    continue;

                if (flare.StarPivot != null)
                    flare.StarPivot.rotation = camRot;

                float camDist = Vector3.Distance(camPos, flare.Root.transform.position);
                float lum = flare.CurrentLuminosity;
                float distanceScale = Mathf.Clamp(0.55f + camDist * 0.0085f, 0.55f, 32f);

                if (flare.CoreQuad != null)
                {
                    float s = distanceScale * (0.45f + 0.25f * lum);
                    flare.CoreQuad.localScale = new Vector3(s, s, 1f);
                }
                if (flare.HaloQuad != null)
                {
                    float s = distanceScale * (1.85f + 0.65f * lum);
                    flare.HaloQuad.localScale = new Vector3(s, s, 1f);
                }

                if (flare.FlareLight != null)
                    flare.FlareLight.enabled = camDist <= PointLightMaxRangeMeters && lum > 0.001f;
            }
        }

        public void ClearAll()
        {
            for (int i = _flares.Count - 1; i >= 0; i--)
                DestroyFlareObject(_flares[i]);
            _flares.Clear();
        }

        public void PauseActiveAudio()
        {
            if (_disposed || _flares.Count == 0)
                return;

            for (int i = 0; i < _flares.Count; i++)
            {
                ActiveFlare flare = _flares[i];
                if (flare.BurnAudio != null)
                {
                    if (flare.BurnAudio.isPlaying)
                        flare.BurnAudio.Pause();
                    flare.BurnAudio.volume = 0f;
                }
            }
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            ClearAll();

            DestroyAsset(ref _quadMesh);
            DestroyAsset(ref _canopyMesh);
            DestroyAsset(ref _coreTex);
            DestroyAsset(ref _haloTex);
            DestroyAsset(ref _smokeTex);
            DestroyAsset(ref _coreMaterial);
            DestroyAsset(ref _haloMaterial);
            DestroyAsset(ref _canopyMaterial);
            DestroyAsset(ref _smokeMaterial);
            DestroyAsset(ref _sparkMaterial);
            _assetsInitialized = false;
        }

        private void EnsureCapacity()
        {
            while (_flares.Count >= MaxConcurrentFlares)
            {
                int victimIndex = -1;
                for (int i = 0; i < _flares.Count; i++)
                {
                    if (_flares[i].Extinguished)
                    {
                        victimIndex = i;
                        break;
                    }
                }
                if (victimIndex < 0) victimIndex = 0;

                DestroyFlareObject(_flares[victimIndex]);
                _flares.RemoveAt(victimIndex);
            }
        }

        private ActiveFlare BuildFlareObject(
            in FlareLaunchData launch,
            float initialAge,
            Vector3 initialLocalPos,
            in FlareKinematicsSample initialSample,
            float audioVolume,
            float lightIntensityMultiplier)
        {
            GameObject root = null;
            try
            {
                root = new GameObject("SignalFlare_" + launch.FlareUid);
                Transform simSpace = Refs.shiftingWorld;
                if (simSpace != null)
                    root.transform.SetParent(simSpace, worldPositionStays: false);
                root.transform.position = initialLocalPos;

                FlareRgb primaryRgb = FlarePalette.PrimaryRgb(launch.Color);
                Color primaryColor = new Color(primaryRgb.R, primaryRgb.G, primaryRgb.B, 1f);
                FlareRgb hotRgb = FlarePalette.HotCoreRgb(launch.Color);
                Color hotColor = new Color(hotRgb.R, hotRgb.G, hotRgb.B, 1f);

                // Camera-facing billboard pivot for crisp long-range visibility
                var starPivot = new GameObject("FlareStarPivot");
                starPivot.transform.SetParent(root.transform, false);

                GameObject haloObj = BuildQuadChild("Halo", starPivot.transform, _haloMaterial, 1.85f, sortingOrder: 1, Vector3.zero, out MeshRenderer haloRenderer);
                GameObject coreObj = BuildQuadChild("Core", starPivot.transform, _coreMaterial, 0.45f, sortingOrder: 2, new Vector3(0f, 0f, -0.02f), out MeshRenderer coreRenderer);

                // Procedural parachute canopy + cords suspended 1.8m above the burning magnesium star
                var paraPivot = new GameObject("ParachutePivot");
                paraPivot.transform.SetParent(root.transform, false);
                paraPivot.transform.localPosition = new Vector3(0f, 1.80f, 0f);
                paraPivot.SetActive(initialSample.ParachuteDeployed);

                MeshRenderer canopyRenderer = null;
                if (_canopyMesh != null && _canopyMaterial != null)
                {
                    var canopyGo = new GameObject("Canopy");
                    canopyGo.transform.SetParent(paraPivot.transform, false);
                    canopyGo.AddComponent<MeshFilter>().sharedMesh = _canopyMesh;
                    canopyRenderer = canopyGo.AddComponent<MeshRenderer>();
                    canopyRenderer.sharedMaterial = _canopyMaterial;
                    canopyRenderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
                    canopyRenderer.receiveShadows = false;
                }

                // Point light illuminating nearby deck & waves (distance-culled in LateTick)
                var lightGo = new GameObject("FlareLight");
                lightGo.transform.SetParent(root.transform, false);
                Light light = lightGo.AddComponent<Light>();
                light.type = LightType.Point;
                light.shadows = LightShadows.None;
                light.color = primaryColor;
                light.range = 165f * FlarePalette.LightRangeMultiplier(launch.Color);
                light.intensity = initialSample.Luminosity * 3.2f * Mathf.Clamp(lightIntensityMultiplier, 0.1f, 3.0f);

                ParticleSystem smokePs = CreateSmokeSystem(root.transform, primaryColor);
                ParticleSystem sparkPs = CreateSparkSystem(root.transform, hotColor);

                AudioSource burnAudio = root.AddComponent<AudioSource>();
                burnAudio.loop = true;
                burnAudio.playOnAwake = false;
                burnAudio.pitch = FlareAudio.ComputeNaturalPitch(launch.FlareUid, 2u, 0.04f);
                FlareAudio.Configure3DAudioSource(burnAudio, minDistance: 8f, maxDistance: 260f);
                burnAudio.volume = 0f;

                var active = new ActiveFlare
                {
                    Launch = launch,
                    AgeSeconds = Mathf.Max(0f, initialAge),
                    WasParachuteDeployed = initialSample.ParachuteDeployed,
                    CurrentLuminosity = initialSample.Luminosity,
                    Root = root,
                    StarPivot = starPivot.transform,
                    CoreQuad = coreObj.transform,
                    HaloQuad = haloObj.transform,
                    ParachutePivot = paraPivot.transform,
                    CoreRenderer = coreRenderer,
                    HaloRenderer = haloRenderer,
                    CanopyRenderer = canopyRenderer,
                    FlareLight = light,
                    SmokeParticles = smokePs,
                    SparkParticles = sparkPs,
                    BurnAudio = burnAudio,
                };

                SyncSimulationSpaceIfChanged(active, simSpace);
                if (smokePs != null) smokePs.Play();
                if (sparkPs != null) sparkPs.Play();

                Camera cam = FlareCoords.ResolveActiveCamera();
                UpdateFlareSimulation(active, initialSample, initialLocalPos, cam, simSpace, audioVolume, lightIntensityMultiplier, Time.timeScale <= 0.0001f);
                if (cam != null)
                {
                    active.StarPivot.rotation = cam.transform.rotation;
                    float camDist = Vector3.Distance(cam.transform.position, initialLocalPos);
                    if (active.FlareLight != null)
                        active.FlareLight.enabled = camDist <= PointLightMaxRangeMeters && initialSample.Luminosity > 0.001f;
                }
                return active;
            }
            catch (Exception ex)
            {
                if (root != null)
                    UnityEngine.Object.Destroy(root);
                if (_logger != null)
                    _logger.LogWarning("[SignalFlares] Failed to build flare visuals: " + ex.Message);
                return null;
            }
        }

        private void UpdateFlareSimulation(
            ActiveFlare flare,
            in FlareKinematicsSample sample,
            Vector3 localPos,
            Camera cam,
            Transform simSpace,
            float audioVolume,
            float lightIntensityMultiplier,
            bool worldPaused)
        {
            float lum = sample.Luminosity;
            float camDist = cam != null ? Vector3.Distance(cam.transform.position, localPos) : 60f;
            float distanceScale = Mathf.Clamp(0.55f + camDist * 0.0085f, 0.55f, 32f);

            if (flare.CoreQuad != null)
            {
                float s = distanceScale * (0.45f + 0.25f * lum);
                flare.CoreQuad.localScale = new Vector3(s, s, 1f);
            }
            if (flare.HaloQuad != null)
            {
                float s = distanceScale * (1.85f + 0.65f * lum);
                flare.HaloQuad.localScale = new Vector3(s, s, 1f);
            }

            FlareRgb primaryRgb = FlarePalette.PrimaryRgb(flare.Launch.Color);
            FlareRgb hotRgb = FlarePalette.HotCoreRgb(flare.Launch.Color);
            float alpha = Mathf.Clamp01(lum * 1.1f);

            ApplyRendererColor(flare.CoreRenderer, new Color(hotRgb.R, hotRgb.G, hotRgb.B, alpha));
            ApplyRendererColor(flare.HaloRenderer, new Color(primaryRgb.R, primaryRgb.G, primaryRgb.B, Mathf.Clamp01(alpha * 0.65f)));

            if (flare.CanopyRenderer != null && flare.ParachutePivot != null)
            {
                float swayAngle = sample.ParachuteDeployed
                    ? Mathf.Sin((flare.AgeSeconds - FlareBallistics.AscentDurationSeconds) * 2.1f + (flare.Launch.FlareUid % 628u) * 0.01f) * 6.5f
                    : 0f;
                flare.ParachutePivot.localRotation = Quaternion.Euler(swayAngle, 0f, swayAngle * 0.6f);

                float glowMix = Mathf.Clamp01(lum * 0.45f);
                ApplyRendererColor(flare.CanopyRenderer, new Color(
                    Mathf.Lerp(0.76f, primaryRgb.R, glowMix),
                    Mathf.Lerp(0.70f, primaryRgb.G, glowMix),
                    Mathf.Lerp(0.58f, primaryRgb.B, glowMix),
                    0.92f));
            }

            if (flare.FlareLight != null)
            {
                flare.FlareLight.enabled = camDist <= PointLightMaxRangeMeters && lum > 0.001f;
                if (flare.FlareLight.enabled)
                    flare.FlareLight.intensity = lum * 3.2f * Mathf.Clamp(lightIntensityMultiplier, 0.1f, 3.0f);
            }

            SyncSimulationSpaceIfChanged(flare, simSpace);

            if (flare.SmokeParticles != null)
            {
                float targetSmokeRate = 22f * sample.SmokeRateMultiplier;
                if (Mathf.Abs(targetSmokeRate - flare.LastSmokeRate) > 0.05f)
                {
                    flare.LastSmokeRate = targetSmokeRate;
                    var emission = flare.SmokeParticles.emission;
                    emission.rateOverTime = new ParticleSystem.MinMaxCurve(targetSmokeRate);
                }
            }

            if (flare.SparkParticles != null)
            {
                float targetSparkRate = Mathf.Round((lum > 0.4f ? 18f * Mathf.Clamp01(lum) : 6f) * 2f) * 0.5f;
                if (Mathf.Abs(targetSparkRate - flare.LastSparkRate) >= 1.0f)
                {
                    flare.LastSparkRate = targetSparkRate;
                    var emission = flare.SparkParticles.emission;
                    emission.rateOverTime = new ParticleSystem.MinMaxCurve(targetSparkRate);
                }
            }

            if (flare.BurnAudio != null)
            {
                if (worldPaused || !sample.ParachuteDeployed)
                {
                    if (flare.BurnAudio.isPlaying)
                        flare.BurnAudio.Pause();
                    flare.BurnAudio.volume = 0f;
                }
                else
                {
                    if (flare.BurnAudio.clip == null && FlareAudio.BurnSizzleLoopClip != null)
                        flare.BurnAudio.clip = FlareAudio.BurnSizzleLoopClip;

                    if (flare.BurnAudio.outputAudioMixerGroup == null)
                    {
                        var mixer = FlareAudio.ResolveWorldSfxMixerGroup();
                        if (mixer != null)
                            flare.BurnAudio.outputAudioMixerGroup = mixer;
                    }

                    flare.BurnAudio.volume = Mathf.Clamp01(audioVolume) * 0.55f * Mathf.Clamp01(lum);
                    if (flare.BurnAudio.clip != null && !flare.BurnAudio.isPlaying)
                    {
                        if (flare.BurnAudio.timeSamples > 0)
                            flare.BurnAudio.UnPause();
                        else
                            flare.BurnAudio.Play();
                    }
                }
            }
        }

        private void ApplyRendererColor(MeshRenderer renderer, Color color)
        {
            if (renderer == null || _propBlock == null)
                return;

            _propBlock.Clear();
            _propBlock.SetColor(ColorPropId, color);
            renderer.SetPropertyBlock(_propBlock);
        }

        private static void ExtinguishFlare(ActiveFlare flare)
        {
            flare.Extinguished = true;
            flare.ExtinguishedElapsed = 0f;
            flare.CurrentLuminosity = 0f;

            if (flare.FlareLight != null)
                flare.FlareLight.enabled = false;
            if (flare.CoreRenderer != null)
                flare.CoreRenderer.enabled = false;
            if (flare.HaloRenderer != null)
                flare.HaloRenderer.enabled = false;
            if (flare.ParachutePivot != null)
                flare.ParachutePivot.gameObject.SetActive(false);

            if (flare.SmokeParticles != null)
                flare.SmokeParticles.Stop(withChildren: false, ParticleSystemStopBehavior.StopEmitting);
            if (flare.SparkParticles != null)
                flare.SparkParticles.Stop(withChildren: false, ParticleSystemStopBehavior.StopEmitting);
            if (flare.BurnAudio != null && flare.BurnAudio.isPlaying)
                flare.BurnAudio.Stop();
        }

        private static void DestroyFlareObject(ActiveFlare flare)
        {
            if (flare == null) return;
            if (flare.Root != null)
            {
                UnityEngine.Object.Destroy(flare.Root);
                flare.Root = null;
            }
        }

        private GameObject BuildQuadChild(
            string name,
            Transform parent,
            Material mat,
            float scale,
            int sortingOrder,
            Vector3 localPos,
            out MeshRenderer renderer)
        {
            var go = new GameObject(name);
            go.transform.SetParent(parent, false);
            go.transform.localPosition = localPos;
            go.transform.localScale = new Vector3(scale, scale, 1f);
            go.AddComponent<MeshFilter>().sharedMesh = _quadMesh;
            renderer = go.AddComponent<MeshRenderer>();
            if (mat != null)
                renderer.sharedMaterial = mat;
            renderer.sortingOrder = sortingOrder;
            renderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            renderer.receiveShadows = false;
            return go;
        }

        private ParticleSystem CreateSmokeSystem(Transform parent, Color tint)
        {
            var go = new GameObject("FlareSmoke");
            go.transform.SetParent(parent, false);

            ParticleSystem ps = go.AddComponent<ParticleSystem>();
            var main = ps.main;
            main.playOnAwake = false;
            main.simulationSpace = ParticleSystemSimulationSpace.World;
            main.loop = true;
            main.duration = 2.0f;
            main.startLifetime = new ParticleSystem.MinMaxCurve(4.2f, 5.8f);
            main.startSpeed = new ParticleSystem.MinMaxCurve(0.25f, 0.70f);
            main.startSize = new ParticleSystem.MinMaxCurve(0.85f, 1.45f);
            main.startColor = new ParticleSystem.MinMaxGradient(new Color(
                Mathf.Lerp(0.76f, tint.r, 0.22f),
                Mathf.Lerp(0.78f, tint.g, 0.22f),
                Mathf.Lerp(0.80f, tint.b, 0.22f),
                0.38f));
            main.gravityModifier = new ParticleSystem.MinMaxCurve(-0.08f);
            main.maxParticles = 180;

            var emission = ps.emission;
            emission.enabled = true;
            emission.rateOverTime = new ParticleSystem.MinMaxCurve(22f);

            var shape = ps.shape;
            shape.enabled = true;
            shape.shapeType = ParticleSystemShapeType.Sphere;
            shape.radius = 0.22f;

            var sizeOverLife = ps.sizeOverLifetime;
            sizeOverLife.enabled = true;
            sizeOverLife.size = new ParticleSystem.MinMaxCurve(1f, _smokeSizeCurve);

            var colOverLife = ps.colorOverLifetime;
            colOverLife.enabled = true;
            colOverLife.color = new ParticleSystem.MinMaxGradient(_smokeColorGradient);

            var renderer = go.GetComponent<ParticleSystemRenderer>();
            if (renderer != null)
            {
                if (_smokeMaterial != null)
                    renderer.sharedMaterial = _smokeMaterial;
                renderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
                renderer.receiveShadows = false;
            }
            return ps;
        }

        private ParticleSystem CreateSparkSystem(Transform parent, Color tint)
        {
            var go = new GameObject("FlareSparks");
            go.transform.SetParent(parent, false);

            ParticleSystem ps = go.AddComponent<ParticleSystem>();
            var main = ps.main;
            main.playOnAwake = false;
            main.simulationSpace = ParticleSystemSimulationSpace.World;
            main.loop = true;
            main.duration = 1.0f;
            main.startLifetime = new ParticleSystem.MinMaxCurve(0.45f, 0.90f);
            main.startSpeed = new ParticleSystem.MinMaxCurve(1.4f, 3.4f);
            main.startSize = new ParticleSystem.MinMaxCurve(0.14f, 0.28f);
            main.startColor = new ParticleSystem.MinMaxGradient(tint);
            main.gravityModifier = new ParticleSystem.MinMaxCurve(0.55f);
            main.maxParticles = 48;

            var emission = ps.emission;
            emission.enabled = true;
            emission.rateOverTime = new ParticleSystem.MinMaxCurve(16f);

            var shape = ps.shape;
            shape.enabled = true;
            shape.shapeType = ParticleSystemShapeType.Sphere;
            shape.radius = 0.08f;

            var colOverLife = ps.colorOverLifetime;
            colOverLife.enabled = true;
            colOverLife.color = new ParticleSystem.MinMaxGradient(_sparkColorGradient);

            var renderer = go.GetComponent<ParticleSystemRenderer>();
            if (renderer != null)
            {
                if (_sparkMaterial != null)
                    renderer.sharedMaterial = _sparkMaterial;
                renderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
                renderer.receiveShadows = false;
            }
            return ps;
        }

        private static void SyncSimulationSpaceIfChanged(ActiveFlare flare, Transform simSpace)
        {
            if (flare.LastSimSpace == simSpace)
                return;

            flare.LastSimSpace = simSpace;
            ApplySimSpace(flare.SmokeParticles, simSpace);
            ApplySimSpace(flare.SparkParticles, simSpace);
        }

        private static void ApplySimSpace(ParticleSystem ps, Transform simSpace)
        {
            if (ps == null) return;
            var main = ps.main;
            if (simSpace != null)
            {
                if (main.simulationSpace != ParticleSystemSimulationSpace.Custom || main.customSimulationSpace != simSpace)
                {
                    if (ps.particleCount > 0)
                        ps.Clear(true);
                    main.simulationSpace = ParticleSystemSimulationSpace.Custom;
                    main.customSimulationSpace = simSpace;
                }
            }
            else if (main.simulationSpace != ParticleSystemSimulationSpace.World)
            {
                if (ps.particleCount > 0)
                    ps.Clear(true);
                main.simulationSpace = ParticleSystemSimulationSpace.World;
                main.customSimulationSpace = null;
            }
        }

        private void EnsureSharedAssets()
        {
            if (_assetsInitialized && _quadMesh != null && _coreMaterial != null && _haloMaterial != null)
                return;

            _spriteShader = Shader.Find("Sprites/Default");
            if (_spriteShader == null)
                _spriteShader = Shader.Find("Particles/Standard Unlit");
            if (_spriteShader == null)
                return;

            _propBlock = _propBlock ?? new MaterialPropertyBlock();

            if (_smokeSizeCurve == null)
            {
                _smokeSizeCurve = new AnimationCurve(
                    new Keyframe(0f, 0.85f),
                    new Keyframe(1f, 3.6f));
            }
            if (_smokeColorGradient == null)
            {
                _smokeColorGradient = new Gradient();
                _smokeColorGradient.SetKeys(
                    new[] { new GradientColorKey(Color.white, 0f), new GradientColorKey(Color.white, 1f) },
                    new[]
                    {
                        new GradientAlphaKey(0f, 0f),
                        new GradientAlphaKey(0.85f, 0.14f),
                        new GradientAlphaKey(0f, 1f),
                    });
            }
            if (_sparkColorGradient == null)
            {
                _sparkColorGradient = new Gradient();
                _sparkColorGradient.SetKeys(
                    new[] { new GradientColorKey(Color.white, 0f), new GradientColorKey(Color.white, 1f) },
                    new[] { new GradientAlphaKey(1f, 0f), new GradientAlphaKey(0f, 1f) });
            }

            if (_quadMesh == null) _quadMesh = CreateUnitQuadMesh();
            if (_canopyMesh == null) _canopyMesh = CreateCanopyMesh();
            if (_coreTex == null) _coreTex = CreateRadialGlowTexture(64, sharpness: 3.4f);
            if (_haloTex == null) _haloTex = CreateRadialGlowTexture(64, sharpness: 1.55f);
            if (_smokeTex == null) _smokeTex = CreateRadialGlowTexture(32, sharpness: 1.35f);

            if (_coreMaterial == null) _coreMaterial = CreateSpriteMaterial(_coreTex, Color.white, renderQueue: 3001);
            if (_haloMaterial == null) _haloMaterial = CreateSpriteMaterial(_haloTex, Color.white, renderQueue: 3000);
            if (_canopyMaterial == null) _canopyMaterial = CreateSpriteMaterial(null, Color.white, renderQueue: 2999);
            if (_smokeMaterial == null) _smokeMaterial = CreateSpriteMaterial(_smokeTex, Color.white, renderQueue: 3000);
            if (_sparkMaterial == null) _sparkMaterial = CreateSpriteMaterial(_coreTex, Color.white, renderQueue: 3001);

            _assetsInitialized = _quadMesh != null && _coreMaterial != null && _haloMaterial != null;
        }

        private Material CreateSpriteMaterial(Texture2D tex, Color color, int renderQueue)
        {
            if (_spriteShader == null) return null;

            var mat = new Material(_spriteShader)
            {
                hideFlags = HideFlags.HideAndDontSave,
                color = color,
                mainTexture = tex != null ? (Texture)tex : Texture2D.whiteTexture,
            };

            if (string.Equals(_spriteShader.name, "Particles/Standard Unlit", StringComparison.Ordinal))
            {
                mat.SetFloat("_Mode", 2f);
                mat.SetInt("_SrcBlend", (int)UnityEngine.Rendering.BlendMode.SrcAlpha);
                mat.SetInt("_DstBlend", (int)UnityEngine.Rendering.BlendMode.OneMinusSrcAlpha);
                mat.SetInt("_Cull", (int)UnityEngine.Rendering.CullMode.Off);
                mat.SetInt("_ZWrite", 0);
                mat.EnableKeyword("_ALPHABLEND_ON");
                mat.DisableKeyword("_ALPHATEST_ON");
                mat.DisableKeyword("_ALPHAPREMULTIPLY_ON");
                mat.DisableKeyword("_ALPHAMODULATE_ON");
            }
            mat.renderQueue = renderQueue;
            return mat;
        }

        private static Mesh CreateUnitQuadMesh()
        {
            var mesh = new Mesh
            {
                name = "SignalFlareQuad",
                hideFlags = HideFlags.HideAndDontSave,
            };
            mesh.vertices = new[]
            {
                new Vector3(-0.5f, -0.5f, 0f),
                new Vector3(0.5f, -0.5f, 0f),
                new Vector3(0.5f, 0.5f, 0f),
                new Vector3(-0.5f, 0.5f, 0f),
            };
            mesh.uv = new[]
            {
                new Vector2(0f, 0f),
                new Vector2(1f, 0f),
                new Vector2(1f, 1f),
                new Vector2(0f, 1f),
            };
            mesh.colors = new[]
            {
                Color.white,
                Color.white,
                Color.white,
                Color.white,
            };
            // Clockwise front-facing triangles toward -Z (viewer) when aligned to camera rotation
            mesh.triangles = new[] { 0, 2, 1, 0, 3, 2 };
            mesh.RecalculateNormals();
            mesh.bounds = new Bounds(Vector3.zero, new Vector3(4f, 4f, 4f));
            return mesh;
        }

        private static Mesh CreateCanopyMesh()
        {
            const int segments = 10;
            const float radius = 1.15f;
            const float height = 0.62f;
            const int cordCount = 4;
            const float cordHalfWidth = 0.015f;
            const float cordBottomY = -1.75f;

            var mesh = new Mesh
            {
                name = "SignalFlareParachuteCanopy",
                hideFlags = HideFlags.HideAndDontSave,
            };

            int domeVerts = 1 + segments;
            int totalVerts = domeVerts + cordCount * 4;
            var verts = new Vector3[totalVerts];
            var uvs = new Vector2[totalVerts];
            var colors = new Color[totalVerts];

            verts[0] = new Vector3(0f, height, 0f);
            uvs[0] = new Vector2(0.5f, 1f);
            colors[0] = Color.white;
            for (int i = 0; i < segments; i++)
            {
                float angle = (i / (float)segments) * Mathf.PI * 2f;
                verts[1 + i] = new Vector3(Mathf.Cos(angle) * radius, 0f, Mathf.Sin(angle) * radius);
                uvs[1 + i] = new Vector2(i / (float)segments, 0f);
                colors[1 + i] = Color.white;
            }

            // 4 suspension cords connecting rim points down toward the flare body
            Color cordColor = new Color(0.85f, 0.82f, 0.76f, 0.72f);
            for (int c = 0; c < cordCount; c++)
            {
                float angle = (c / (float)cordCount) * Mathf.PI * 2f;
                Vector3 top = new Vector3(Mathf.Cos(angle) * radius * 0.92f, 0.02f, Mathf.Sin(angle) * radius * 0.92f);
                Vector3 bot = new Vector3(0f, cordBottomY, 0f);
                Vector3 side = new Vector3(-Mathf.Sin(angle), 0f, Mathf.Cos(angle)) * cordHalfWidth;

                int vBase = domeVerts + c * 4;
                verts[vBase + 0] = bot - side;
                verts[vBase + 1] = bot + side;
                verts[vBase + 2] = top + side;
                verts[vBase + 3] = top - side;
                uvs[vBase + 0] = new Vector2(0f, 0f);
                uvs[vBase + 1] = new Vector2(1f, 0f);
                uvs[vBase + 2] = new Vector2(1f, 1f);
                uvs[vBase + 3] = new Vector2(0f, 1f);
                colors[vBase + 0] = cordColor;
                colors[vBase + 1] = cordColor;
                colors[vBase + 2] = cordColor;
                colors[vBase + 3] = cordColor;
            }

            var tris = new int[segments * 3 + cordCount * 6];
            for (int i = 0; i < segments; i++)
            {
                int next = (i + 1) % segments;
                tris[i * 3 + 0] = 0;
                tris[i * 3 + 1] = 1 + next;
                tris[i * 3 + 2] = 1 + i;
            }

            for (int c = 0; c < cordCount; c++)
            {
                int vBase = domeVerts + c * 4;
                int tBase = segments * 3 + c * 6;
                tris[tBase + 0] = vBase + 0;
                tris[tBase + 1] = vBase + 2;
                tris[tBase + 2] = vBase + 1;
                tris[tBase + 3] = vBase + 0;
                tris[tBase + 4] = vBase + 3;
                tris[tBase + 5] = vBase + 2;
            }

            mesh.vertices = verts;
            mesh.uv = uvs;
            mesh.colors = colors;
            mesh.triangles = tris;
            mesh.RecalculateNormals();
            mesh.bounds = new Bounds(new Vector3(0f, -0.55f, 0f), new Vector3(radius * 2.5f, 2.8f, radius * 2.5f));
            return mesh;
        }

        private static Texture2D CreateRadialGlowTexture(int size, float sharpness)
        {
            var tex = new Texture2D(size, size, TextureFormat.RGBA32, false)
            {
                hideFlags = HideFlags.HideAndDontSave,
                wrapMode = TextureWrapMode.Clamp,
                filterMode = FilterMode.Bilinear,
            };
            float half = (size - 1) * 0.5f;
            Color[] pixels = new Color[size * size];

            for (int y = 0; y < size; y++)
            {
                float dy = (y - half) / half;
                for (int x = 0; x < size; x++)
                {
                    float dx = (x - half) / half;
                    float r = Mathf.Sqrt(dx * dx + dy * dy);
                    float t = Mathf.Clamp01(1f - r);
                    float alpha = Mathf.Pow(t, sharpness);
                    pixels[y * size + x] = new Color(1f, 1f, 1f, alpha);
                }
            }

            tex.SetPixels(pixels);
            tex.Apply();
            return tex;
        }

        private static void DestroyAsset<T>(ref T obj) where T : UnityEngine.Object
        {
            if (obj != null)
            {
                UnityEngine.Object.Destroy(obj);
                obj = null;
            }
        }
    }
}
