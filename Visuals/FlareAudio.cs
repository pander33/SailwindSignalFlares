using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using BepInEx.Logging;
using SailwindSignalFlares.Core;
using UnityEngine;
using UnityEngine.Audio;

namespace SailwindSignalFlares.Visuals
{
    /// <summary>
    /// 3D flare audio manager backed by embedded CC0 real recordings (two curated variations each
    /// for flare launch and sky ignition pop, plus a seamless burning road-flare loop), with custom
    /// 0-cutoff distance rolloff and Sailwind world SFX AudioMixer routing.
    /// </summary>
    public static class FlareAudio
    {
        public const string ResFlareLaunchA = "SailwindSignalFlares.Assets.Audio.flare_launch_a.wav";
        public const string ResFlareLaunchB = "SailwindSignalFlares.Assets.Audio.flare_launch_b.wav";
        public const string ResIgnitionPopA = "SailwindSignalFlares.Assets.Audio.ignition_pop_a.wav";
        public const string ResIgnitionPopB = "SailwindSignalFlares.Assets.Audio.ignition_pop_b.wav";
        public const string ResBurnSizzle = "SailwindSignalFlares.Assets.Audio.burn_sizzle.wav";

        public static readonly string[] AllEmbeddedAudioResources =
        {
            ResFlareLaunchA,
            ResFlareLaunchB,
            ResIgnitionPopA,
            ResIgnitionPopB,
            ResBurnSizzle,
        };

        private static readonly string[] LaunchResources = { ResFlareLaunchA, ResFlareLaunchB };
        private static readonly string[] IgnitionPopResources = { ResIgnitionPopA, ResIgnitionPopB };

        private static readonly FieldInfo FootstepsAudioField =
            typeof(FootstepsAudio).GetField("audio", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);

        private static bool _built;
        private static AudioClip[] _launchClips;
        private static AudioClip[] _ignitionPopClips;
        private static AudioClip _burnLoopClip;
        private static AnimationCurve _customRolloffCurve;

        private static AudioMixerGroup _cachedMixerGroup;
        private static float _mixerProbeRetryAt;

        public static AudioClip LaunchClip => GetLaunchClip(0u);
        public static AudioClip IgnitionPopClip => GetIgnitionPopClip(0u);

        public static AudioClip BurnSizzleLoopClip
        {
            get
            {
                EnsureBuilt();
                return _burnLoopClip;
            }
        }

        public static AudioClip GetLaunchClip(uint seed)
        {
            EnsureBuilt();
            return PickClip(_launchClips, seed, 0u);
        }

        public static AudioClip GetIgnitionPopClip(uint seed)
        {
            EnsureBuilt();
            return PickClip(_ignitionPopClips, seed, 1u);
        }

        /// <summary>
        /// Deterministic A/B variant picker so consecutive flares alternate recordings across stages.
        /// </summary>
        public static int PickVariantIndex(uint seed, uint stageOffset, int count)
        {
            if (count <= 1)
                return 0;
            uint mixed = (seed ^ (seed >> 3) ^ (seed >> 7)) + stageOffset;
            return (int)(mixed % (uint)count);
        }

        /// <summary>
        /// Subtle deterministic pitch jitter so simultaneous or consecutive flares sound natural.
        /// </summary>
        public static float ComputeNaturalPitch(uint seed, uint stageOffset, float spread = 0.05f)
        {
            uint hash = (seed * 2654435761u) ^ (stageOffset * 2246822519u);
            float u = (hash & 0xFFFFu) / 65535f; // 0..1
            return Mathf.Clamp(1f + (u * 2f - 1f) * spread, 0.75f, 1.30f);
        }

