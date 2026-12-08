using System;
using System.Collections.Generic;
using BepInEx.Logging;
using SailwindSignalFlares.Core;
using UnityEngine;

namespace SailwindSignalFlares.Visuals
{
    /// <summary>
    /// Owns active procedural signal flare effects (billboard star glare, point light, smoke & spark
    /// ParticleSystems anchored in shiftingWorld simulation space, procedural parachute canopy, and 3D sizzle audio).
    /// Zero AssetBundles required.
    /// </summary>
    public sealed class FlareVisualController : IDisposable
    {
        public const int MaxConcurrentFlares = 24;
        private const float ObserverHorizonCullMeters = 8000f;
        private const float SmokeDrainSeconds = 6.0f;

        private sealed class ActiveFlare
        {
            public FlareLaunchData Launch;
            public float AgeSeconds;
            public bool WasParachuteDeployed;
            public bool Extinguished;
            public float ExtinguishedElapsed;

            public GameObject Root;
            public Transform StarPivot;
            public Transform CoreQuad;
            public Transform HaloQuad;
            public Transform ParachutePivot;
            public MeshRenderer CoreRenderer;
            public MeshRenderer HaloRenderer;
            public MeshRenderer CanopyRenderer;
            public Material CoreMat;
            public Material HaloMat;
            public Material CanopyMat;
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
        private Material _smokeMaterial;
        private Material _sparkMaterial;
        private bool _assetsInitialized;
        private bool _disposed;

        public FlareVisualController(ManualLogSource logger)
        {
            _logger = logger;
        }

        public int ActiveCount => _flares.Count;

        public void SpawnFlare(in FlareLaunchData launch, float initialAgeSeconds, bool playLaunchSound, float audioVolume, float lightIntensityMultiplier)
        {
            if (_disposed) return;
            if (initialAgeSeconds >= FlareBallistics.TotalDurationSeconds)
                return;

            EnsureSharedAssets();
            if (_spriteShader == null || _quadMesh == null)
                return;

            FlareKinematicsSample initialSample = FlareBallistics.Evaluate(launch, Mathf.Max(0f, initialAgeSeconds));
            if (initialSample.ExpiredOrQuenched)
                return;

            Vector3 initialLocalPos = FlareCoords.ToLocal(FlareCoords.ToUnity(initialSample.RealPosition));
            Camera cam = FlareCoords.ResolveActiveCamera();
            if (cam != null && Vector3.Distance(cam.transform.position, initialLocalPos) > ObserverHorizonCullMeters)
                return;

            EnsureCapacity();

            ActiveFlare flare = BuildFlareObject(launch, initialAgeSeconds, initialLocalPos, initialSample, audioVolume, lightIntensityMultiplier);
            if (flare == null)
                return;

            _flares.Add(flare);

            if (playLaunchSound && initialAgeSeconds < 0.35f)
            {
                Vector3 muzzleLocal = FlareCoords.ToLocal(FlareCoords.ToUnity(launch.OriginReal));
                FlareAudio.PlayOneShot3D(FlareAudio.LaunchClip, muzzleLocal, audioVolume * 0.90f, minDistance: 6f, maxDistance: 220f);
            }
        }

        public void Tick(float dt, float audioVolume, float lightIntensityMultiplier)
        {
            if (_disposed || _flares.Count == 0)
                return;

            Camera cam = FlareCoords.ResolveActiveCamera();
            Transform simSpace = Refs.shiftingWorld;

            for (int i = _flares.Count - 1; i >= 0; i--)
            {
                ActiveFlare flare = _flares[i];
                if (flare.Root == null)
                {
                    CleanupFlareResources(flare);
                    _flares.RemoveAt(i);
                    continue;
                }

                if (flare.Extinguished)
                {
                    flare.ExtinguishedElapsed += dt;
                    if (flare.ExtinguishedElapsed >= SmokeDrainSeconds)
                    {
                        DestroyFlareObject(flare);
                        _flares.RemoveAt(i);
                    }
                    else
                    {
                        SyncSimulationSpace(flare.SmokeParticles, simSpace);
                        SyncSimulationSpace(flare.SparkParticles, simSpace);
                    }
                    continue;
                }

                flare.AgeSeconds += dt;
                FlareKinematicsSample sample = FlareBallistics.Evaluate(flare.Launch, flare.AgeSeconds);
                Vector3 localPos = FlareCoords.ToLocal(FlareCoords.ToUnity(sample.RealPosition));
                flare.Root.transform.position = localPos;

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
                    FlareAudio.PlayOneShot3D(FlareAudio.IgnitionPopClip, localPos, audioVolume * 0.85f, minDistance: 10f, maxDistance: 350f);
                    if (flare.BurnAudio != null && FlareAudio.BurnSizzleLoopClip != null && !flare.BurnAudio.isPlaying)
                    {
                        flare.BurnAudio.clip = FlareAudio.BurnSizzleLoopClip;
                        flare.BurnAudio.Play();
                    }
                }

                UpdateFlareVisuals(flare, sample, localPos, cam, simSpace, audioVolume, lightIntensityMultiplier);
            }
        }

