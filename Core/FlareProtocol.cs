using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace SailwindSignalFlares.Core
{
    public readonly struct FlareVec3
    {
        public readonly float X;
        public readonly float Y;
        public readonly float Z;

        public FlareVec3(float x, float y, float z)
        {
            X = x;
            Y = y;
            Z = z;
        }

        public float SqrMagnitude => X * X + Y * Y + Z * Z;
    }

    public struct FlareLaunchData
    {
        public uint FlareUid;
        public FlareColor Color;
        public bool FromBoat;
        public ushort BoatIndex;
        public long FiredAtUtcMs;
        public FlareVec3 OriginReal;
        public FlareVec3 Direction;
        public float WindX;
        public float WindZ;
    }

    /// <summary>
    /// Wire payloads and state-store codecs for SailwindCoop.ModApi.
    /// Pure .NET types only so headless smoke tests execute without Unity Engine ECalls.
    /// </summary>
    public static class FlareProtocol
    {
        public const ushort SchemaVersion = 2;
        public const byte PayloadFormatVersion = 1;

        public const ushort MsgFlareLaunched = 1;
        public const ushort KeyPreferredColor = 1;
        public const ushort KeyLastActiveFlare = 2;

        public static bool TryDecodeBaseline(byte[] value, out EffectRunStamp stamp, out FlareLaunchData launch)
        {
            launch = default;
            if (!EffectRunStamp.TryUnwrap(value, out stamp, out byte[] payload) ||
                !TryDecodeLaunch(payload, out launch)) return false;
            launch = SanitizeLaunch(launch);
            return true;
        }

        public const int LaunchPayloadBytes = 49;
        public const int PreferredColorBytes = 2;
        public const float MaxCoordinateMagnitude = 1e7f;
        public const float MinOriginY = -200f;
        public const float MaxOriginY = 4000f;
        public const float MaxWindComponent = 45f;
        public const float MinLaunchDirY = 0.35f;
        public const float MinDecodedDirY = 0.34f;
        public const ushort NoBoatIndex = ushort.MaxValue;

        private const byte FlagFromBoat = 1;

        public static byte[] EncodePreferredColor(FlareColor color)
        {
            return new[]
            {
                PayloadFormatVersion,
                (byte)FlarePalette.Sanitize(color),
            };
        }

        public static bool TryDecodePreferredColor(byte[] raw, out FlareColor color)
        {
            color = FlareColor.DistressRed;
            if (raw == null || raw.Length != PreferredColorBytes)
                return false;
            if (raw[0] != PayloadFormatVersion || !FlarePalette.IsValid(raw[1]))
                return false;

            color = (FlareColor)raw[1];
            return true;
        }

        public static FlareLaunchData SanitizeLaunch(in FlareLaunchData data)
        {
            bool fromBoat = data.FromBoat && data.BoatIndex != NoBoatIndex;
            ushort boatIndex = fromBoat ? data.BoatIndex : NoBoatIndex;

            return new FlareLaunchData
            {
                FlareUid = data.FlareUid,
                Color = FlarePalette.Sanitize(data.Color),
                FromBoat = fromBoat,
                BoatIndex = boatIndex,
                FiredAtUtcMs = data.FiredAtUtcMs > 0L ? data.FiredAtUtcMs : 0L,
                OriginReal = new FlareVec3(
                    SanitizeRange(data.OriginReal.X, -MaxCoordinateMagnitude, MaxCoordinateMagnitude),
                    SanitizeRange(data.OriginReal.Y, MinOriginY, MaxOriginY),
                    SanitizeRange(data.OriginReal.Z, -MaxCoordinateMagnitude, MaxCoordinateMagnitude)),
                Direction = NormalizeDirectionForLaunch(data.Direction),
                WindX = ClampFinite(data.WindX, -MaxWindComponent, MaxWindComponent),
                WindZ = ClampFinite(data.WindZ, -MaxWindComponent, MaxWindComponent),
            };
        }

        public static byte[] EncodeLaunch(in FlareLaunchData data)
        {
            if (data.FlareUid == 0u)
                throw new ArgumentOutOfRangeException("FlareUid", "FlareUid must be non-zero.");

            FlareLaunchData safe = SanitizeLaunch(data);

            byte[] buffer = new byte[LaunchPayloadBytes];
            using (var ms = new MemoryStream(buffer, writable: true))
            using (var bw = new BinaryWriter(ms, Encoding.UTF8, leaveOpen: false))
            {
                bw.Write(PayloadFormatVersion);
                bw.Write(safe.FlareUid);
                bw.Write((byte)safe.Color);
                bw.Write(safe.FromBoat ? FlagFromBoat : (byte)0);
                bw.Write(safe.BoatIndex);
                bw.Write(safe.FiredAtUtcMs);
                bw.Write(safe.OriginReal.X);
                bw.Write(safe.OriginReal.Y);
                bw.Write(safe.OriginReal.Z);
                bw.Write(safe.Direction.X);
                bw.Write(safe.Direction.Y);
                bw.Write(safe.Direction.Z);
                bw.Write(safe.WindX);
                bw.Write(safe.WindZ);
            }
            return buffer;
        }

        public static bool TryDecodeLaunch(byte[] raw, out FlareLaunchData data)
        {
            data = default(FlareLaunchData);
            if (raw == null || raw.Length != LaunchPayloadBytes)
                return false;

            try
            {
                using (var ms = new MemoryStream(raw, writable: false))
                using (var br = new BinaryReader(ms, Encoding.UTF8, leaveOpen: false))
                {
                    byte ver = br.ReadByte();
                    if (ver != PayloadFormatVersion)
                        return false;

                    uint flareUid = br.ReadUInt32();
                    byte rawColor = br.ReadByte();
                    byte flags = br.ReadByte();
                    ushort boatIndex = br.ReadUInt16();
                    long firedAt = br.ReadInt64();
                    float ox = br.ReadSingle();
                    float oy = br.ReadSingle();
                    float oz = br.ReadSingle();
                    float dx = br.ReadSingle();
                    float dy = br.ReadSingle();
                    float dz = br.ReadSingle();
                    float wx = br.ReadSingle();
                    float wz = br.ReadSingle();

                    if (flareUid == 0u || !FlarePalette.IsValid(rawColor) || (flags & ~FlagFromBoat) != 0 || firedAt < 0L)
                        return false;

                    bool fromBoat = (flags & FlagFromBoat) != 0;
                    if ((fromBoat && boatIndex == NoBoatIndex) || (!fromBoat && boatIndex != NoBoatIndex))
                        return false;

                    if (!IsValidHorizCoord(ox) || !IsValidOriginY(oy) || !IsValidHorizCoord(oz))
                        return false;

                    if (!IsFinite(dx) || !IsFinite(dy) || !IsFinite(dz) || !IsFinite(wx) || !IsFinite(wz))
                        return false;

                    double dirLenSq = (double)dx * dx + (double)dy * dy + (double)dz * dz;
                    if (double.IsNaN(dirLenSq) || double.IsInfinity(dirLenSq) || dirLenSq < 0.25 || dirLenSq > 4.0)
                        return false;

                    double invLen = 1.0 / Math.Sqrt(dirLenSq);
                    float nx = (float)(dx * invLen);
                    float ny = (float)(dy * invLen);
                    float nz = (float)(dz * invLen);

                    if (!IsFinite(nx) || !IsFinite(ny) || !IsFinite(nz) || ny < MinDecodedDirY)
                        return false;

                    data = new FlareLaunchData
                    {
                        FlareUid = flareUid,
                        Color = (FlareColor)rawColor,
                        FromBoat = fromBoat,
                        BoatIndex = boatIndex,
                        FiredAtUtcMs = firedAt,
                        OriginReal = new FlareVec3(ox, oy, oz),
                        Direction = new FlareVec3(nx, ny, nz),
                        WindX = ClampFinite(wx, -MaxWindComponent, MaxWindComponent),
                        WindZ = ClampFinite(wz, -MaxWindComponent, MaxWindComponent),
                    };
                    return true;
                }
            }
            catch
            {
                data = default(FlareLaunchData);
                return false;
            }
        }

        private static FlareVec3 NormalizeDirectionForLaunch(FlareVec3 dir)
        {
            if (!IsFinite(dir.X) || !IsFinite(dir.Y) || !IsFinite(dir.Z))
                return new FlareVec3(0f, 1f, 0f);

            double lenSq = (double)dir.X * dir.X + (double)dir.Y * dir.Y + (double)dir.Z * dir.Z;
            if (lenSq < 1e-6 || double.IsNaN(lenSq) || double.IsInfinity(lenSq))
                return new FlareVec3(0f, 1f, 0f);

            double invLen = 1.0 / Math.Sqrt(lenSq);
            double nx = dir.X * invLen;
            double ny = dir.Y * invLen;
            double nz = dir.Z * invLen;

            if (ny < MinLaunchDirY)
            {
                double horizLenSq = nx * nx + nz * nz;
                double targetHoriz = Math.Sqrt(1.0 - (double)MinLaunchDirY * MinLaunchDirY);
                if (horizLenSq < 1e-6)
                    return new FlareVec3(0f, 1f, 0f);
                double horizScale = targetHoriz / Math.Sqrt(horizLenSq);
                nx *= horizScale;
                ny = MinLaunchDirY;
                nz *= horizScale;
            }
            return new FlareVec3((float)nx, (float)ny, (float)nz);
        }

        private static bool IsFinite(float v) => !float.IsNaN(v) && !float.IsInfinity(v);

        private static bool IsValidHorizCoord(float v) => IsFinite(v) && Math.Abs(v) <= MaxCoordinateMagnitude;

        private static bool IsValidOriginY(float v) => IsFinite(v) && v >= MinOriginY && v <= MaxOriginY;

        private static float SanitizeRange(float v, float min, float max) => ClampFinite(v, min, max);

        private static float ClampFinite(float v, float min, float max)
        {
            if (!IsFinite(v)) return 0f;
            if (v < min) return min;
            if (v > max) return max;
            return v;
        }
    }

    public sealed class FlareDeduplicator
    {
        public const int DefaultCapacity = 128;

        private readonly int _capacity;
        private readonly Queue<uint> _order = new Queue<uint>();
        private readonly HashSet<uint> _seen = new HashSet<uint>();

        public FlareDeduplicator(int capacity = DefaultCapacity)
        {
            _capacity = capacity > 0 ? capacity : DefaultCapacity;
        }

        public bool Contains(uint flareUid)
        {
            return flareUid != 0u && _seen.Contains(flareUid);
        }

        public bool TryMarkSeen(uint flareUid)
        {
            if (flareUid == 0u || !_seen.Add(flareUid))
                return false;

            _order.Enqueue(flareUid);
            while (_order.Count > _capacity)
            {
                uint evicted = _order.Dequeue();
                _seen.Remove(evicted);
            }
            return true;
        }

        public void Clear()
        {
            _order.Clear();
            _seen.Clear();
        }
    }
}
