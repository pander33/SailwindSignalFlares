using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using SailwindCoop.ModBridge;
using SailwindSignalFlares.Core;

namespace FlareSmoke
{
    internal static class Program
    {
        private static int _passed;
        private static int _failed;

        private static string _gameDir;
        private static string _coopPluginPath;

        private static int Main(string[] args)
        {
            _gameDir = ResolveGameDir();
            RegisterAssemblyResolver();

            RunTest("FlarePalette cycling & validation", TestPalette);
            RunTest("FlareProtocol launch round-trips & validation", TestProtocolLaunchRoundTrips);
            RunTest("FlareProtocol preferred color round-trip", TestPreferredColorRoundTrip);
            RunTest("FlareDeduplicator capacity & eviction", TestDeduplicator);
            RunTest("FlareBallistics ascent continuity, wind drift, luminosity & quench", TestBallistics);
            RunTest("CoopModBridge binds to SailwindCoop.dll & registers ClientOptional mod", TestLiveCoopBridgeBinding);

            Console.WriteLine();
            Console.WriteLine("FlareSmoke summary: " + _passed + " passed, " + _failed + " failed.");
            return _failed == 0 ? 0 : 1;
        }

        private static void RunTest(string name, Action body)
        {
            try
            {
                body();
                _passed++;
                Console.WriteLine("[PASS] " + name);
            }
            catch (Exception ex)
            {
                _failed++;
                Console.WriteLine("[FAIL] " + name + ": " + ex);
            }
        }

        private static void Assert(bool cond, string message)
        {
            if (!cond)
                throw new Exception(message);
        }

        private static void TestPalette()
        {
            FlareColor c = FlareColor.DistressRed;
            var seen = new List<FlareColor>();
            for (int i = 0; i < FlarePalette.Count; i++)
            {
                Assert(FlarePalette.IsValid((byte)c), "Expected valid color: " + c);
                Assert(!string.IsNullOrEmpty(FlarePalette.DisplayName(c)), "Empty display name for " + c);
                FlareRgb primary = FlarePalette.PrimaryRgb(c);
                FlareRgb hot = FlarePalette.HotCoreRgb(c);
                Assert(primary.R >= 0f && primary.G >= 0f && primary.B >= 0f, "Invalid RGB");
                Assert(hot.R >= primary.R && hot.G >= primary.G && hot.B >= primary.B, "Hot core should be brighter than primary for " + c);
                seen.Add(c);
                c = FlarePalette.CycleNext(c);
            }
            Assert(c == FlareColor.DistressRed, "Expected CycleNext to wrap back to DistressRed");
            Assert(seen.Count == 4, "Expected 4 distinct palette colors");
            Assert(FlarePalette.LightRangeMultiplier(FlareColor.IlluminationWhite) > 1.2f, "IlluminationWhite should have wider light range");
            Assert(!FlarePalette.IsValid(99), "Expected color 99 invalid");
            Assert(FlarePalette.CycleNext((FlareColor)99) == FlareColor.DistressRed, "Expected invalid CycleNext fallback to DistressRed");
        }

