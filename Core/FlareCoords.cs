using SailwindCoop.ModBridge;
using UnityEngine;

namespace SailwindSignalFlares.Core
{
    /// <summary>
    /// Handles Sailwind's Floating Origin translations and local player body resolution.
    /// Routes through CoopModBridge when SailwindCoop is installed, or calls FloatingOriginManager directly in solo play.
    /// </summary>
    public static class FlareCoords
    {
        private const float MinElevationDegrees = 52f;
        private const float MaxElevationDegrees = 85f;
        private const float GazeRangeDegrees = 85f;

        private static PlayerEmbarkerNew _cachedEmbarker;

        public static Vector3 ToReal(Vector3 localPos)
        {
            if (CoopModBridge.IsCoopLoaded)
                return CoopModBridge.ToRealPos(localPos);

            FloatingOriginManager fom = FloatingOriginManager.instance;
            return fom != null ? fom.ShiftingPosToRealPos(localPos) : localPos;
        }

        public static Vector3 ToLocal(Vector3 realPos)
        {
            if (CoopModBridge.IsCoopLoaded)
                return CoopModBridge.ToLocalPos(realPos);

            FloatingOriginManager fom = FloatingOriginManager.instance;
            return fom != null ? fom.RealPosToShiftingPos(realPos) : realPos;
        }

        public static Vector3 ToUnity(FlareVec3 v)
        {
            return new Vector3(v.X, v.Y, v.Z);
        }

        public static FlareVec3 FromUnity(Vector3 v)
        {
            return new FlareVec3(v.x, v.y, v.z);
        }

        public static Camera ResolveActiveCamera()
        {
            Camera main = Camera.main;
            if (main != null && main.isActiveAndEnabled)
                return main;

            Camera best = null;
            Camera[] cams = Camera.allCameras;
            for (int i = 0; i < cams.Length; i++)
            {
                Camera c = cams[i];
                if (c != null && c.enabled && c.targetTexture == null && (best == null || c.depth > best.depth))
                    best = c;
            }
            return best;
        }

        public static Transform ResolveLocalPlayerBody(CoopModBridge coop)
        {
            if (coop != null)
            {
                Transform bridgeBody = coop.GetLocalPlayerRenderBody();
                if (bridgeBody != null)
                    return bridgeBody;
            }

            if (Refs.observerMirror != null)
                return Refs.observerMirror.transform;

            if (_cachedEmbarker == null)
                _cachedEmbarker = Object.FindObjectOfType<PlayerEmbarkerNew>();

            if (_cachedEmbarker != null && _cachedEmbarker.playerObserver != null)
                return _cachedEmbarker.playerObserver;

            return null;
        }

        public static void ComputeLaunchOriginAndDirection(Transform playerBody, out Vector3 worldOrigin, out Vector3 worldDir)
        {
            bool thirdPerson = false;
            try
            {
                thirdPerson = BoatCamera.on;
            }
            catch
            {
                thirdPerson = false;
            }

            Camera cam = ResolveActiveCamera();
            Vector3 look = (!thirdPerson && cam != null) ? cam.transform.forward : playerBody.forward;

            Vector3 horiz = new Vector3(look.x, 0f, look.z);
            if (horiz.sqrMagnitude < 1e-4f)
            {
                Vector3 bodyFwd = playerBody.forward;
                horiz = new Vector3(bodyFwd.x, 0f, bodyFwd.z);
                if (horiz.sqrMagnitude < 1e-4f)
                    horiz = Vector3.forward;
            }
            horiz.Normalize();

            float rawPitchDeg = Mathf.Asin(Mathf.Clamp(look.y, -1f, 1f)) * Mathf.Rad2Deg;
            float pitchDeg;
            if (rawPitchDeg <= 0f)
                pitchDeg = MinElevationDegrees;
            else if (rawPitchDeg >= GazeRangeDegrees)
                pitchDeg = MaxElevationDegrees;
            else
                pitchDeg = Mathf.Lerp(MinElevationDegrees, MaxElevationDegrees, rawPitchDeg / GazeRangeDegrees);

            float pitchRad = pitchDeg * Mathf.Deg2Rad;
            worldDir = (horiz * Mathf.Cos(pitchRad) + Vector3.up * Mathf.Sin(pitchRad)).normalized;
            worldOrigin = playerBody.position + Vector3.up * 1.65f + horiz * 0.40f;
        }

        public static void SampleCurrentWind(out float windX, out float windZ)
        {
            windX = 0f;
            windZ = 0f;
            try
            {
                Vector3 w = global::Wind.currentWind;
                if (!float.IsNaN(w.x) && !float.IsInfinity(w.x))
                    windX = w.x;
                if (!float.IsNaN(w.z) && !float.IsInfinity(w.z))
                    windZ = w.z;
            }
            catch
            {
                windX = 0f;
                windZ = 0f;
            }
        }
    }
}
