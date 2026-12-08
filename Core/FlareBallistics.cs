using System;

namespace SailwindSignalFlares.Core
{
    public struct FlareKinematicsSample
    {
        public FlareVec3 RealPosition;
        public bool ParachuteDeployed;
        public bool ExpiredOrQuenched;
        public float Luminosity;
        public float SmokeRateMultiplier;
    }

    /// <summary>
    /// Deterministic analytical ballistics in origin-stable Real Space so every machine computes the
    /// identical arc, apex ignition, and wind-drifted parachute descent without per-tick network packets.
    /// </summary>
    public static class FlareBallistics
    {
        public const float AscentDurationSeconds = 2.35f;
        public const float TotalDurationSeconds = 26.5f;
        public const float SeaQuenchHeightY = 0.20f;

        private const float InitialLaunchSpeed = 98.0f;
        private const float AscentDragK = 0.55f;
        private const float Gravity = 9.81f;
        private const float ParachuteSinkSpeed = 3.6f;
        private const float WindDriftScale = 0.35f;
        private const float SwayAmplitude = 0.32f;
        private const float SwayFrequencyRad = 2.1f;
        private const float SwayRampSeconds = 0.8f;

        public static FlareKinematicsSample Evaluate(in FlareLaunchData launch, float ageSeconds)
        {
            if (float.IsNaN(ageSeconds) || float.IsInfinity(ageSeconds) || ageSeconds < 0f || ageSeconds >= TotalDurationSeconds)
            {
                return new FlareKinematicsSample
                {
                    RealPosition = (float.IsNaN(ageSeconds) || ageSeconds < 0f)
                        ? launch.OriginReal
                        : EvaluatePositionUnchecked(launch, TotalDurationSeconds),
                    ParachuteDeployed = !float.IsNaN(ageSeconds) && ageSeconds >= AscentDurationSeconds,
                    ExpiredOrQuenched = true,
                    Luminosity = 0f,
                    SmokeRateMultiplier = 0f,
                };
            }

            FlareVec3 pos = EvaluatePositionUnchecked(launch, ageSeconds);
            bool parachute = ageSeconds >= AscentDurationSeconds;
            bool quenched = ageSeconds > 0.25f && pos.Y <= SeaQuenchHeightY;

            return new FlareKinematicsSample
            {
                RealPosition = pos,
                ParachuteDeployed = parachute,
                ExpiredOrQuenched = quenched,
                Luminosity = quenched ? 0f : ComputeLuminosity(launch.FlareUid, ageSeconds),
                SmokeRateMultiplier = quenched ? 0f : (parachute ? 1.0f : 1.75f),
            };
        }

        private static FlareVec3 EvaluatePositionUnchecked(in FlareLaunchData launch, float ageSeconds)
        {
            if (ageSeconds <= AscentDurationSeconds)
                return EvaluateAscent(launch, ageSeconds);

            FlareVec3 apex = EvaluateAscent(launch, AscentDurationSeconds);
            float dtPara = ageSeconds - AscentDurationSeconds;

            float phase = (launch.FlareUid % 628u) * 0.01f;
            float ramp = dtPara < SwayRampSeconds ? dtPara / SwayRampSeconds : 1.0f;
            float sway = (float)Math.Sin(dtPara * SwayFrequencyRad + phase) * SwayAmplitude * ramp;

            // Deterministic horizontal sway axis derived from FlareUid
            float swayDirX = (float)Math.Cos(phase * 0.5f);
            float swayDirZ = (float)Math.Sin(phase * 0.5f);

            float dx = WindDriftScale * launch.WindX * dtPara + sway * swayDirX;
            float dy = -ParachuteSinkSpeed * dtPara;
            float dz = WindDriftScale * launch.WindZ * dtPara + sway * swayDirZ;

            return new FlareVec3(apex.X + dx, apex.Y + dy, apex.Z + dz);
        }

        private static FlareVec3 EvaluateAscent(in FlareLaunchData launch, float t)
        {
            double expKt = Math.Exp(-AscentDragK * t);
            double oneMinusExp = 1.0 - expKt;
            double dragScale = oneMinusExp / AscentDragK;

            double vx0 = InitialLaunchSpeed * launch.Direction.X;
            double vy0 = InitialLaunchSpeed * launch.Direction.Y;
            double vz0 = InitialLaunchSpeed * launch.Direction.Z;

            double gravityDrop = -(Gravity / AscentDragK) * t + (Gravity / (AscentDragK * AscentDragK)) * oneMinusExp;

            double x = launch.OriginReal.X + vx0 * dragScale;
            double y = launch.OriginReal.Y + vy0 * dragScale + gravityDrop;
            double z = launch.OriginReal.Z + vz0 * dragScale;

            return new FlareVec3((float)x, (float)y, (float)z);
        }

        private static float ComputeLuminosity(uint uid, float ageSeconds)
        {
            if (ageSeconds < AscentDurationSeconds)
            {
                // Dimmer propellant tail ramping slightly into apex ignition
                float ramp = 0.20f + 0.08f * (ageSeconds / AscentDurationSeconds);
                return ramp;
            }

            float dtPara = ageSeconds - AscentDurationSeconds;
            if (dtPara < 0.25f)
            {
                // Bright magnesium ignition flash (peaks at 1.25)
                return 1.25f - 0.25f * (dtPara / 0.25f);
            }

            float seed = (uid & 0xFFu) * 0.07f;
            float flicker = 0.92f
                + 0.05f * (float)Math.Sin(ageSeconds * 19.3f + seed)
                + 0.03f * (float)Math.Sin(ageSeconds * 31.7f + seed * 1.7f);

            const float fadeStart = 23.5f;
            if (ageSeconds < fadeStart)
                return flicker;

            float fadeT = (ageSeconds - fadeStart) / (TotalDurationSeconds - fadeStart);
            float envelope = 1.0f - Clamp01(fadeT);
            float sputter = 0.55f + 0.45f * (float)Math.Sin(ageSeconds * 27.0f + seed);
            return flicker * envelope * sputter;
        }

        private static float Clamp01(float v)
        {
            if (v < 0f) return 0f;
            if (v > 1f) return 1f;
            return v;
        }
    }
}