        private static void TestProtocolLaunchRoundTrips()
        {
            FlareColor[] allColors =
            {
                FlareColor.DistressRed,
                FlareColor.RendezvousGreen,
                FlareColor.IlluminationWhite,
                FlareColor.WarningAmber,
            };

            for (int i = 0; i < allColors.Length; i++)
            {
                var input = new FlareLaunchData
                {
                    FlareUid = 100u + (uint)i,
                    Color = allColors[i],
                    FromBoat = (i % 2) == 0,
                    BoatIndex = (i % 2) == 0 ? (ushort)(i + 3) : ushort.MaxValue,
                    FiredAtUtcMs = 1796540000000L + i * 250L,
                    OriginReal = new FlareVec3(-4521.5f + i * 1200f, 3.25f, 89123.75f - i * 400f),
                    Direction = new FlareVec3(0.30f, 0.90f, -0.31622776f),
                    WindX = 62.0f,   // clamped to +45
                    WindZ = -80.0f,  // clamped to -45
                };

                byte[] wire = FlareProtocol.EncodeLaunch(input);
                Assert(wire.Length == FlareProtocol.LaunchPayloadBytes, "Expected 49-byte wire payload");
                Assert(FlareProtocol.TryDecodeLaunch(wire, out FlareLaunchData decoded), "Expected round-trip decode to succeed for " + allColors[i]);
                Assert(decoded.FlareUid == input.FlareUid, "FlareUid mismatch");
                Assert(decoded.Color == input.Color, "Color mismatch");
                Assert(decoded.FromBoat == input.FromBoat, "FromBoat mismatch");
                Assert(decoded.BoatIndex == input.BoatIndex, "BoatIndex mismatch");
                Assert(decoded.FiredAtUtcMs == input.FiredAtUtcMs, "FiredAtUtcMs mismatch");
                Assert(Math.Abs(decoded.OriginReal.X - input.OriginReal.X) < 0.001f, "OriginX mismatch");
                Assert(Math.Abs(decoded.OriginReal.Y - input.OriginReal.Y) < 0.001f, "OriginY mismatch");
                Assert(Math.Abs(decoded.OriginReal.Z - input.OriginReal.Z) < 0.001f, "OriginZ mismatch");
                Assert(Math.Abs(decoded.Direction.SqrMagnitude - 1.0f) < 0.001f, "Direction not normalized");
                Assert(Math.Abs(decoded.WindX - FlareProtocol.MaxWindComponent) < 0.001f, "WindX clamp mismatch");
                Assert(Math.Abs(decoded.WindZ + FlareProtocol.MaxWindComponent) < 0.001f, "WindZ clamp mismatch");

                // Verify truncated, wrong-version, zero-UID, invalid color, NaN, out-of-bounds, and downward vectors are rejected
                Assert(!FlareProtocol.TryDecodeLaunch(null, out _), "Null should fail");
                Assert(!FlareProtocol.TryDecodeLaunch(new byte[48], out _), "48-byte truncated should fail");

                byte[] badVer = (byte[])wire.Clone();
                badVer[0] = 2;
                Assert(!FlareProtocol.TryDecodeLaunch(badVer, out _), "Wrong version should fail");

                byte[] zeroUid = (byte[])wire.Clone();
                zeroUid[1] = zeroUid[2] = zeroUid[3] = zeroUid[4] = 0;
                Assert(!FlareProtocol.TryDecodeLaunch(zeroUid, out _), "Zero FlareUid should fail");

                byte[] badColor = (byte[])wire.Clone();
                badColor[5] = 9;
                Assert(!FlareProtocol.TryDecodeLaunch(badColor, out _), "Invalid color should fail");

                byte[] nanOrigin = (byte[])wire.Clone();
                Buffer.BlockCopy(BitConverter.GetBytes(float.NaN), 0, nanOrigin, 17, 4);
                Assert(!FlareProtocol.TryDecodeLaunch(nanOrigin, out _), "NaN origin should fail");

                byte[] hugeOrigin = (byte[])wire.Clone();
                Buffer.BlockCopy(BitConverter.GetBytes(5e7f), 0, hugeOrigin, 17, 4);
                Assert(!FlareProtocol.TryDecodeLaunch(hugeOrigin, out _), "Out-of-bounds origin should fail");

                byte[] downDir = (byte[])wire.Clone();
                Buffer.BlockCopy(BitConverter.GetBytes(0f), 0, downDir, 29, 4);
                Buffer.BlockCopy(BitConverter.GetBytes(-0.9f), 0, downDir, 33, 4);
                Buffer.BlockCopy(BitConverter.GetBytes(0.43f), 0, downDir, 37, 4);
                Assert(!FlareProtocol.TryDecodeLaunch(downDir, out _), "Downward direction should fail");
            }
        }