        public void ClearAll()
        {
            for (int i = _flares.Count - 1; i >= 0; i--)
                DestroyFlareObject(_flares[i]);
            _flares.Clear();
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
            try
            {
                var root = new GameObject("SignalFlare_" + launch.FlareUid);
                root.transform.position = initialLocalPos;

                FlareRgb primaryRgb = FlarePalette.PrimaryRgb(launch.Color);
                FlareRgb hotRgb = FlarePalette.HotCoreRgb(launch.Color);
                Color primaryColor = new Color(primaryRgb.R, primaryRgb.G, primaryRgb.B, 1f);
                Color hotColor = new Color(hotRgb.R, hotRgb.G, hotRgb.B, 1f);

                // Camera-facing billboard pivot for crisp long-range visibility
                var starPivot = new GameObject("FlareStarPivot");
                starPivot.transform.SetParent(root.transform, false);

                Material coreMat = CreateSpriteMaterial(_coreTex, hotColor);
                Material haloMat = CreateSpriteMaterial(_haloTex, primaryColor);

                GameObject coreObj = BuildQuadChild("Core", starPivot.transform, coreMat, 0.45f, out MeshRenderer coreRenderer);
                GameObject haloObj = BuildQuadChild("Halo", starPivot.transform, haloMat, 1.85f, out MeshRenderer haloRenderer);

                // Procedural parachute canopy suspended 1.8m above the burning magnesium star
                var paraPivot = new GameObject("ParachutePivot");
                paraPivot.transform.SetParent(root.transform, false);
                paraPivot.transform.localPosition = new Vector3(0f, 1.80f, 0f);
                paraPivot.SetActive(initialSample.ParachuteDeployed);

                Material canopyMat = CreateSpriteMaterial(null, new Color(0.84f, 0.78f, 0.66f, 0.92f));
                MeshRenderer canopyRenderer = null;
                if (_canopyMesh != null && canopyMat != null)
                {
                    var canopyGo = new GameObject("Canopy");
                    canopyGo.transform.SetParent(paraPivot.transform, false);
                    canopyGo.AddComponent<MeshFilter>().sharedMesh = _canopyMesh;
                    canopyRenderer = canopyGo.AddComponent<MeshRenderer>();
                    canopyRenderer.sharedMaterial = canopyMat;
                    canopyRenderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
                    canopyRenderer.receiveShadows = false;
                }

                // Point light illuminating ship deck & ocean waves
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
                SyncSimulationSpace(smokePs, Refs.shiftingWorld);
                SyncSimulationSpace(sparkPs, Refs.shiftingWorld);
                if (smokePs != null) smokePs.Play();
                if (sparkPs != null) sparkPs.Play();

                AudioSource burnAudio = root.AddComponent<AudioSource>();
                burnAudio.spatialBlend = 1f;
                burnAudio.rolloffMode = AudioRolloffMode.Logarithmic;
                burnAudio.minDistance = 8f;
                burnAudio.maxDistance = 260f;
                burnAudio.loop = true;
                burnAudio.playOnAwake = false;
                burnAudio.volume = 0f;
                if (initialSample.ParachuteDeployed && FlareAudio.BurnSizzleLoopClip != null)
                {
                    burnAudio.clip = FlareAudio.BurnSizzleLoopClip;
                    burnAudio.volume = Mathf.Clamp01(audioVolume) * 0.55f * Mathf.Clamp01(initialSample.Luminosity);
                    burnAudio.Play();
                }

                var active = new ActiveFlare
                {
                    Launch = launch,
                    AgeSeconds = Mathf.Max(0f, initialAge),
                    WasParachuteDeployed = initialSample.ParachuteDeployed,
                    Root = root,
                    StarPivot = starPivot.transform,
                    CoreQuad = coreObj.transform,
                    HaloQuad = haloObj.transform,
                    ParachutePivot = paraPivot.transform,
                    CoreRenderer = coreRenderer,
                    HaloRenderer = haloRenderer,
                    CanopyRenderer = canopyRenderer,
                    CoreMat = coreMat,
                    HaloMat = haloMat,
                    CanopyMat = canopyMat,
                    FlareLight = light,
                    SmokeParticles = smokePs,
                    SparkParticles = sparkPs,
                    BurnAudio = burnAudio,
                };

                UpdateFlareVisuals(active, initialSample, initialLocalPos, FlareCoords.ResolveActiveCamera(), Refs.shiftingWorld, audioVolume, lightIntensityMultiplier);
                return active;
            }
            catch (Exception ex)
            {
                if (_logger != null)
                    _logger.LogWarning("[SignalFlares] Failed to build flare visuals: " + ex.Message);
                return null;
            }
        }

