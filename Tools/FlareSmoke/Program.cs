using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Text;
using SailwindCoop.ModBridge;
using SailwindSignalFlares;
using SailwindSignalFlares.Core;
using SailwindSignalFlares.Visuals;

namespace FlareSmoke
{
    [Serializable]
    internal sealed class SoloBridgeRunner : MarshalByRefObject
    {
        public void Execute(string gameDir)
        {
            string managedDir = Path.Combine(gameDir, "Sailwind_Data", "Managed");
            string bepDir = Path.Combine(gameDir, "BepInEx", "core");
            string baseDir = AppDomain.CurrentDomain.BaseDirectory;
            AppDomain.CurrentDomain.AssemblyResolve += (s, args) =>
            {
                string dllName = new AssemblyName(args.Name).Name + ".dll";
                if (string.Equals(dllName, "SailwindCoop.dll", StringComparison.OrdinalIgnoreCase))
                    return null;
                string[] dirs = { baseDir, managedDir, bepDir };
                for (int i = 0; i < dirs.Length; i++)
                {
                    string candidate = Path.Combine(dirs[i], dllName);
                    if (File.Exists(candidate))
                        return Assembly.LoadFrom(candidate);
                }
                return null;
            };

            RunChecks();
        }

        private static void RunChecks()
        {
            if (CoopModBridge.IsCoopLoaded)
                throw new Exception("Expected IsCoopLoaded == false in isolated Solo AppDomain");
            if (CoopModBridge.IsInSession)
                throw new Exception("Expected IsInSession == false offline");
            if (CoopModBridge.TryGetNetworkRunTimeMs(out Guid run, out long ms) || run != Guid.Empty || ms != 0)
                throw new Exception("Solo cannot invent a server run or clock");
            if (CoopModBridge.Topology != CoopModBridge.TopologyOffline)
                throw new Exception("Expected TopologyOffline == 0");

            var bridge = new CoopModBridge(
                modGuid: "com.pander33.sailwind.signalflares",
                displayName: "Signal Flares",
                modVersion: SignalFlaresPlugin.ModVersion,
                schemaVersion: FlareProtocol.SchemaVersion,
                requirementPolicy: CoopModBridge.PolicyWorldCritical, configFingerprint: FlareStock.Fingerprint);

            if (!bridge.SimulatesBoat(0))
                throw new Exception("Solo SimulatesBoat must return true");
            if (!bridge.CanControlItem(1u))
                throw new Exception("Solo CanControlItem must return true");

            bridge.SendPacket(CoopModBridge.RouteToAllSessionPeers, FlareProtocol.MsgFlareLaunched, new byte[] { 1 }, reliable: true);

            Guid pid = Guid.NewGuid();
            // A stale cleanup CAS must leave a replacement launch in the same active-effect slot.
            ushort effectKey = FlareProtocol.KeyLastActiveFlare;
            bridge.SetState(CoopModBridge.ScopePlayer, effectKey, new byte[] { 1 }, playerId: pid);
            if (!bridge.TryGetState(CoopModBridge.ScopePlayer, effectKey, out _, out uint oldRevision, playerId: pid))
                throw new Exception("fixture missing old active key");
            var lifetime = new FlareSessionState(FlareColor.DistressRed);
            lifetime.BeginSession(pid, false, FlareColor.DistressRed);
            lifetime.OnLocalBaselineActiveFlare(1.0, 0f, oldRevision);
            bridge.SetState(CoopModBridge.ScopePlayer, effectKey, new byte[] { 2 }, playerId: pid);
            lifetime.PollMaintenance(40f, true, false, out _, out _, out bool due, out _);
            uint expiredRevision = lifetime.TakeCleanupRevision();
            if (!due || expiredRevision != oldRevision)
                throw new Exception("expiry lost its observed old revision");
            byte cleanup = 255;
            bridge.SubmitSingleCas(CoopModBridge.ScopePlayer, effectKey, null, expiredRevision,
                (req, op, status, revs, err) => cleanup = status, playerId: pid);
            if (cleanup != CoopModBridge.ReceiptConflict ||
                !bridge.TryGetState(CoopModBridge.ScopePlayer, effectKey, out byte[] stillActive, out _, playerId: pid) || stillActive[0] != 2)
                throw new Exception("stale own-effect cleanup erased a newer launch");
            // Now receive B as a proper own baseline. Its own expiry deletes only B.
            if (!bridge.TryGetState(CoopModBridge.ScopePlayer, effectKey, out _, out uint newerRevision, playerId: pid))
                throw new Exception("new baseline fixture missing");
            var foreign = Guid.NewGuid();
            bridge.SetState(CoopModBridge.ScopePlayer, effectKey, new byte[] { 3 }, playerId: foreign);
            lifetime.OnLocalBaselineActiveFlare(1.0, 41f, newerRevision);
            lifetime.PollMaintenance(82f, true, false, out _, out _, out due, out _);
            expiredRevision = lifetime.TakeCleanupRevision();
            if (!due || expiredRevision != newerRevision)
                throw new Exception("subsequent baseline lost its own revision");
            bridge.SubmitSingleCas(CoopModBridge.ScopePlayer, effectKey, null, expiredRevision,
                (req, op, status, revs, err) => cleanup = status, playerId: pid);
            if (cleanup != CoopModBridge.ReceiptApplied ||
                bridge.TryGetState(CoopModBridge.ScopePlayer, effectKey, out _, out _, playerId: pid) ||
                !bridge.TryGetState(CoopModBridge.ScopePlayer, effectKey, out byte[] other, out _, playerId: foreign) ||
                other[0] != 3)
                throw new Exception("subsequent cleanup changed foreign player state");
            bool sawStateChanged = false;
            bridge.StateChanged += (sc, kId, b, v, item, p, scene, rev, del, fromServ, isBase, val) =>
            {
                if (sc == CoopModBridge.ScopePlayer && kId == FlareProtocol.KeyPreferredColor && !del && val.Length == 2)
                    sawStateChanged = true;
            };

            byte[] pref = FlareProtocol.EncodePreferredColor(FlareColor.RendezvousGreen);
            if (!bridge.SetState(CoopModBridge.ScopePlayer, FlareProtocol.KeyPreferredColor, pref, playerId: pid, visibility: CoopModBridge.VisibilityOwnerOnly))
                throw new Exception("Solo SetState failed");
            if (!sawStateChanged)
                throw new Exception("Solo StateChanged did not fire");

            if (!bridge.TryGetState(CoopModBridge.ScopePlayer, FlareProtocol.KeyPreferredColor, out byte[] got, out uint rev, playerId: pid) ||
                got == null || got.Length != 2 || got[1] != (byte)FlareColor.RendezvousGreen)
                throw new Exception("Solo TryGetState mismatch");

            byte casStatus = 255;
            bridge.SubmitSingleCas(CoopModBridge.ScopePlayer, FlareProtocol.KeyPreferredColor, FlareProtocol.EncodePreferredColor(FlareColor.WarningAmber), rev,
                (req, opId, st, revs, err) => { casStatus = st; }, playerId: pid);
            if (casStatus != CoopModBridge.ReceiptApplied)
                throw new Exception("Expected solo CAS Applied=0, got " + casStatus);

            byte conflictStatus = 255;
            bridge.SubmitSingleCas(CoopModBridge.ScopePlayer, FlareProtocol.KeyPreferredColor, pref, rev,
                (req, opId, st, revs, err) => { conflictStatus = st; }, playerId: pid);
            if (conflictStatus != CoopModBridge.ReceiptConflict)
                throw new Exception("Expected stale solo CAS Conflict=3, got " + conflictStatus);

            if (!bridge.SetState(CoopModBridge.ScopePlayer, FlareProtocol.KeyPreferredColor, null, playerId: pid))
                throw new Exception("Solo delete SetState(null) failed");
            if (bridge.TryGetState(CoopModBridge.ScopePlayer, FlareProtocol.KeyPreferredColor, out _, out _, playerId: pid))
                throw new Exception("Solo TryGetState should return false after delete");

            bool guardedRan = false;
            bridge.RunGuarded(() => { guardedRan = true; });
            bridge.RunGuarded(() => { throw new InvalidOperationException("solo guarded fault"); });
            if (!guardedRan)
                throw new Exception("Solo RunGuarded body did not run");
        }
    }