        private static void TestPreferredColorRoundTrip()
        {
            foreach (FlareColor color in new[] { FlareColor.DistressRed, FlareColor.RendezvousGreen, FlareColor.IlluminationWhite, FlareColor.WarningAmber })
            {
                byte[] encoded = FlareProtocol.EncodePreferredColor(color);
                Assert(encoded.Length == FlareProtocol.PreferredColorBytes, "Preferred color should be 2 bytes");
                Assert(FlareProtocol.TryDecodePreferredColor(encoded, out FlareColor decoded) && decoded == color, "Preferred color mismatch");
            }
            Assert(!FlareProtocol.TryDecodePreferredColor(new byte[] { 1, 99 }, out _), "Invalid preferred color byte should fail");
            Assert(!FlareProtocol.TryDecodePreferredColor(new byte[] { 2, 0 }, out _), "Wrong version byte should fail");
        }

        private static void TestDeduplicator()
        {
            var dedup = new FlareDeduplicator(128);
            Assert(!dedup.TryMarkSeen(0u), "0 UID must be rejected");
            Assert(dedup.TryMarkSeen(1u), "First insert of UID 1 should succeed");
            Assert(!dedup.TryMarkSeen(1u), "Duplicate UID 1 should fail");

            for (uint uid = 2u; uid <= 129u; uid++)
                Assert(dedup.TryMarkSeen(uid), "Insert UID " + uid + " failed");

            // UID 1 should have been evicted once 128 newer entries filled the ring
            Assert(dedup.TryMarkSeen(1u), "UID 1 should be evicted after > 128 inserts");
            Assert(dedup.TryMarkSeen(2u), "UID 2 should be evicted after UID 1 re-insertion");

            dedup.Clear();
            Assert(dedup.TryMarkSeen(129u), "Clear should allow previous UIDs again");
        }

        private static void TestBallistics()
        {
            var launch = new FlareLaunchData
            {
                FlareUid = 42u,
                Color = FlareColor.DistressRed,
                FromBoat = true,
                BoatIndex = 0,
                FiredAtUtcMs = 1000L,
                OriginReal = new FlareVec3(100f, 3.0f, -200f),
                Direction = new FlareVec3(0.25f, 0.90f, 0.3570714f),
                WindX = 12.0f,
                WindZ = -8.0f,
            };

            FlareKinematicsSample beforeApex = FlareBallistics.Evaluate(launch, FlareBallistics.AscentDurationSeconds - 0.0001f);
            FlareKinematicsSample atApex = FlareBallistics.Evaluate(launch, FlareBallistics.AscentDurationSeconds);
            FlareKinematicsSample afterApex = FlareBallistics.Evaluate(launch, FlareBallistics.AscentDurationSeconds + 0.0001f);

            Assert(!beforeApex.ParachuteDeployed, "Should not deploy parachute before AscentDurationSeconds");
            Assert(atApex.ParachuteDeployed && afterApex.ParachuteDeployed, "Should deploy parachute at AscentDurationSeconds");
            Assert(atApex.RealPosition.Y > 80f, "Expected positive apex altitude > 80 m, got " + atApex.RealPosition.Y);

            float dxJump = afterApex.RealPosition.X - beforeApex.RealPosition.X;
            float dyJump = afterApex.RealPosition.Y - beforeApex.RealPosition.Y;
            float dzJump = afterApex.RealPosition.Z - beforeApex.RealPosition.Z;
            float distJump = (float)Math.Sqrt(dxJump * dxJump + dyJump * dyJump + dzJump * dzJump);
            Assert(distJump < 0.05f, "Expected continuous transition at parachute deploy, jump=" + distJump);

            // Luminosity stages
            Assert(beforeApex.Luminosity < 0.4f, "Ascent luminosity should be subdued propellant glow");
            FlareKinematicsSample pop = FlareBallistics.Evaluate(launch, FlareBallistics.AscentDurationSeconds + 0.02f);
            Assert(pop.Luminosity > 1.1f, "Expected bright ignition pop > 1.1, got " + pop.Luminosity);

            // Wind drift check over 10s of parachute descent
            FlareKinematicsSample para10 = FlareBallistics.Evaluate(launch, FlareBallistics.AscentDurationSeconds + 10.0f);
            Assert(!para10.ExpiredOrQuenched, "Should still be burning after 12.35s");
            Assert(para10.RealPosition.X > atApex.RealPosition.X + 35f, "Expected +X wind drift");
            Assert(para10.RealPosition.Z < atApex.RealPosition.Z - 20f, "Expected -Z wind drift");
            Assert(para10.RealPosition.Y < atApex.RealPosition.Y - 30f, "Expected steady sink during descent");

            // Total expiration check
            FlareKinematicsSample expired = FlareBallistics.Evaluate(launch, FlareBallistics.TotalDurationSeconds + 0.1f);
            Assert(expired.ExpiredOrQuenched && expired.Luminosity == 0f, "Should expire after TotalDurationSeconds");

            // Sea-level quench check: low-angle flare drops into the sea mid-descent
            var lowLaunch = new FlareLaunchData
            {
                FlareUid = 77u,
                Color = FlareColor.IlluminationWhite,
                OriginReal = new FlareVec3(0f, 1.5f, 0f),
                Direction = new FlareVec3(0.9367f, 0.35f, 0f),
                WindX = 0f,
                WindZ = 0f,
                FiredAtUtcMs = 1000L,
            };
            FlareKinematicsSample lowApex = FlareBallistics.Evaluate(lowLaunch, FlareBallistics.AscentDurationSeconds);
            Assert(!lowApex.ExpiredOrQuenched && lowApex.RealPosition.Y > 25f, "Low-angle apex should climb clear above sea");
            FlareKinematicsSample quenchedInSea = FlareBallistics.Evaluate(lowLaunch, 12.5f);
            Assert(quenchedInSea.ExpiredOrQuenched && quenchedInSea.RealPosition.Y <= FlareBallistics.SeaQuenchHeightY,
                "Expected sea quench when Y <= 0.20f during descent");
        }