        private void UpdateFlareVisuals(
            ActiveFlare flare,
            in FlareKinematicsSample sample,
            Vector3 localPos,
            Camera cam,
            Transform simSpace,
            float audioVolume,
            float lightIntensityMultiplier)
        {
            if (cam != null && flare.StarPivot != null)
                flare.StarPivot.rotation = cam.transform.rotation;

            float camDist = cam != null ? Vector3.Distance(cam.transform.position, localPos) : 60f;
            float distanceScale = Mathf.Clamp(0.55f + camDist * 0.0085f, 0.55f, 32f);
            float lum = sample.Luminosity;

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

            if (flare.CoreMat != null)
                flare.CoreMat.color = new Color(hotRgb.R, hotRgb.G, hotRgb.B, alpha);

            if (flare.HaloMat != null)
                flare.HaloMat.color = new Color(primaryRgb.R, primaryRgb.G, primaryRgb.B, Mathf.Clamp01(alpha * 0.65f));

            if (flare.CanopyMat != null && flare.ParachutePivot != null)
            {
                float swayAngle = sample.ParachuteDeployed
                    ? Mathf.Sin((flare.AgeSeconds - FlareBallistics.AscentDurationSeconds) * 2.1f + (flare.Launch.FlareUid % 628u) * 0.01f) * 6.5f
                    : 0f;
                flare.ParachutePivot.localRotation = Quaternion.Euler(swayAngle, 0f, swayAngle * 0.6f);

                float glowMix = Mathf.Clamp01(lum * 0.45f);
                flare.CanopyMat.color = new Color(
                    Mathf.Lerp(0.76f, primaryRgb.R, glowMix),
                    Mathf.Lerp(0.70f, primaryRgb.G, glowMix),
                    Mathf.Lerp(0.58f, primaryRgb.B, glowMix),
                    0.92f);
            }

            if (flare.FlareLight != null)
            {
                float mult = Mathf.Clamp(lightIntensityMultiplier, 0.1f, 3.0f);
                flare.FlareLight.intensity = lum * 3.2f * mult;
            }

            SyncSimulationSpace(flare.SmokeParticles, simSpace);
            SyncSimulationSpace(flare.SparkParticles, simSpace);

            if (flare.SmokeParticles != null)
            {
                var emission = flare.SmokeParticles.emission;
                emission.rateOverTime = new ParticleSystem.MinMaxCurve(22f * sample.SmokeRateMultiplier);
            }

            if (flare.SparkParticles != null)
            {
                var emission = flare.SparkParticles.emission;
                emission.rateOverTime = new ParticleSystem.MinMaxCurve(lum > 0.4f ? 18f * Mathf.Clamp01(lum) : 6f);
            }

            if (flare.BurnAudio != null)
            {
                if (sample.ParachuteDeployed)
                    flare.BurnAudio.volume = Mathf.Clamp01(audioVolume) * 0.55f * Mathf.Clamp01(lum);
                else
                    flare.BurnAudio.volume = 0f;
            }
        }

        private static void ExtinguishFlare(ActiveFlare flare)
        {
            flare.Extinguished = true;
            flare.ExtinguishedElapsed = 0f;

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
            CleanupFlareResources(flare);
            if (flare.Root != null)
            {
                UnityEngine.Object.Destroy(flare.Root);
                flare.Root = null;
            }
        }

        private static void CleanupFlareResources(ActiveFlare flare)
        {
            if (flare == null) return;
            DestroyAsset(ref flare.CoreMat);
            DestroyAsset(ref flare.HaloMat);
            DestroyAsset(ref flare.CanopyMat);
        }