        public static void EnsureBuilt(ManualLogSource logger = null)
        {
            if (_built && HasAnyClip(_launchClips) && HasAnyClip(_ignitionPopClips) && _burnLoopClip != null)
                return;

            try
            {
                if (!HasAnyClip(_launchClips))
                    _launchClips = LoadEmbeddedVariantArray(LaunchResources, "SignalFlareLaunchReal", logger);
                if (!HasAnyClip(_ignitionPopClips))
                    _ignitionPopClips = LoadEmbeddedVariantArray(IgnitionPopResources, "SignalFlarePopReal", logger);
                if (_burnLoopClip == null)
                    _burnLoopClip = TryLoadEmbeddedClip(ResBurnSizzle, "SignalFlareBurnLoopReal", logger);

                _built = HasAnyClip(_launchClips) && HasAnyClip(_ignitionPopClips) && _burnLoopClip != null;
                if (_built && logger != null)
                {
                    logger.LogInfo("[SignalFlares] Embedded CC0 audio ready (launch=" + ClipCount(_launchClips) +
                        ", pop=" + ClipCount(_ignitionPopClips) +
                        ", burn=" + (_burnLoopClip != null ? 1 : 0) + ")");
                }
            }
            catch (Exception ex)
            {
                Dispose();
                if (logger != null)
                    logger.LogWarning("[SignalFlares] Failed to load embedded audio clips: " + ex.Message);
            }
        }

        public static void Configure3DAudioSource(AudioSource src, float minDistance, float maxDistance)
        {
            if (src == null) return;

            EnsureRolloffCurve();
            src.spatialBlend = 1f;
            src.rolloffMode = AudioRolloffMode.Custom;
            src.minDistance = Mathf.Max(1f, minDistance);
            src.maxDistance = Mathf.Max(src.minDistance + 1f, maxDistance);
            src.SetCustomCurve(AudioSourceCurveType.CustomRolloff, _customRolloffCurve);
            src.dopplerLevel = 0f;

            AudioMixerGroup mixer = ResolveWorldSfxMixerGroup();
            if (mixer != null)
                src.outputAudioMixerGroup = mixer;
        }

        public static void PlayOneShot3D(
            AudioClip clip,
            Vector3 worldPos,
            float volume,
            float minDistance,
            float maxDistance,
            float pitch = 1.0f)
        {
            if (clip == null || volume <= 0.001f || Time.timeScale <= 0.0001f)
                return;

            Camera cam = FlareCoords.ResolveActiveCamera();
            float clampedMax = Mathf.Max(Mathf.Max(1f, minDistance) + 1f, maxDistance);
            if (cam != null && (cam.transform.position - worldPos).sqrMagnitude > clampedMax * clampedMax)
                return;

            var go = new GameObject("SignalFlare_OneShotAudio");
            if (Refs.shiftingWorld != null)
                go.transform.SetParent(Refs.shiftingWorld, false);
            go.transform.position = worldPos;

            float clampedPitch = Mathf.Clamp(pitch, 0.75f, 1.30f);

            AudioSource src = go.AddComponent<AudioSource>();
            src.playOnAwake = false;
            src.loop = false;
            src.clip = clip;
            src.pitch = clampedPitch;
            Configure3DAudioSource(src, minDistance, clampedMax);
            src.volume = Mathf.Clamp01(volume);
            src.Play();

            UnityEngine.Object.Destroy(go, (clip.length / clampedPitch) + 0.30f);
        }

        public static AudioMixerGroup ResolveWorldSfxMixerGroup()
        {
            if (_cachedMixerGroup != null)
                return _cachedMixerGroup;

            float now = Time.unscaledTime;
            if (now < _mixerProbeRetryAt)
                return null;
            _mixerProbeRetryAt = now + 2.0f;

            try
            {
                FootstepsAudio footsteps = UnityEngine.Object.FindObjectOfType<FootstepsAudio>();
                if (footsteps != null && FootstepsAudioField != null)
                {
                    AudioSource template = FootstepsAudioField.GetValue(footsteps) as AudioSource;
                    if (template != null && template.outputAudioMixerGroup != null)
                        _cachedMixerGroup = template.outputAudioMixerGroup;
                }
            }
            catch
            {
            }
            return _cachedMixerGroup;
        }

        public static void Dispose()
        {
            DestroyClipArray(ref _launchClips);
            DestroyClipArray(ref _ignitionPopClips);
            DestroyClip(ref _burnLoopClip);
            _built = false;
        }