        private static void TestLiveCoopBridgeBinding()
        {
            string coopDll = ResolveCoopPluginPath();
            Assert(!string.IsNullOrEmpty(coopDll) && File.Exists(coopDll),
                "SailwindCoop.dll not found (set SAILWINDCOOP_DLL or build bin\\Full\\SailwindCoop.dll).");

            _coopPluginPath = coopDll;
            Assembly coopAsm = Assembly.LoadFrom(coopDll);

            Assert(CoopModBridge.IsCoopLoaded, "Expected CoopModBridge.IsCoopLoaded == true after loading " + coopDll);
            Assert(CoopModBridge.BridgeApiVersion == 1, "Expected BridgeApiVersion == 1, got " + CoopModBridge.BridgeApiVersion);

            var bridge = new CoopModBridge(
                modGuid: "com.pander33.sailwind.signalflares",
                displayName: "Signal Flares",
                modVersion: "1.0.0",
                schemaVersion: FlareProtocol.SchemaVersion,
                requirementPolicy: CoopModBridge.PolicyClientOptional);

            Assert(bridge.ModId != 0u, "Expected non-zero CRC32 ModId from SailwindCoop");

            byte[] received = null;
            ushort receivedMsgId = 0;
            bool registered = bridge.RegisterPacketHandler(FlareProtocol.MsgFlareLaunched, true, (senderNet, msgId, reliable, payload) =>
            {
                receivedMsgId = msgId;
                received = payload;
            });
            Assert(registered, "Expected RegisterPacketHandler == true");

            // Verify CoopModApi.TryGetModHandle sees the registered ClientOptional mod
            Type modApiType = coopAsm.GetType("SailwindCoop.ModApi.CoopModApi", throwOnError: true);
            MethodInfo tryGetHandle = modApiType.GetMethod("TryGetModHandle", BindingFlags.Public | BindingFlags.Static);
            object[] args = { "com.pander33.sailwind.signalflares", null };
            bool found = (bool)tryGetHandle.Invoke(null, args);
            Assert(found && args[1] != null, "Expected CoopModApi.TryGetModHandle to find registered Signal Flares handle");

            object handle = args[1];
            uint handleModId = (uint)handle.GetType().GetProperty("ModId", BindingFlags.Instance | BindingFlags.Public).GetValue(handle, null);
            Assert(handleModId == bridge.ModId, "Handle ModId mismatch");

            FieldInfo specField = handle.GetType().GetField("Spec", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
            object spec = specField != null ? specField.GetValue(handle) : null;
            Assert(spec != null, "Expected ModRegistrationSpec on handle");
            object req = spec.GetType().GetProperty("Requirement")?.GetValue(spec, null);
            Assert(string.Equals(req?.ToString(), "ClientOptional", StringComparison.Ordinal), "Expected ClientOptional policy, got " + req);

            // Exercise offline loopback through SailwindCoop's ModApiRuntime.Tick without Unity ECalls
            var shot = new FlareLaunchData
            {
                FlareUid = 512u,
                Color = FlareColor.WarningAmber,
                FromBoat = true,
                BoatIndex = 1,
                FiredAtUtcMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
                OriginReal = new FlareVec3(12f, 4f, -30f),
                Direction = new FlareVec3(0f, 1f, 0f),
                WindX = 3f,
                WindZ = -1f,
            };
            byte[] encodedShot = FlareProtocol.EncodeLaunch(shot);
            bridge.SendPacket(CoopModBridge.RouteToBubbleLeader, FlareProtocol.MsgFlareLaunched, encodedShot, reliable: true);

            Type rtType = coopAsm.GetType("SailwindCoop.ModApi.ModApiRuntime", throwOnError: true);
            rtType.GetMethod("Tick", BindingFlags.Public | BindingFlags.Static).Invoke(null, new object[] { 0.016f });

            Assert(receivedMsgId == FlareProtocol.MsgFlareLaunched && received != null && received.Length == FlareProtocol.LaunchPayloadBytes,
                "Expected bound packet loopback through SailwindCoop ModApiRuntime.Tick");
            Assert(FlareProtocol.TryDecodeLaunch(received, out FlareLaunchData decodedShot) && decodedShot.FlareUid == 512u,
                "Decoded loopback launch payload mismatch");
        }

        private static string ResolveGameDir()
        {
            string env = Environment.GetEnvironmentVariable("SAILWIND_DIR");
            if (!string.IsNullOrEmpty(env) && Directory.Exists(env))
                return env;

            foreach (AssemblyMetadataAttribute attr in typeof(Program).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>())
            {
                if (attr.Key == "GameDir" && !string.IsNullOrEmpty(attr.Value) && Directory.Exists(attr.Value))
                    return attr.Value;
            }

            return @"D:\SteamLibrary\steamapps\common\Sailwind";
        }

        private static string ResolveCoopPluginPath()
        {
            string env = Environment.GetEnvironmentVariable("SAILWINDCOOP_DLL");
            if (!string.IsNullOrEmpty(env))
                return env;

            string repoRoot = Path.GetFullPath(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "..", "..", "..", "..", ".."));
            string[] candidates =
            {
                Path.Combine(_gameDir, "BepInEx", "plugins", "SailwindCoop", "SailwindCoop.dll"),
                Path.Combine(_gameDir, "SailwindCoop", "bin", "Full", "SailwindCoop.dll"),
                Path.Combine(_gameDir, "SailwindCoop", "bin", "Debug", "SailwindCoop.dll"),
                Path.Combine(repoRoot, "..", "SailwindCoop", "bin", "Full", "SailwindCoop.dll"),
            };

            for (int i = 0; i < candidates.Length; i++)
            {
                if (File.Exists(candidates[i]))
                    return Path.GetFullPath(candidates[i]);
            }
            return "";
        }

        private static void RegisterAssemblyResolver()
        {
            string managedDir = Path.Combine(_gameDir, "Sailwind_Data", "Managed");
            string bepDir = Path.Combine(_gameDir, "BepInEx", "core");
            AppDomain.CurrentDomain.AssemblyResolve += (s, args) =>
            {
                string dllName = new AssemblyName(args.Name).Name + ".dll";
                string coopDir = !string.IsNullOrEmpty(_coopPluginPath) ? Path.GetDirectoryName(_coopPluginPath) : null;
                string[] dirs = { coopDir, AppDomain.CurrentDomain.BaseDirectory, managedDir, bepDir };
                for (int i = 0; i < dirs.Length; i++)
                {
                    if (string.IsNullOrEmpty(dirs[i])) continue;
                    string candidate = Path.Combine(dirs[i], dllName);
                    if (File.Exists(candidate))
                        return Assembly.LoadFrom(candidate);
                }
                return null;
            };
        }
    }
}