        private GameObject BuildQuadChild(string name, Transform parent, Material mat, float scale, out MeshRenderer renderer)
        {
            var go = new GameObject(name);
            go.transform.SetParent(parent, false);
            go.transform.localScale = new Vector3(scale, scale, 1f);
            go.AddComponent<MeshFilter>().sharedMesh = _quadMesh;
            renderer = go.AddComponent<MeshRenderer>();
            if (mat != null)
                renderer.sharedMaterial = mat;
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
            sizeOverLife.size = new ParticleSystem.MinMaxCurve(1f, new AnimationCurve(
                new Keyframe(0f, 0.85f),
                new Keyframe(1f, 3.6f)));

            var colOverLife = ps.colorOverLifetime;
            colOverLife.enabled = true;
            var grad = new Gradient();
            grad.SetKeys(
                new[] { new GradientColorKey(Color.white, 0f), new GradientColorKey(Color.white, 1f) },
                new[]
                {
                    new GradientAlphaKey(0f, 0f),
                    new GradientAlphaKey(0.85f, 0.14f),
                    new GradientAlphaKey(0f, 1f),
                });
            colOverLife.color = new ParticleSystem.MinMaxGradient(grad);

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
            var grad = new Gradient();
            grad.SetKeys(
                new[] { new GradientColorKey(Color.white, 0f), new GradientColorKey(Color.white, 1f) },
                new[] { new GradientAlphaKey(1f, 0f), new GradientAlphaKey(0f, 1f) });
            colOverLife.color = new ParticleSystem.MinMaxGradient(grad);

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

        private static void SyncSimulationSpace(ParticleSystem ps, Transform simSpace)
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
            if (_assetsInitialized) return;
            _assetsInitialized = true;

            _spriteShader = Shader.Find("Sprites/Default");
            if (_spriteShader == null)
                _spriteShader = Shader.Find("Particles/Standard Unlit");

            _quadMesh = CreateUnitQuadMesh();
            _canopyMesh = CreateCanopyMesh();
            _coreTex = CreateRadialGlowTexture(64, sharpness: 3.4f);
            _haloTex = CreateRadialGlowTexture(64, sharpness: 1.55f);
            _smokeTex = CreateRadialGlowTexture(32, sharpness: 1.35f);
            _smokeMaterial = CreateSpriteMaterial(_smokeTex, Color.white);
            _sparkMaterial = CreateSpriteMaterial(_coreTex, Color.white);
        }

        private Material CreateSpriteMaterial(Texture2D tex, Color color)
        {
            if (_spriteShader == null) return null;

            var mat = new Material(_spriteShader)
            {
                hideFlags = HideFlags.HideAndDontSave,
                color = color,
            };
            if (tex != null)
                mat.mainTexture = tex;

            if (string.Equals(_spriteShader.name, "Particles/Standard Unlit", StringComparison.Ordinal))
            {
                mat.SetFloat("_Mode", 2f);
                mat.SetInt("_SrcBlend", (int)UnityEngine.Rendering.BlendMode.SrcAlpha);
                mat.SetInt("_DstBlend", (int)UnityEngine.Rendering.BlendMode.OneMinusSrcAlpha);
                mat.SetInt("_ZWrite", 0);
                mat.EnableKeyword("_ALPHABLEND_ON");
                mat.renderQueue = 3000;
            }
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
            mesh.triangles = new[] { 0, 1, 2, 0, 2, 3 };
            mesh.RecalculateNormals();
            mesh.RecalculateBounds();
            return mesh;
        }

        private static Mesh CreateCanopyMesh()
        {
            const int segments = 10;
            const float radius = 1.15f;
            const float height = 0.62f;

            var mesh = new Mesh
            {
                name = "SignalFlareParachuteCanopy",
                hideFlags = HideFlags.HideAndDontSave,
            };

            // 1 apex + segments rim vertices, duplicated for double-sided visibility from below & above
            var verts = new Vector3[(1 + segments) * 2];
            verts[0] = new Vector3(0f, height, 0f);
            verts[1 + segments] = new Vector3(0f, height, 0f);
            for (int i = 0; i < segments; i++)
            {
                float angle = (i / (float)segments) * Mathf.PI * 2f;
                Vector3 rim = new Vector3(Mathf.Cos(angle) * radius, 0f, Mathf.Sin(angle) * radius);
                verts[1 + i] = rim;
                verts[1 + segments + 1 + i] = rim;
            }

            var tris = new int[segments * 6];
            for (int i = 0; i < segments; i++)
            {
                int next = (i + 1) % segments;
                // Outer shell
                tris[i * 3 + 0] = 0;
                tris[i * 3 + 1] = 1 + next;
                tris[i * 3 + 2] = 1 + i;

                // Inner shell (visible from ships below)
                int innerBase = 1 + segments;
                int offset = segments * 3 + i * 3;
                tris[offset + 0] = innerBase;
                tris[offset + 1] = innerBase + 1 + i;
                tris[offset + 2] = innerBase + 1 + next;
            }

            mesh.vertices = verts;
            mesh.triangles = tris;
            mesh.RecalculateNormals();
            mesh.RecalculateBounds();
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