        private static bool HasAnyClip(AudioClip[] clips)
        {
            if (clips == null || clips.Length == 0)
                return false;
            for (int i = 0; i < clips.Length; i++)
            {
                if (clips[i] != null)
                    return true;
            }
            return false;
        }

        private static int ClipCount(AudioClip[] clips)
        {
            if (clips == null) return 0;
            int n = 0;
            for (int i = 0; i < clips.Length; i++)
            {
                if (clips[i] != null) n++;
            }
            return n;
        }

        private static AudioClip PickClip(AudioClip[] clips, uint seed, uint stageOffset)
        {
            if (clips == null || clips.Length == 0)
                return null;
            int idx = PickVariantIndex(seed, stageOffset, clips.Length);
            if (clips[idx] != null)
                return clips[idx];
            for (int i = 0; i < clips.Length; i++)
            {
                if (clips[i] != null)
                    return clips[i];
            }
            return null;
        }

        private static AudioClip[] LoadEmbeddedVariantArray(string[] resourceNames, string clipNamePrefix, ManualLogSource logger)
        {
            var loaded = new List<AudioClip>(resourceNames.Length);
            for (int i = 0; i < resourceNames.Length; i++)
            {
                AudioClip clip = TryLoadEmbeddedClip(resourceNames[i], clipNamePrefix + "_" + i, logger);
                if (clip != null)
                    loaded.Add(clip);
            }
            return loaded.ToArray();
        }

        private static AudioClip TryLoadEmbeddedClip(string resourceName, string clipName, ManualLogSource logger)
        {
            try
            {
                Assembly asm = typeof(FlareAudio).Assembly;
                using (Stream stream = asm.GetManifestResourceStream(resourceName))
                {
                    if (stream == null)
                    {
                        if (logger != null)
                            logger.LogWarning("[SignalFlares] Missing embedded audio resource: " + resourceName);
                        return null;
                    }

                    if (!WavDecoder.TryDecode(stream, out float[] samples, out int channels, out int sampleRate, out string err))
                    {
                        if (logger != null)
                            logger.LogWarning("[SignalFlares] Failed to decode " + resourceName + ": " + err);
                        return null;
                    }

                    int lengthSamples = samples.Length / channels;
                    AudioClip clip = AudioClip.Create(clipName, lengthSamples, channels, sampleRate, false);
                    clip.hideFlags = HideFlags.HideAndDontSave;
                    if (!clip.SetData(samples, 0))
                    {
                        UnityEngine.Object.Destroy(clip);
                        if (logger != null)
                            logger.LogWarning("[SignalFlares] AudioClip.SetData failed for " + resourceName);
                        return null;
                    }
                    return clip;
                }
            }
            catch (Exception ex)
            {
                if (logger != null)
                    logger.LogWarning("[SignalFlares] Exception loading " + resourceName + ": " + ex.Message);
                return null;
            }
        }

        private static void EnsureRolloffCurve()
        {
            if (_customRolloffCurve != null)
                return;

            // Smooth inverse-like falloff that explicitly hits exact 0.0 at normalized distance 1.0
            _customRolloffCurve = new AnimationCurve(
                new Keyframe(0.00f, 1.00f),
                new Keyframe(0.05f, 0.52f),
                new Keyframe(0.15f, 0.24f),
                new Keyframe(0.35f, 0.10f),
                new Keyframe(0.65f, 0.03f),
                new Keyframe(1.00f, 0.00f));
        }

        private static void DestroyClip(ref AudioClip clip)
        {
            if (clip != null)
            {
                UnityEngine.Object.Destroy(clip);
                clip = null;
            }
        }

        private static void DestroyClipArray(ref AudioClip[] clips)
        {
            if (clips == null)
                return;
            for (int i = 0; i < clips.Length; i++)
            {
                if (clips[i] != null)
                    UnityEngine.Object.Destroy(clips[i]);
            }
            clips = null;
        }
    }
}