    internal static class Program
    {
        private static int _passed;
        private static int _failed;

        private static string _gameDir;
        private static string _coopPluginPath;

        private static int Main(string[] args)
        {
            bool soloOnly = args.Length == 1 && args[0] == "--solo";
            if (args.Length != 0 && !soloOnly)
            {
                Console.Error.WriteLine("Usage: FlareSmoke [--solo]");
                return 2;
            }
            _gameDir = ResolveGameDir();
            RegisterAssemblyResolver();

            RunTest("Release assembly and BepInEx plugin advertise the same version", TestReleaseIdentity);
            RunTest("Consumable boxes: 4 colours, 8 units, owned/held, invalid states", TestFlareStock);
            RunTest("Order receipts, reconnects and regional shelf keys", TestOrders);
            RunTest("Native game purchase, inventory and shop hook signatures", TestNativeHooks);
            RunTest("FlarePalette cycling & validation", TestPalette);
            RunTest("FlareProtocol launch round-trips, SanitizeLaunch & strict decoding", TestProtocolLaunchRoundTrips);
            RunTest("FlareProtocol preferred color exact-length round-trip", TestPreferredColorRoundTrip);
            RunTest("FlareDeduplicator capacity, Contains & eviction", TestDeduplicator);
            RunTest("FlareBallistics ascent continuity, wind drift, NaN/Inf guards & quench", TestBallistics);
            RunTest("Active expiry uses observed CAS revision and keeps newer state", TestOwnExpiryRevision);
            RunTest("Owned baseline expires by monotonic observation if no network clock arrives", TestOwnBaselineTimeout);
            RunTest("Persisted baseline applies live launch normalization", TestBaselineNormalization);
            RunTest("FlarePendingQueue run clock, restart, duplicate, skew and teleport grace", TestPendingQueue);
            RunTest("FlareSessionState anti-clobber, self-echo guard & TTL cleanup", TestSessionState);
            RunTest("WavDecoder & all 5 embedded CC0 real flare audio resources + variant picker", TestEmbeddedRealAudioAndWavDecoder);
            RunTest("CoopModBridge Solo/Offline fallback (isolated child AppDomain)", TestSoloBridgeChildDomain);
            if (!soloOnly)
            {
                RunTest("CoopModBridge binds to SailwindCoop.dll, registers WorldCritical & syncs state/packets", TestLiveCoopBridgeBinding);
                RunTest("Optional consumables bridge: exact delegate bindings and refused empty catalog", TestConsumableBridge);
            }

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

        private static void TestReleaseIdentity()
        {
            Assembly plugin = typeof(FlareStock).Assembly;
            string assemblyVersion = plugin.GetName().Version.ToString(3);
            Assert(assemblyVersion == SignalFlaresPlugin.ModVersion, "Assembly and ModApi registration versions differ");
            Type pluginType = plugin.GetType("SailwindSignalFlares.SignalFlaresPlugin", true);
            foreach (var attribute in CustomAttributeData.GetCustomAttributes(pluginType))
                if (attribute.AttributeType.FullName == "BepInEx.BepInPlugin")
                {
                    Assert((string)attribute.ConstructorArguments[2].Value == assemblyVersion,
                        "BepInEx vendor version differs from the release assembly");
                    return;
                }
            throw new Exception("Missing BepInEx plugin metadata");
        }

        private static void TestFlareStock()
        {
            for (int n = 0; n < 4; n++)
            {
                int box = FlareStock.FirstBox + n;
                int single = FlareStock.FirstSingle + n;
                Assert(FlareStock.ColorOf(box) == (FlareColor)n && FlareStock.ColorOf(single) == (FlareColor)n, "SKU colour");
                int stock = FlareStock.Capacity;
                for (int i = 0; i < 8; i++)
                {
                    Assert(FlareStock.TryTake(box, stock, true, true, out int next, out int granted), "take");
                    Assert(next == stock - 1 && granted == single, "amount or granted SKU");
                    Assert(FlareStock.CanUse(granted, 1, true, true), "held single");
                    stock = next;
                }
                Assert(!FlareStock.TryTake(box, stock, true, true, out _, out _), "ninth signal");
                Assert(!FlareStock.TryTake(box, 8, false, true, out _, out _), "unpaid box");
                Assert(!FlareStock.TryTake(box, 8, true, false, out _, out _), "busy hand");
                Assert(!FlareStock.CanUse(single, 1, true, false) && !FlareStock.CanUse(single, 1, false, true) &&
                    !FlareStock.CanUse(box, 1, true, true) && !FlareStock.CanUse(single, 0, true, true), "invalid use");
            }
            foreach (float amount in new[] { -1f, 0f, .5f, 2.5f, 9f, float.NaN, float.PositiveInfinity })
                Assert(!FlareStock.TryTake(FlareStock.FirstBox, amount, true, true, out _, out _), "invalid remainder");
            Assert(!FlareStock.TryTake(24559, 8, true, true, out _, out _) &&
                   !FlareStock.CanUse(24568, 1, true, true), "invalid prefabs");
        }

        private static void TestOrders()
        {
            var gate = new FlareOperationGate();
            Assert(gate.Begin(out string a) && Guid.TryParse(a, out _), "first order");
            Assert(!gate.Begin(out _) && !gate.Complete("stale"), "cancelled other order");
            Assert(gate.Complete(a) && !gate.Complete(a), "reply duplication");
            gate.Begin(out string lost);
            gate.Reset();
            Assert(gate.Begin(out string current) && !gate.Complete(lost) && gate.Complete(current), "old session");
            var culture = System.Threading.Thread.CurrentThread.CurrentCulture;
            try
            {
                System.Threading.Thread.CurrentThread.CurrentCulture = new System.Globalization.CultureInfo("ru-RU");
                Assert(FlareStock.OfferKey(9, 24561, 1.25f, 2.5f, -3f) == "9:1:1.25:2.5:-3", "locale-independent shelf");
                Assert(FlareStock.OfferKey(0, 24560, 0, 0, 0) != null && FlareStock.OfferKey(15, 24563, 0, 0, 0) != null,
                    "capital IDs");
                Assert(FlareStock.OfferKey(8, 24560, 0, 0, 0) == null && FlareStock.OfferKey(0, 24564, 0, 0, 0) == null &&
                    FlareStock.OfferKey(0, 24560, float.NaN, 0, 0) == null, "invalid shop");
            }
            finally { System.Threading.Thread.CurrentThread.CurrentCulture = culture; }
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
            bool threwZeroUid = false;
            try
            {
                FlareProtocol.EncodeLaunch(new FlareLaunchData { FlareUid = 0u, Direction = new FlareVec3(0f, 1f, 0f) });
            }
            catch (ArgumentOutOfRangeException)
            {
                threwZeroUid = true;
            }
            Assert(threwZeroUid, "EncodeLaunch must throw on FlareUid == 0");

            // SanitizeLaunch parity: clamped local struct matches decoded wire bytes identically
            var extremeLocal = new FlareLaunchData
            {
                FlareUid = 999u,
                Color = (FlareColor)200,
                FromBoat = true,
                BoatIndex = FlareProtocol.NoBoatIndex, // invalid boat index canonicalizes FromBoat=false
                FiredAtUtcMs = -50L,
                OriginReal = new FlareVec3(float.NaN, 9000f, -2e7f),
                Direction = new FlareVec3(1f, 0f, 0f), // horizontal -> lifted to MinLaunchDirY=0.35
                WindX = 120f,
                WindZ = float.PositiveInfinity,
            };
            FlareLaunchData sanitized = FlareProtocol.SanitizeLaunch(extremeLocal);
            Assert(sanitized.Color == FlareColor.DistressRed, "Sanitize Color fallback");
            Assert(!sanitized.FromBoat && sanitized.BoatIndex == FlareProtocol.NoBoatIndex, "Sanitize boat canonicalization");
            Assert(sanitized.FiredAtUtcMs == 0L, "Sanitize negative timestamp");
            Assert(Math.Abs(sanitized.OriginReal.X) < 0.001f && Math.Abs(sanitized.OriginReal.Y - FlareProtocol.MaxOriginY) < 0.001f &&
                   Math.Abs(sanitized.OriginReal.Z + FlareProtocol.MaxCoordinateMagnitude) < 1f, "Sanitize OriginReal");
            Assert(Math.Abs(sanitized.Direction.Y - FlareProtocol.MinLaunchDirY) < 0.001f, "Sanitize min Direction.Y");
            Assert(Math.Abs(sanitized.WindX - FlareProtocol.MaxWindComponent) < 0.001f && Math.Abs(sanitized.WindZ) < 0.001f, "Sanitize Wind");

            byte[] sanitizedWire = FlareProtocol.EncodeLaunch(extremeLocal);
            Assert(FlareProtocol.TryDecodeLaunch(sanitizedWire, out FlareLaunchData decodedSanitized), "Sanitized extreme wire should decode");
            Assert(Math.Abs(decodedSanitized.Direction.Y - sanitized.Direction.Y) < 0.0001f, "SanitizeLaunch parity mismatch");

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
                    BoatIndex = (i % 2) == 0 ? (ushort)(i + 3) : FlareProtocol.NoBoatIndex,
                    FiredAtUtcMs = 1796540000000L + i * 250L,
                    OriginReal = new FlareVec3(-4521.5f + i * 1200f, 3.25f, 89123.75f - i * 400f),
                    Direction = new FlareVec3(0.30f, 0.90f, -0.31622776f),
                    WindX = 62.0f,
                    WindZ = -80.0f,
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

                Assert(!FlareProtocol.TryDecodeLaunch(null, out _), "Null should fail");
                Assert(!FlareProtocol.TryDecodeLaunch(new byte[48], out _), "48-byte truncated should fail");
                Assert(!FlareProtocol.TryDecodeLaunch(new byte[50], out _), "50-byte trailing garbage should fail");

                byte[] badFlags = (byte[])wire.Clone();
                badFlags[6] = 0x02;
                Assert(!FlareProtocol.TryDecodeLaunch(badFlags, out _), "Unknown flag bits should fail");

                byte[] mismatchBoat = (byte[])wire.Clone();
                mismatchBoat[6] = 1; // FromBoat=true
                mismatchBoat[7] = 0xFF;
                mismatchBoat[8] = 0xFF; // BoatIndex=NoBoatIndex
                Assert(!FlareProtocol.TryDecodeLaunch(mismatchBoat, out _), "FromBoat=true with NoBoatIndex should fail");

                byte[] highOriginY = (byte[])wire.Clone();
                Buffer.BlockCopy(BitConverter.GetBytes(5000f), 0, highOriginY, 21, 4);
                Assert(!FlareProtocol.TryDecodeLaunch(highOriginY, out _), "OriginY > MaxOriginY should fail");

                // Post-normalization elevation check: |dir|=2.0 with raw dy=0.20 normalizes to ny=0.10 -> MUST fail
                byte[] lowNormDir = (byte[])wire.Clone();
                Buffer.BlockCopy(BitConverter.GetBytes(1.98997f), 0, lowNormDir, 29, 4);
                Buffer.BlockCopy(BitConverter.GetBytes(0.20f), 0, lowNormDir, 33, 4);
                Buffer.BlockCopy(BitConverter.GetBytes(0f), 0, lowNormDir, 37, 4);
                Assert(!FlareProtocol.TryDecodeLaunch(lowNormDir, out _), "Post-normalization ny=0.10 should be rejected");

                // Post-normalization elevation check: |dir|=0.503 with raw dy=0.18 normalizes to ny=0.358 -> MUST pass
                byte[] validShortDir = (byte[])wire.Clone();
                Buffer.BlockCopy(BitConverter.GetBytes(0.47f), 0, validShortDir, 29, 4);
                Buffer.BlockCopy(BitConverter.GetBytes(0.18f), 0, validShortDir, 33, 4);
                Buffer.BlockCopy(BitConverter.GetBytes(0f), 0, validShortDir, 37, 4);
                Assert(FlareProtocol.TryDecodeLaunch(validShortDir, out FlareLaunchData shortDecoded) && shortDecoded.Direction.Y >= FlareProtocol.MinDecodedDirY,
                    "Post-normalization ny=0.358 should be accepted");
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
            Assert(!FlareProtocol.TryDecodePreferredColor(new byte[] { 1, 0, 9 }, out _), "Trailing byte in PreferredColor should fail");
        }

        private static void TestDeduplicator()
        {
            var dedup = new FlareDeduplicator(128);
            Assert(!dedup.TryMarkSeen(0u), "0 UID must be rejected");
            Assert(dedup.TryMarkSeen(1u), "First insert of UID 1 should succeed");
            Assert(dedup.Contains(1u), "Contains should report UID 1");
            Assert(!dedup.TryMarkSeen(1u), "Duplicate UID 1 should fail");

            for (uint uid = 2u; uid <= 129u; uid++)
                Assert(dedup.TryMarkSeen(uid), "Insert UID " + uid + " failed");

            Assert(dedup.TryMarkSeen(1u), "UID 1 should be evicted after > 128 inserts");
            Assert(dedup.TryMarkSeen(2u), "UID 2 should be evicted after UID 1 re-insertion");

            dedup.Clear();
            Assert(!dedup.Contains(129u), "Clear should reset Contains");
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

            FlareKinematicsSample pop = FlareBallistics.Evaluate(launch, FlareBallistics.AscentDurationSeconds + 0.02f);
            Assert(pop.Luminosity > 1.1f, "Expected bright ignition pop > 1.1, got " + pop.Luminosity);

            FlareKinematicsSample para10 = FlareBallistics.Evaluate(launch, FlareBallistics.AscentDurationSeconds + 10.0f);
            Assert(!para10.ExpiredOrQuenched, "Should still be burning after 12.35s");
            Assert(para10.RealPosition.X > atApex.RealPosition.X + 35f, "Expected +X wind drift");
            Assert(para10.RealPosition.Z < atApex.RealPosition.Z - 20f, "Expected -Z wind drift");
            Assert(para10.RealPosition.Y < atApex.RealPosition.Y - 30f, "Expected steady sink during descent");

            FlareKinematicsSample nanSample = FlareBallistics.Evaluate(launch, float.NaN);
            Assert(nanSample.ExpiredOrQuenched && nanSample.Luminosity == 0f && !float.IsNaN(nanSample.RealPosition.X), "NaN age guard failed");
            FlareKinematicsSample infSample = FlareBallistics.Evaluate(launch, float.PositiveInfinity);
            Assert(infSample.ExpiredOrQuenched && infSample.Luminosity == 0f && !float.IsNaN(infSample.RealPosition.X), "Infinity age guard failed");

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
            FlareKinematicsSample quenchedInSea = FlareBallistics.Evaluate(lowLaunch, 12.5f);
            Assert(quenchedInSea.ExpiredOrQuenched && quenchedInSea.RealPosition.Y <= FlareBallistics.SeaQuenchHeightY,
                "Expected sea quench when Y <= 0.20f during descent");
        }

        private static void TestOwnExpiryRevision()
        {
            Guid pid = Guid.NewGuid();
            var state = new FlareSessionState(FlareColor.DistressRed);
            state.BeginSession(pid, false, FlareColor.DistressRed);
            var arm = typeof(FlareSessionState).GetMethod("OnLocalBaselineActiveFlare", new[] { typeof(double), typeof(float), typeof(uint) });
            var take = typeof(FlareSessionState).GetMethod("TakeCleanupRevision");
            Assert(arm != null && take != null, "cleanup timer must carry the actual baseline revision until CAS");
            void Arm(double age, float at, uint rev) => arm.Invoke(state, new object[] { age, at, rev });
            uint Take(float at)
            {
                state.PollMaintenance(at, true, false, out _, out _, out bool clear, out _);
                return clear ? (uint)take.Invoke(state, null) : 0u;
            }
            // Baseline revision 7 is active on a synchronized clock. Before its timer fires,
            // server commits a different active effect at revision 8; CAS(7) cannot erase it.
            Arm(1, 0, 7);
            uint currentRevision = 8; byte[] serverValue = { 8 };
            uint expired = Take(40);
            if (expired == currentRevision) serverValue = null;
            Assert(expired == 7 && serverValue != null, "active baseline expiration must target rev7, not latest rev8");
            Assert(Take(41) == 0, "expired witness is one-shot");

            // A subsequent baseline from that same key is now tracked separately.
            Arm(1, 42, 8);
            Assert(Take(43) == 0 && Take(80) == 8, "subsequent baseline has its own expiration revision");
            Arm(1, 81, 9);
            Arm(1, 82, 10);
            Assert(Take(120) == 10, "newer baseline replaces previous baseline timer and witness");

            // A locally published payload gains its witness only from a matching own-owner state
            // acknowledgement. Foreign or unrelated state must not be captured.
            var record = typeof(FlareSessionState).GetMethod("RecordPublishedActiveFlare");
            var observe = typeof(FlareSessionState).GetMethod("ObserveActivePublication");
            Assert(observe != null, "publication cleanup needs committed revision witness");
            byte[] local = { 1, 2, 3 };
            Arm(1, 120, 11);
            record.Invoke(state, new object[] { 121f, local });
            observe.Invoke(state, new object[] { Guid.NewGuid(), 11u, local });
            observe.Invoke(state, new object[] { pid, 12u, new byte[] { 9 } });
            observe.Invoke(state, new object[] { pid, 13u, local });
            observe.Invoke(state, new object[] { pid, 14u, new byte[] { 9 } });
            Assert(Take(160) == 13, "normal local publication expires only its confirmed own revision");
            record.Invoke(state, new object[] { 161f, local });
            Arm(1, 162, 15);
            Assert(Take(200) == 0, "unconfirmed local publish must not take another baseline revision");
            Arm(100, 201, 16); // expired A's deletion was queued
            Arm(1, 202, 17);   // B arrives before maintenance
            Assert(Take(203) == 0 && Take(240) == 17, "stale baseline A cannot force immediate retirement of active B");
        }

        private static void TestOwnBaselineTimeout()
        {
            var run = Guid.NewGuid();
            var stamp = new EffectRunStamp(run, 1000);
            var resolver = typeof(EffectRunStamp).GetMethod("TryResolveOwnBaseline");
            Assert(resolver != null, "owned C1 baseline with no network clock must have a finite lifetime");
            object[] args = { default(EffectRunStamp), 15d, 15d, 30d, 0d };
            Assert(!(bool)resolver.Invoke(stamp, args), "await first clock instead of guessing at admission");
            args[2] = 45.01d;
            Assert((bool)resolver.Invoke(stamp, args) && (double)args[4] < 0, "expired no-clock baseline must be retired");
            args[0] = new EffectRunStamp(run, 2500);
            args[2] = 16.5d;
            Assert((bool)resolver.Invoke(stamp, args) && (double)args[4] == 1.5d, "clock arrives within TTL: resolve normal age");
            args[0] = new EffectRunStamp(Guid.NewGuid(), 2500);
            Assert((bool)resolver.Invoke(stamp, args) && (double)args[4] < 0, "other server run is stale");
            args[0] = new EffectRunStamp(run, 2500);
            args[2] = 46d;
            Assert((bool)resolver.Invoke(stamp, args) && (double)args[4] < 0, "clock arriving after local TTL cannot revive");
        }

        private static void TestBaselineNormalization()
        {
            var run = Guid.NewGuid();
            var data = new FlareLaunchData
            {
                FlareUid = 94, Color = FlareColor.DistressRed,
                OriginReal = new FlareVec3(0, 5, 0), Direction = new FlareVec3(0, 1, 0),
            };
            var raw = FlareProtocol.EncodeLaunch(data);
            // Direction Y .345 passes wire validation (.34) but launch physics floors it to .35.
            int dir = 29;
            Buffer.BlockCopy(BitConverter.GetBytes((float)Math.Sqrt(1 - .345 * .345)), 0, raw, dir, 4);
            Buffer.BlockCopy(BitConverter.GetBytes(.345f), 0, raw, dir + 4, 4);
            byte[] baseline = new EffectRunStamp(run, 250).Wrap(raw);
            var decoder = typeof(FlareProtocol).GetMethod("TryDecodeBaseline");
            Assert(decoder != null, "state envelope must expose the same sanitizing decode as the live path");
            object[] args = { baseline, default(EffectRunStamp), default(FlareLaunchData) };
            Assert((bool)decoder.Invoke(null, args), "accept legal borderline input");
            var decoded = (FlareLaunchData)args[2];
            Assert(Math.Abs(decoded.Direction.Y - FlareProtocol.MinLaunchDirY) < .00001, "normalize before playback");
            args[0] = new byte[] { 0xC1 };
            Assert(!(bool)decoder.Invoke(null, args), "refuse truncated envelope");
        }

        private static void TestPendingQueue()
        {
            var dedup = new FlareDeduplicator();
            Guid run = Guid.NewGuid();
            EffectRunStamp Stamp(long t) => new EffectRunStamp(run, t);
            var queue = new FlarePendingQueue();

            var boatRealPos = new FlareVec3(50000f, 3f, 50000f);
            var preTeleportPos = new FlareVec3(0f, 3f, 0f); // 70 km away before Teleport.Tick

            var flare = new FlareLaunchData
            {
                FlareUid = 701u,
                Color = FlareColor.DistressRed,
                OriginReal = new FlareVec3(50020f, 3f, 50010f),
                Direction = new FlareVec3(0f, 1f, 0f),
                FiredAtUtcMs = 100_000L,
            };

            // 1. Baseline arrives while world is still loading (not deduped!)
            // The same one-second-old launch must render at age 1 regardless of sender wall clock.
            foreach (int skewMs in new[] { -30_000, -1000, 0, 1000, 30_000 })
            {
                var skewedLaunch = flare;
                skewedLaunch.FiredAtUtcMs = 100_000L + skewMs;
                var skewQueue = new FlarePendingQueue();
                float observedAge = -1f;
                byte[] live = FlareProtocol.EncodeLaunch(skewedLaunch);
                byte[] stamped = Stamp(100_000L).Wrap(live);
                Assert(EffectRunStamp.TryUnwrap(stamped, out var launchedAt, out var body), "decode state envelope");
                Assert(!EffectRunStamp.TryUnwrap(live, out _, out _) &&
                    !FlareProtocol.TryDecodeLaunch(stamped, out _), "old/new readers must not confuse state and live formats");
                Assert(FlareProtocol.TryDecodeLaunch(body, out skewedLaunch), "preserve current payload");
                skewQueue.Enqueue(skewedLaunch, true, 0, null, launchedAt);
                skewQueue.DrainReady(true, Stamp(101_000L), 0, boatRealPos, 8000, null, (l, age, sfx) => { observedAge = age; return true; });
                Assert(Math.Abs(observedAge - 1f) < 0.001f, "late join: wrong age at wall skew " + skewMs + ": " + observedAge);
            }

            // No sample yet: defer. Same tick in a new server run: discard, without marking
            // the UID. A real live arrival remains playable and is delivered exactly once.
            var restart = new FlarePendingQueue();
            var seen = new FlareDeduplicator();
            Assert(!restart.Enqueue(flare, true, 0, seen), "no clock on legacy baseline");
            Assert(restart.Enqueue(flare, true, 0, seen, Stamp(100_000)), "stamp a join baseline");
            int delivered = 0;
            void Drain(EffectRunStamp clock) => restart.DrainReady(true, clock, 0, boatRealPos, 8000, seen, (l, age, sfx) => { delivered++; return true; });
            Drain(default);
            Assert(restart.Count == 1 && delivered == 0, "wait for network clock");
            Drain(new EffectRunStamp(Guid.NewGuid(), 101_000));
            Assert(restart.Count == 0 && delivered == 0 && !seen.Contains(flare.FlareUid), "server restart cannot replay previous run");
            restart.Enqueue(flare, true, 0, seen, Stamp(1_000));
            Drain(Stamp(101_000));
            Assert(restart.Count == 0 && delivered == 0, "same run, truly expired");
            restart.Enqueue(flare, true, 0, seen, Stamp(100_000));
            Assert(restart.Enqueue(flare, false, 0, seen), "live wins over queued baseline");
            Drain(default);
            Assert(!restart.Enqueue(flare, true, 0, seen, Stamp(100_000)) && delivered == 1, "late baseline cannot duplicate live");

            Assert(queue.Enqueue(flare, isBaseline: true, nowRealtimeSec: 1.0, dedup: dedup, stamp: Stamp(100_000L)), "Enqueue baseline flare failed");
            int spawnedCount = 0;
            float spawnedAge = -1f;
            bool spawnedLaunchSfx = true;
            queue.DrainReady(false, Stamp(105_000L), 1.0, preTeleportPos, 8000f, dedup, (l, age, sfx) => { spawnedCount++; spawnedAge = age; spawnedLaunchSfx = sfx; return true; });
            Assert(spawnedCount == 0 && queue.Count == 1 && !dedup.Contains(701u), "Loading frame must keep entry queued without burning dedup");

            // 2. World finishes loading 3 frames (< 2.5s) before Teleport.Tick moves camera -> within baseline grace window, NOT culled!
            for (int f = 0; f < 3; f++)
                queue.DrainReady(true, Stamp(105_000L), 1.1 + f * 0.1, preTeleportPos, 8000f, dedup, (l, age, sfx) => { spawnedCount++; return true; });
            Assert(spawnedCount == 0 && queue.Count == 1 && !dedup.Contains(701u), "Pre-teleport grace window must hold baseline entry");

            // 3. Even if SpawnFlare temporarily refuses (returns false), entry stays queued and dedup is NOT burned
            bool acceptSpawn = false;
            queue.DrainReady(true, Stamp(105_000L), 1.4, boatRealPos, 8000f, dedup, (l, age, sfx) => acceptSpawn);
            Assert(queue.Count == 1 && !dedup.Contains(701u), "Failed SpawnFlare return false must preserve queue entry and dedup");

            // 4. Teleport lands player near boat -> spawns at age 5.0s with baseline SFX disabled!
            acceptSpawn = true;
            queue.DrainReady(true, Stamp(105_000L), 1.45, boatRealPos, 8000f, dedup, (l, age, sfx) => { spawnedCount++; spawnedAge = age; spawnedLaunchSfx = sfx; return acceptSpawn; });
            Assert(spawnedCount == 1 && Math.Abs(spawnedAge - 5.0f) < 0.01f && !spawnedLaunchSfx && queue.Count == 0 && dedup.Contains(701u),
                "Post-teleport drain failed");

            // 5. Small network-estimate jitter (-100 ms) is clamped to zero; clearly future stamps are refused
            var skewed = flare;
            skewed.FlareUid = 702u;
            Assert(queue.Enqueue(skewed, isBaseline: true, nowRealtimeSec: 2.0, dedup: dedup, stamp: Stamp(100_100L)), "Enqueue skewed failed");
            float skewedAge = -1f;
            queue.DrainReady(true, Stamp(100_000L), 2.0, boatRealPos, 8000f, dedup, (l, age, sfx) => { skewedAge = age; return true; });
            Assert(Math.Abs(skewedAge) < 0.001f, "-100ms network estimate should clamp age to 0s");

            var tooSkewed = flare;
            tooSkewed.FlareUid = 703u;
            Assert(queue.Enqueue(tooSkewed, isBaseline: true, nowRealtimeSec: 2.0, dedup: dedup, stamp: Stamp(125_000L)), "Enqueue extreme skew failed");
            int extremeCount = 0;
            queue.DrainReady(true, Stamp(100_000L), 2.0, boatRealPos, 8000f, dedup, (l, age, sfx) => { extremeCount++; return true; });
            Assert(extremeCount == 0 && queue.Count == 0, "-25s skewed flare should be dropped");

            // 6. Distant baseline flare is culled after SettledBaselineCullGraceSeconds (2.5s), and loading resets grace timer
            var farBaseFlare = flare;
            farBaseFlare.FlareUid = 704u;
            farBaseFlare.OriginReal = new FlareVec3(90000f, 3f, 90000f);
            Assert(queue.Enqueue(farBaseFlare, isBaseline: true, nowRealtimeSec: 2.0, dedup: dedup, stamp: Stamp(100_000L)), "Enqueue far baseline flare failed");
            queue.DrainReady(true, Stamp(102_000L), 2.0, boatRealPos, 8000f, dedup, (l, age, sfx) => true); // starts timer at 2.0
            queue.DrainReady(false, Stamp(104_000L), 4.0, boatRealPos, 8000f, dedup, (l, age, sfx) => true); // loading resets timer
            queue.DrainReady(true, Stamp(105_000L), 5.0, boatRealPos, 8000f, dedup, (l, age, sfx) => true); // restarts timer at 5.0
            Assert(queue.Count == 1, "Loading reset should keep baseline flare alive at t=5.0");
            queue.DrainReady(true, Stamp(107_600L), 7.6, boatRealPos, 8000f, dedup, (l, age, sfx) => { extremeCount++; return true; });
            Assert(extremeCount == 0 && queue.Count == 0 && dedup.Contains(704u), "Expected out-of-range baseline flare culled after 2.5s grace window");

            // 7. Live 12 km flare is NOT culled across >10 frames / >2.5s so sailing into 8 km spawns it cleanly!
            var distantLiveFlare = flare;
            distantLiveFlare.FlareUid = 705u;
            distantLiveFlare.OriginReal = new FlareVec3(62000f, 3f, 50000f); // 12 km from boatRealPos (50000, 3, 50000)
            Assert(queue.Enqueue(distantLiveFlare, isBaseline: false, nowRealtimeSec: 10.0, dedup: dedup), "Enqueue distant live flare failed");
            for (int f = 0; f < 25; f++)
                queue.DrainReady(true, Stamp(110_000L), 10.0 + f * 0.25, boatRealPos, 8000f, dedup, (l, age, sfx) => { extremeCount++; return true; });
            Assert(queue.Count == 1 && !dedup.Contains(705u), "Live 12 km flare must stay queued until observer sails inside 8 km or burnout");
            int liveInRangeCount = 0;
            queue.DrainReady(true, Stamp(116_500L), 16.5, new FlareVec3(55000f, 3f, 50000f), 8000f, dedup, (l, age, sfx) => { liveInRangeCount++; return true; });
            Assert(liveInRangeCount == 1 && queue.Count == 0 && dedup.Contains(705u), "Expected live flare to spawn once ship sailed within 8 km");
        }

        private static void TestSessionState()
        {
            Guid pid = Guid.NewGuid();
            var state = new FlareSessionState(FlareColor.DistressRed);

            // 1. BeginSession with NO server color cached yet (high-RTT P2P guest) must NOT emit a network clobber write!
            state.BeginSession(pid, hasServerColor: false, serverColor: FlareColor.DistressRed);
            state.PollMaintenance(10f, inSession: true, forceFlushColor: true, out bool flushNet, out bool flushCfg, out bool clearFlare, out byte[] defFlare);
            Assert(!flushNet && defFlare == null, "BeginSession without server color must NOT schedule an outbound SetState clobber");

            // 2. Baseline arriving >500ms later restores server color cleanly
            Assert(state.OnRemotePreferredColor(pid, FlareColor.IlluminationWhite, isBaseline: true, fromServerPlugin: false),
                "Late P2P baseline should restore IlluminationWhite");
            Assert(state.SelectedColor == FlareColor.IlluminationWhite, "SelectedColor mismatch");

            // 3. Rapid cycling marks dirty and blocks both self-echo (isBaseline=false) AND baseline races while dirty
            state.CycleColor(10.0f, inSession: true); // -> WarningAmber
            Assert(state.SelectedColor == FlareColor.WarningAmber, "Expected WarningAmber after cycle");
            Assert(!state.OnRemotePreferredColor(pid, FlareColor.IlluminationWhite, isBaseline: false, fromServerPlugin: false),
                "Self-echo must be ignored");
            Assert(!state.OnRemotePreferredColor(pid, FlareColor.DistressRed, isBaseline: true, fromServerPlugin: false),
                "Dirty state must block stale baseline overwrite");

            // Before debounce deadline -> still dirty; at +0.45s -> flushes network; at +1.25s -> flushes config
            state.PollMaintenance(10.20f, true, false, out flushNet, out flushCfg, out clearFlare, out _);
            Assert(!flushNet && !flushCfg, "Should debounce before deadlines");
            state.PollMaintenance(10.50f, true, false, out flushNet, out flushCfg, out clearFlare, out _);
            Assert(flushNet && !flushCfg, "Expected network flush after 0.45s");
            state.PollMaintenance(11.30f, true, false, out flushNet, out flushCfg, out clearFlare, out _);
            Assert(!flushNet && flushCfg, "Expected config flush after 1.25s");

            // 4. Published flare schedules server-state deletion after 27.5s, and 2nd flare extends TTL
            state.RecordPublishedActiveFlare(20.0f);
            state.RecordPublishedActiveFlare(25.0f); // 2nd flare extends clear time to 52.5s
            state.PollMaintenance(48.0f, true, false, out _, out _, out clearFlare, out _);
            Assert(!clearFlare, "Second flare should extend active TTL past 48.0s");
            state.PollMaintenance(53.0f, true, false, out _, out _, out clearFlare, out _);
            Assert(clearFlare, "Expired active flare state should trigger server delete after extended TTL");

            // 5. Reconnect baseline cleanup: expired local baseline deletes immediately; active local baseline deletes after remaining TTL
            state.EndSession();
            state.BeginSession(pid, hasServerColor: false, serverColor: FlareColor.DistressRed);
            state.OnLocalBaselineActiveFlare(ageSeconds: 40.0, nowUnscaled: 60.0f);
            state.PollMaintenance(60.0f, true, false, out _, out _, out clearFlare, out _);
            Assert(clearFlare, "Expired own KeyLastActiveFlare on reconnect should trigger immediate deletion");

            state.OnLocalBaselineActiveFlare(ageSeconds: 10.0, nowUnscaled: 70.0f); // ~17.5s remaining
            state.PollMaintenance(85.0f, true, false, out _, out _, out clearFlare, out _);
            Assert(!clearFlare, "Active own flare on reconnect must wait out remaining burn time");
            state.PollMaintenance(88.0f, true, false, out _, out _, out clearFlare, out _);
            Assert(clearFlare, "Own flare reconnected mid-flight should delete after remaining TTL");

            // 6. Pre-SessionStarted CycleColor + DeferActiveFlarePublish survive BeginSession and flush once LocalPlayerId arrives
            state.EndSession();
            state.CycleColor(90.0f, inSession: true); // -> DistressRed while LocalPlayerId == Guid.Empty
            state.DeferActiveFlarePublish(new byte[] { 1, 2, 3 }, 90.1f);
            state.BeginSession(pid, hasServerColor: true, serverColor: FlareColor.RendezvousGreen);
            Assert(state.SelectedColor == FlareColor.DistressRed, "Pre-session color cycle must NOT be clobbered by BeginSession");
            state.PollMaintenance(90.2f, true, false, out flushNet, out _, out _, out defFlare);
            Assert(flushNet && defFlare != null && defFlare.Length == 3, "BeginSession must flush pre-session color and deferred active flare");

            // 7. External config reload updates color and notifies network when in session
            state.OnExternalConfigColorChanged(FlareColor.RendezvousGreen, 100.0f, inSession: true);
            Assert(state.SelectedColor == FlareColor.RendezvousGreen && !state.ConfigDirty, "External config update mismatch");
            state.PollMaintenance(100.5f, true, false, out flushNet, out flushCfg, out _, out _);
            Assert(flushNet && !flushCfg, "External config change should sync to server without re-saving config");

            // 8. Aborted pre-SessionStarted join drops pending color/flare state cleanly when inSession returns to false
            state.EndSession();
            state.CycleColor(110.0f, inSession: true); // -> IlluminationWhite while LocalPlayerId == Guid.Empty
            state.DeferActiveFlarePublish(new byte[] { 4, 5, 6 }, 110.1f);
            state.PollMaintenance(110.2f, inSession: false, forceFlushColor: false, out flushNet, out _, out _, out defFlare);
            Assert(!flushNet && defFlare == null, "Offline maintenance must not publish pre-session data");

            Guid nextServerPid = Guid.NewGuid();
            state.BeginSession(nextServerPid, hasServerColor: true, serverColor: FlareColor.DistressRed);
            Assert(state.SelectedColor == FlareColor.DistressRed, "New session after aborted join should adopt server color");
            state.PollMaintenance(110.3f, inSession: true, forceFlushColor: true, out flushNet, out _, out _, out defFlare);
            Assert(!flushNet && defFlare == null, "Aborted pre-session color and flare must not leak to next server");
        }

        private static void TestSoloBridgeChildDomain()
        {
            string exeDir = Path.GetDirectoryName(typeof(Program).Assembly.Location);
            var setup = new AppDomainSetup
            {
                ApplicationBase = exeDir,
            };
            AppDomain soloDomain = AppDomain.CreateDomain("FlareSmoke_SoloBridge", null, setup);
            try
            {
                var runner = (SoloBridgeRunner)soloDomain.CreateInstanceAndUnwrap(
                    typeof(SoloBridgeRunner).Assembly.FullName,
                    typeof(SoloBridgeRunner).FullName);
                runner.Execute(_gameDir);
            }
            finally
            {
                AppDomain.Unload(soloDomain);
            }
        }

        private static void TestLiveCoopBridgeBinding()
        {
            string coopDll = ResolveCoopPluginPath();
            Assert(!string.IsNullOrEmpty(coopDll) && File.Exists(coopDll),
                "SailwindCoop.dll with consumable support not found (set SAILWINDCOOP_DLL or build bin\\Full\\SailwindCoop.dll).");

            _coopPluginPath = coopDll;
            Assembly coopAsm = Assembly.LoadFrom(coopDll);

            Assert(CoopModBridge.IsCoopLoaded, "Expected CoopModBridge.IsCoopLoaded == true after loading " + coopDll);
            Assert(CoopModBridge.BridgeApiVersion >= 1, "Expected BridgeApiVersion >= 1, got " + CoopModBridge.BridgeApiVersion);

            var bridge = new CoopModBridge(
                modGuid: "com.pander33.sailwind.signalflares",
                displayName: "Signal Flares",
                modVersion: SignalFlaresPlugin.ModVersion,
                schemaVersion: FlareProtocol.SchemaVersion,
                requirementPolicy: CoopModBridge.PolicyWorldCritical, configFingerprint: FlareStock.Fingerprint);

            Assert(bridge.ModId != 0u, "Expected non-zero CRC32 ModId from SailwindCoop");

            byte[] received = null;
            ushort receivedMsgId = 0;
            bool registered = bridge.RegisterPacketHandler(FlareProtocol.MsgFlareLaunched, true, (senderNet, msgId, reliable, payload) =>
            {
                receivedMsgId = msgId;
                received = payload;
            });
            Assert(registered, "Expected RegisterPacketHandler == true");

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
            Assert(string.Equals(req?.ToString(), "WorldCritical", StringComparison.Ordinal), "Expected WorldCritical policy, got " + req);

            Assert((string)spec.GetType().GetProperty("ModVersion").GetValue(spec, null) == SignalFlaresPlugin.ModVersion,
                "SailwindCoop did not retain the actual Signal Flares release version");
            Assert((uint)spec.GetType().GetProperty("PrefabFingerprint").GetValue(spec, null) == 0x5FF05FF7u,
                "SailwindCoop did not recognize this release's schema-2 consumables; update the Co-op build");

            // Bound SetState -> TryGetState -> delete -> packet loopback via ModApiRuntime.Tick
            Guid pid = Guid.NewGuid();
            byte[] colorBytes = FlareProtocol.EncodePreferredColor(FlareColor.RendezvousGreen);
            Assert(bridge.SetState(CoopModBridge.ScopePlayer, FlareProtocol.KeyPreferredColor, colorBytes, playerId: pid, visibility: CoopModBridge.VisibilityOwnerOnly),
                "Bound SetState failed");
            Assert(bridge.TryGetState(CoopModBridge.ScopePlayer, FlareProtocol.KeyPreferredColor, out byte[] gotColor, out _, playerId: pid) &&
                   FlareProtocol.TryDecodePreferredColor(gotColor, out FlareColor parsedColor) &&
                   parsedColor == FlareColor.RendezvousGreen,
                "Bound TryGetState color mismatch");
            Assert(bridge.SetState(CoopModBridge.ScopePlayer, FlareProtocol.KeyPreferredColor, null, playerId: pid),
                "Bound SetState(null) delete failed");
            Assert(!bridge.TryGetState(CoopModBridge.ScopePlayer, FlareProtocol.KeyPreferredColor, out _, out _, playerId: pid),
                "Bound TryGetState after delete must return false");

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

        private static void TestNativeHooks()
        {
            // Validate native reflection/Harmony targets against the installed game without
            // creating Unity objects or entering a world.
            Assembly game = Assembly.LoadFrom(Path.Combine(_gameDir, "Sailwind_Data", "Managed", "Assembly-CSharp.dll"));
            const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;
            Type ship = game.GetType("ShipItem", true);
            Type pointer = game.GetType("GoPointer", true);
            Type keeper = game.GetType("Shopkeeper", true);
            void Check(Type t, string name, Type result, params Type[] args)
            {
                MethodInfo method = t.GetMethod(name, flags, null, args, null);
                Assert(method != null && method.ReturnType == result, t.Name + "." + name);
            }

            Check(pointer, "MainButtonDown", typeof(bool));
            Check(pointer, "AltButtonDown", typeof(bool));
            Check(pointer, "PickUpItem", typeof(void), game.GetType("PickupableItem", true));
            Check(keeper, "TryToSellItem", typeof(void), ship);
            Check(keeper, "TryToBuyItem", typeof(void), ship);
            Check(keeper, "GetLocalPrice", typeof(int), ship);
            Check(keeper, "GetLocalPriceString", typeof(string), ship);
            Type ui = game.GetType("BuyItemUI", true);
            Check(ui, "ActivateUI", typeof(void), ship, keeper, typeof(string), typeof(bool));
            Check(ui, "Update", typeof(void));
            Check(game.GetType("PrefabsDirectory", true), "Start", typeof(void));
            Type spawner = game.GetType("ShopItemSpawner", true);
            Check(spawner, "Start", typeof(void));
            Assert(spawner.GetField("item", flags)?.FieldType == ship, "ShopItemSpawner.item");
            Assert(spawner.GetField("itemAvailableAtShop", flags)?.FieldType == typeof(bool), "stock flag");
            Assert(spawner.GetField("respawnTimer", flags)?.FieldType == typeof(float), "respawn timer");
            Assert(ship.GetField("shopArea", flags)?.FieldType == game.GetType("ShopArea", true), "ShopArea");
            Assert(ship.GetField("amount", flags)?.FieldType == typeof(float), "item amount");
        }

        private static void TestConsumableBridge()
        {
            var bridge = new CoopModBridge("com.pander33.sailwind.signalflares", "Signal Flares", SignalFlaresPlugin.ModVersion,
                FlareProtocol.SchemaVersion, CoopModBridge.PolicyWorldCritical, FlareStock.Fingerprint);
            var method = typeof(CoopModBridge).GetMethod("RegisterConsumables");
            Assert(!(bool)method.Invoke(bridge, new object[] { null }), "invalid catalog registered");
            foreach (string field in new[] { "_ready", "_register", "_bind", "_request", "_network" })
            {
                var value = typeof(CoopModBridge).GetField(field, BindingFlags.Instance | BindingFlags.NonPublic)
                    .GetValue(bridge);
                Assert(value != null, "Missing " + field + " - set SAILWINDCOOP_DLL to a boxed-items build");
            }
        }

        private static void TestEmbeddedRealAudioAndWavDecoder()
        {
            Assert(!WavDecoder.TryDecode((byte[])null, out _, out _, out _, out _), "Null WAV must fail");
            Assert(!WavDecoder.TryDecode(new byte[16], out _, out _, out _, out _), "Short WAV must fail");
            byte[] badHeader = new byte[64];
            Encoding.ASCII.GetBytes("NOPE").CopyTo(badHeader, 0);
            Assert(!WavDecoder.TryDecode(badHeader, out _, out _, out _, out _), "Invalid FourCC must fail");

            Assembly modAsm = typeof(WavDecoder).Assembly;
            string[] expected = FlareAudio.AllEmbeddedAudioResources;
            Assert(expected.Length == 5, "Expected 5 embedded CC0 real flare audio clips");

            for (int i = 0; i < expected.Length; i++)
            {
                string resName = expected[i];
                using (Stream stream = modAsm.GetManifestResourceStream(resName))
                {
                    Assert(stream != null, "Missing embedded audio resource: " + resName);
                    Assert(WavDecoder.TryDecode(stream, out float[] samples, out int channels, out int sampleRate, out string err),
                        "Failed to decode " + resName + ": " + err);
                    Assert(channels == 1, "Expected mono WAV for " + resName + ", got " + channels);
                    Assert(sampleRate == 44100, "Expected 44100 Hz WAV for " + resName + ", got " + sampleRate);
                    float durationSec = samples.Length / (float)(sampleRate * channels);
                    Assert(durationSec >= 0.50f && durationSec <= 4.0f,
                        "Unexpected duration " + durationSec + "s for " + resName);

                    double sumSq = 0.0;
                    for (int s = 0; s < samples.Length; s++)
                        sumSq += samples[s] * (double)samples[s];
                    double rms = Math.Sqrt(sumSq / samples.Length);
                    Assert(rms > 0.01, "Clip appears silent (RMS=" + rms + "): " + resName);
                }
            }

            for (uint uid = 1u; uid <= 16u; uid++)
            {
                int a = FlareAudio.PickVariantIndex(uid, 0u, 2);
                int b = FlareAudio.PickVariantIndex(uid + 1u, 0u, 2);
                Assert(a != b || ((uid ^ (uid + 1u)) & 8u) != 0u,
                    "Expected consecutive flare UIDs to alternate variants");
                Assert(FlareAudio.PickVariantIndex(uid, 0u, 2) != FlareAudio.PickVariantIndex(uid, 1u, 2),
                    "Expected adjacent stages to mix A/B variants");
            }
        }

        private static bool HasModApiBridgeEntry(string dllPath)
        {
            if (string.IsNullOrEmpty(dllPath) || !File.Exists(dllPath))
                return false;
            try
            {
                byte[] bytes = File.ReadAllBytes(dllPath);
                byte[] needle = Encoding.ASCII.GetBytes("CoopModApiBridgeEntry");
                for (int i = 0; i <= bytes.Length - needle.Length; i++)
                {
                    bool match = true;
                    for (int j = 0; j < needle.Length; j++)
                    {
                        if (bytes[i + j] != needle[j])
                        {
                            match = false;
                            break;
                        }
                    }
                    if (match) return true;
                }
                return false;
            }
            catch
            {
                return false;
            }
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
                return Path.GetFullPath(env);

            // 4 levels up from <repoRoot>\Tools\FlareSmoke\bin\Release\
            string repoRoot = Path.GetFullPath(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "..", "..", "..", ".."));
            string[] candidates =
            {
                Path.Combine(_gameDir, "BepInEx", "plugins", "SailwindCoop", "SailwindCoop.dll"),
                Path.Combine(_gameDir, "SailwindCoop", "bin", "Full", "SailwindCoop.dll"),
                Path.Combine(_gameDir, "SailwindCoop", "bin", "Debug", "SailwindCoop.dll"),
                Path.Combine(_gameDir, "SailwindCoop", "bin", "Thunderstore", "SailwindCoop.dll"),
                Path.Combine(repoRoot, "..", "SailwindCoop", "bin", "Full", "SailwindCoop.dll"),
                Path.Combine(repoRoot, "..", "SailwindCoop", "bin", "Debug", "SailwindCoop.dll"),
                Path.Combine(repoRoot, "..", "SailwindCoop", "bin", "Thunderstore", "SailwindCoop.dll"),
            };

            for (int i = 0; i < candidates.Length; i++)
            {
                if (HasModApiBridgeEntry(candidates[i]))
                    return Path.GetFullPath(candidates[i]);
            }
            return "";
        }

        private static void RegisterAssemblyResolver()
        {
            string managedDir = Path.Combine(_gameDir, "Sailwind_Data", "Managed");
            string bepDir = Path.Combine(_gameDir, "BepInEx", "core");
            string coopLibsDir = Path.Combine(_gameDir, "SailwindCoop", "libs");
            AppDomain.CurrentDomain.AssemblyResolve += (s, args) =>
            {
                string dllName = new AssemblyName(args.Name).Name + ".dll";
                string coopDir = !string.IsNullOrEmpty(_coopPluginPath) ? Path.GetDirectoryName(_coopPluginPath) : null;
                string[] dirs = { coopDir, AppDomain.CurrentDomain.BaseDirectory, managedDir, bepDir, coopLibsDir };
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
