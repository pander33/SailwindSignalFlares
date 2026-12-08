using System;
using BepInEx.Logging;
using UnityEngine;

namespace SailwindSignalFlares.Visuals
{
    /// <summary>
    /// Procedural 3D sound synthesis so the mod ships as a single self-contained C# DLL with no asset bundles.
    /// </summary>
    public static class FlareAudio
    {
        private const int SampleRate = 22050;

        private static bool _built;
        private static AudioClip _launchClip;
        private static AudioClip _ignitionPopClip;
        private static AudioClip _burnLoopClip;

        public static AudioClip LaunchClip
        {
            get
            {
                EnsureBuilt();
                return _launchClip;
            }
        }

        public static AudioClip IgnitionPopClip
        {
            get
            {
                EnsureBuilt();
                return _ignitionPopClip;
            }
        }

        public static AudioClip BurnSizzleLoopClip
        {
            get
            {
                EnsureBuilt();
                return _burnLoopClip;
            }
        }

        public static void EnsureBuilt(ManualLogSource logger = null)
        {
            if (_built) return;
            _built = true;

            try
            {
                _launchClip = BuildLaunchClip();
                _ignitionPopClip = BuildIgnitionPopClip();
                _burnLoopClip = BuildBurnSizzleLoopClip();
            }
            catch (Exception ex)
            {
                if (logger != null)
                    logger.LogWarning("[SignalFlares] Failed to build procedural audio clips: " + ex.Message);
            }
        }

        public static void PlayOneShot3D(AudioClip clip, Vector3 worldPos, float volume, float minDistance, float maxDistance)
        {
            if (clip == null || volume <= 0.001f)
                return;

            var go = new GameObject("SignalFlare_OneShotAudio");
            if (Refs.shiftingWorld != null)
                go.transform.SetParent(Refs.shiftingWorld, false);
            go.transform.position = worldPos;

            AudioSource src = go.AddComponent<AudioSource>();
            src.spatialBlend = 1f;
            src.rolloffMode = AudioRolloffMode.Logarithmic;
            src.minDistance = Mathf.Max(1f, minDistance);
            src.maxDistance = Mathf.Max(src.minDistance + 1f, maxDistance);
            src.dopplerLevel = 0.25f;
            src.playOnAwake = false;
            src.volume = Mathf.Clamp01(volume);
            src.PlayOneShot(clip);

            UnityEngine.Object.Destroy(go, clip.length + 0.30f);
        }

        public static void Dispose()
        {
            DestroyClip(ref _launchClip);
            DestroyClip(ref _ignitionPopClip);
            DestroyClip(ref _burnLoopClip);
            _built = false;
        }

        private static void DestroyClip(ref AudioClip clip)
        {
            if (clip != null)
            {
                UnityEngine.Object.Destroy(clip);
                clip = null;
            }
        }

        private static AudioClip BuildLaunchClip()
        {
            const float duration = 0.65f;
            int count = Mathf.RoundToInt(duration * SampleRate);
            float[] samples = new float[count];
            var rng = new System.Random(1801);
            double phase = 0.0;
            float lp = 0f;
            float bp = 0f;

            for (int i = 0; i < count; i++)
            {
                float t = i / (float)SampleRate;
                float thumpFreq = Mathf.Lerp(165f, 62f, Mathf.Clamp01(t / 0.16f));
                phase += (thumpFreq * Math.PI * 2.0) / SampleRate;

                float thumpEnv = Mathf.Exp(-t / 0.065f);
                float thump = Mathf.Sin((float)phase) * thumpEnv * 0.72f;

                float white = (float)(rng.NextDouble() * 2.0 - 1.0);
                lp += 0.18f * (white - lp);
                bp += 0.08f * (lp - bp);
                float whooshEnv = Mathf.Sin(Mathf.Clamp01(t / duration) * Mathf.PI) * Mathf.Exp(-t * 1.6f);
                float whoosh = (lp - bp * 0.5f) * whooshEnv * 0.95f;

                float atk = Mathf.Min(1f, t / 0.004f);
                float tail = Mathf.Min(1f, (duration - t) / 0.04f);
                samples[i] = Mathf.Clamp((thump + whoosh) * atk * tail * 0.90f, -0.95f, 0.95f);
            }

            AudioClip clip = AudioClip.Create("SignalFlareLaunch", count, 1, SampleRate, false);
            clip.SetData(samples, 0);
            return clip;
        }

        private static AudioClip BuildIgnitionPopClip()
        {
            const float duration = 0.35f;
            int count = Mathf.RoundToInt(duration * SampleRate);
            float[] samples = new float[count];
            var rng = new System.Random(2903);
            double phase = 0.0;
            float lp = 0f;

            for (int i = 0; i < count; i++)
            {
                float t = i / (float)SampleRate;
                float freq = Mathf.Lerp(260f, 88f, Mathf.Clamp01(t / 0.12f));
                phase += (freq * Math.PI * 2.0) / SampleRate;

                float pop = Mathf.Sin((float)phase) * Mathf.Exp(-t / 0.030f) * 0.65f;
                float n = (float)(rng.NextDouble() * 2.0 - 1.0);
                lp += 0.24f * (n - lp);
                float crack = lp * Mathf.Exp(-t / 0.055f) * 0.78f;

                float atk = Mathf.Min(1f, t / 0.002f);
                float tail = Mathf.Min(1f, (duration - t) / 0.03f);
                samples[i] = Mathf.Clamp((pop + crack) * atk * tail * 0.90f, -0.95f, 0.95f);
            }

            AudioClip clip = AudioClip.Create("SignalFlarePop", count, 1, SampleRate, false);
            clip.SetData(samples, 0);
            return clip;
        }

        private static AudioClip BuildBurnSizzleLoopClip()
        {
            const float duration = 1.60f;
            int count = Mathf.RoundToInt(duration * SampleRate);
            float[] raw = new float[count + 512];
            var rng = new System.Random(4409);
            float lp = 0f;
            float lp2 = 0f;

            for (int i = 0; i < raw.Length; i++)
            {
                float n = (float)(rng.NextDouble() * 2.0 - 1.0);
                lp += 0.35f * (n - lp);
                lp2 += 0.09f * (n - lp2);
                float hiss = (lp - lp2 * 0.6f) * 0.42f;
                float crackle = rng.NextDouble() < 0.012 ? (float)(rng.NextDouble() * 2.0 - 1.0) * 0.55f : 0f;
                raw[i] = hiss + crackle;
            }

            // Crossfade tail into head over 256 samples for click-free looping
            const int fadeLen = 256;
            float[] samples = new float[count];
            for (int i = 0; i < count; i++)
                samples[i] = Mathf.Clamp(raw[i], -0.8f, 0.8f);

            for (int i = 0; i < fadeLen; i++)
            {
                float blend = 0.5f - 0.5f * Mathf.Cos((i / (float)fadeLen) * Mathf.PI);
                float tailSample = raw[count + i];
                samples[i] = Mathf.Clamp(Mathf.Lerp(tailSample, samples[i], blend), -0.8f, 0.8f);
            }

            AudioClip clip = AudioClip.Create("SignalFlareBurnLoop", count, 1, SampleRate, false);
            clip.SetData(samples, 0);
            return clip;
        }
    }
}
