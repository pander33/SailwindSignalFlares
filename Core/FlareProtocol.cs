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
        public const ushort SchemaVersion = 1;
        public const byte PayloadFormatVersion = 1;

        public const ushort MsgFlareLaunched = 1;
        public const ushort KeyPreferredColor = 1;
        public const ushort KeyLastActiveFlare = 2;

        public const int LaunchPayloadBytes = 49;
        public const int PreferredColorBytes = 2;
        public const float MaxCoordinateMagnitude = 1e7f;
        public const float MaxWindComponent = 45f;
        public const float MinLaunchDirY = 0.35f;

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
            if (raw == null || raw.Length < PreferredColorBytes)
                return false;
            if (raw[0] != PayloadFormatVersion || !FlarePalette.IsValid(raw[1]))
                return false;

            color = (FlareColor)raw[1];
            return true;
        }

        public static byte[] EncodeLaunch(in FlareLaunchData data)
        {
            if (data.FlareUid == 0u)
                throw new ArgumentOutOfRangeException("FlareUid", "FlareUid must be non-zero.");

            FlareColor safeColor = FlarePalette.Sanitize(data.Color);
            FlareVec3 safeDir = NormalizeDirectionForLaunch(data.Direction);
            float safeOriginX = SanitizeCoord(data.OriginReal.X);
            float safeOriginY = SanitizeCoord(data.OriginReal.Y);
            float safeOriginZ = SanitizeCoord(data.OriginReal.Z);
            float safeWindX = ClampFinite(data.WindX, -MaxWindComponent, MaxWindComponent);
            float safeWindZ = ClampFinite(data.WindZ, -MaxWindComponent, MaxWindComponent);
            long safeTimestamp = data.FiredAtUtcMs > 0L ? data.FiredAtUtcMs : 0L;

            byte[] buffer = new byte[LaunchPayloadBytes];
            using (var ms = new MemoryStream(buffer, writable: true))
            using (var bw = new BinaryWriter(ms, Encoding.UTF8, leaveOpen: false))
            {
                bw.Write(PayloadFormatVersion);
                bw.Write(data.FlareUid);
                bw.Write((byte)safeColor);
                bw.Write(data.FromBoat ? FlagFromBoat : (byte)0);
                bw.Write(data.BoatIndex);
                bw.Write(safeTimestamp);
                bw.Write(safeOriginX);
                bw.Write(safeOriginY);
                bw.Write(safeOriginZ);
                bw.Write(safeDir.X);
                bw.Write(safeDir.Y);
                bw.Write(safeDir.Z);
                bw.Write(safeWindX);
                bw.Write(safeWindZ);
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

                    if (flareUid == 0u || !FlarePalette.IsValid(rawColor) || firedAt < 0L)
                        return false;

                    if (!IsValidCoord(ox) || !IsValidCoord(oy) || !IsValidCoord(oz))
                        return false;

                    if (!IsFinite(dx) || !IsFinite(dy) || !IsFinite(dz) || !IsFinite(wx) || !IsFinite(wz))
                        return false;

                    float dirLenSq = dx * dx + dy * dy + dz * dz;
                    if (dirLenSq < 0.25f || dirLenSq > 4.0f || dy < 0.2f)
                        return false;

                    float invLen = 1.0f / (float)Math.Sqrt(dirLenSq);
                    data = new FlareLaunchData
                    {
                        FlareUid = flareUid,
                        Color = (FlareColor)rawColor,
                        FromBoat = (flags & FlagFromBoat) != 0,
                        BoatIndex = boatIndex,
                        FiredAtUtcMs = firedAt,
                        OriginReal = new FlareVec3(ox, oy, oz),
                        Direction = new FlareVec3(dx * invLen, dy * invLen, dz * invLen),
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

            float lenSq = dir.SqrMagnitude;
            if (lenSq < 1e-6f)
                return new FlareVec3(0f, 1f, 0f);

            float invLen = 1.0f / (float)Math.Sqrt(lenSq);
            float nx = dir.X * invLen;
            float ny = dir.Y * invLen;
            float nz = dir.Z * invLen;

            if (ny < MinLaunchDirY)
            {
                float horizLenSq = nx * nx + nz * nz;
                float targetHoriz = (float)Math.Sqrt(1.0 - MinLaunchDirY * MinLaunchDirY);
                if (horizLenSq < 1e-6f)
                    return new FlareVec3(0f, 1f, 0f);
                float horizScale = targetHoriz / (float)Math.Sqrt(horizLenSq);
                nx *= horizScale;
                ny = MinLaunchDirY;
                nz *= horizScale;
            }
            return new FlareVec3(nx, ny, nz);
        }

        private static bool IsFinite(float v) => !float.IsNaN(v) && !float.IsInfinity(v);

        private static bool IsValidCoord(float v) => IsFinite(v) && Math.Abs(v) <= MaxCoordinateMagnitude;

        private static float SanitizeCoord(float v)
        {
            return IsFinite(v) ? ClampFinite(v, -MaxCoordinateMagnitude, MaxCoordinateMagnitude) : 0f;
        }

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
