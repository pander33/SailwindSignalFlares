using System;
using BepInEx;
using BepInEx.Configuration;
using SailwindCoop.ModBridge;
using SailwindSignalFlares.Core;
using SailwindSignalFlares.Visuals;
using UnityEngine;

namespace SailwindSignalFlares
{
    /// <summary>
    /// Standalone Signal Flares plugin and official SailwindCoop.ModApi reference example.
    /// Demonstrates zero-dependency multiplayer integration via CoopModBridge (PolicyWorldCritical),
    /// cross-bubble packet broadcasting, Floating Origin Real Space math, and ScopePlayer state sync.
    /// </summary>
    [BepInPlugin(ModGuid, ModName, ModVersion)]
    [BepInDependency("com.sailwind.coop", BepInDependency.DependencyFlags.SoftDependency)]
    public sealed partial class SignalFlaresPlugin : BaseUnityPlugin
    {
        public const string ModGuid = "com.pander33.sailwind.signalflares";
        public const string ModName = "Signal Flares";
        public const string ModVersion = "1.1.1";

        private ConfigEntry<KeyCode> _cfgFireKey;
        private ConfigEntry<FlareColor> _cfgDefaultColor;
        private ConfigEntry<float> _cfgCooldownSeconds;
        private ConfigEntry<float> _cfgLightIntensityMultiplier;
        private ConfigEntry<float> _cfgFlareVolume;

        private CoopModBridge _coop;
        private FlareVisualController _visuals;
        private SignalFlaresRunner _runner;
        private readonly FlareDeduplicator _dedup = new FlareDeduplicator();
        private readonly FlarePendingQueue _pendingLaunches = new FlarePendingQueue();
        private readonly System.Random _uidRng = new System.Random(Guid.NewGuid().GetHashCode());
        private FlareSessionState _sessionState;

        private float _nextFireAllowedAt;
        private uint _localSeq;
        private bool _destroyed;
        private bool _wasInSession;
        private bool _writingDefaultColorConfig;

        private string _toastText = "";
        private FlareColor _toastColor;
        private float _toastUntil;
        private Texture2D _toastBgTex;
        private GUIStyle _toastBoxStyle;
        private GUIStyle _toastLabelStyle;

        private Action<byte, uint, Guid, bool, bool> _onSessionStartedHandler;
        private Action<string> _onSessionEndedHandler;
        private Action<byte, ushort, ushort, Guid, uint, Guid, string, uint, bool, bool, bool, byte[]> _onStateChangedHandler;

        private void Awake()
        {
            _cfgFireKey = Config.Bind("Controls", "FireFlareKey", KeyCode.K, "Shortcut to use a held signal flare.");
            _cfgDefaultColor = Config.Bind("General", "DefaultColor", FlareColor.DistressRed, "Legacy colour preference. Since 1.1.0 the item determines the signal colour.");
            _cfgCooldownSeconds = Config.Bind("General", "CooldownSeconds", 1.5f, new ConfigDescription("Minimum delay in seconds between firing flares.", new AcceptableValueRange<float>(0.5f, 30f)));
            _cfgLightIntensityMultiplier = Config.Bind("Visuals", "LightIntensityMultiplier", 1.0f, new ConfigDescription("Scale factor for the point light cast onto decks and waves.", new AcceptableValueRange<float>(0.1f, 3.0f)));
            _cfgFlareVolume = Config.Bind("Audio", "FlareVolume", 0.85f, new ConfigDescription("Volume for procedural flare launch, pop, and burn audio.", new AcceptableValueRange<float>(0f, 1.0f)));

            _sessionState = new FlareSessionState(_cfgDefaultColor.Value);
            _cfgDefaultColor.SettingChanged += OnDefaultColorConfigChanged;
            _visuals = new FlareVisualController(Logger);
            FlareAudio.EnsureBuilt(Logger);

            // Host lifecycle runner on a dedicated DontDestroyOnLoad object so BepInEx HideManagerGameObject never disables Update/OnGUI
            var runnerGo = new GameObject("SailwindSignalFlares_Runner");
            DontDestroyOnLoad(runnerGo);
            runnerGo.hideFlags = HideFlags.HideAndDontSave;
            _runner = runnerGo.AddComponent<SignalFlaresRunner>();
            _runner.Owner = this;

            // Register as WorldCritical via the zero-reference CoopModBridge
            _coop = new CoopModBridge(
                modGuid: ModGuid,
                displayName: ModName,
                modVersion: ModVersion,
                schemaVersion: FlareProtocol.SchemaVersion,
                requirementPolicy: CoopModBridge.PolicyWorldCritical,
                configFingerprint: FlareStock.Fingerprint);
            InstallItems();

            _onSessionStartedHandler = OnSessionStarted;
            _onSessionEndedHandler = OnSessionEnded;
            _onStateChangedHandler = OnStateChanged;

            _coop.SessionStarted += _onSessionStartedHandler;
            _coop.SessionEnded += _onSessionEndedHandler;
            _coop.StateChanged += _onStateChangedHandler;
            _coop.RegisterPacketHandler(FlareProtocol.MsgFlareLaunched, reliable: true, OnFlarePacketReceived);

            Logger.LogInfo("[SignalFlares] Initialized v" + ModVersion +
                " (SailwindCoop loaded=" + CoopModBridge.IsCoopLoaded +
                ", BridgeApi=" + CoopModBridge.BridgeApiVersion + ")");
        }

        private void OnSessionStarted(byte topology, uint localNetId, Guid localPlayerId, bool isBubbleLeader, bool isWorldAuthority)
        {
            if (_destroyed) return;
            ResetStock();
            _leaving = false;
            _localClassicOwner = topology == CoopModBridge.TopologyLegacyP2P && isWorldAuthority;
            _coop.RunGuarded(() =>
            {
                _dedup.Clear();
                _pendingLaunches.Clear();

                bool hasServerColor = false;
                FlareColor serverColor = FlareColor.DistressRed;
                if (localPlayerId != Guid.Empty &&
                    _coop.TryGetState(CoopModBridge.ScopePlayer, FlareProtocol.KeyPreferredColor, out byte[] rawColor, out _, playerId: localPlayerId))
                {
                    hasServerColor = FlareProtocol.TryDecodePreferredColor(rawColor, out serverColor);
                }

                // Never overwrite missing state on SessionStarted: high-RTT P2P guests may receive their baseline slightly later
                _sessionState.BeginSession(localPlayerId, hasServerColor, serverColor);

                // Inspect self KeyLastActiveFlare already cached at join so stale disconnects are purged and live flares track TTL
                if (localPlayerId != Guid.Empty &&
                    _coop.TryGetState(CoopModBridge.ScopePlayer, FlareProtocol.KeyLastActiveFlare, out byte[] active, out uint rev, playerId: localPlayerId))
                    ReceiveBaseline(localPlayerId, rev, active);
            });
        }

        private void OnSessionEnded(string reason)
        {
            if (_destroyed) return;
            ResetStock();
            _wasInSession = false;
            _leaving = GameState.playing;
            _ownBaseline = default;
            _lastRetiredRevision = _ownBaselineRevision = 0;
            _sessionState.EndSession();
            _dedup.Clear();
            _pendingLaunches.Clear();
            if (_visuals != null)
                _visuals.ClearAll();
        }

        private static EffectRunStamp Clock() => CoopModBridge.TryGetNetworkRunTimeMs(out Guid run, out long ms)
            ? new EffectRunStamp(run, ms) : default;

        private EffectRunStamp _ownBaseline;
        private uint _ownBaselineRevision;
        private float _ownBaselineReceivedAt;
        private uint _lastRetiredRevision;

        private void RetireOwn(Guid owner, uint revision)
        {
            if (owner == Guid.Empty || owner != _sessionState.LocalPlayerId || revision == 0 ||
                revision <= _lastRetiredRevision) return;
            _lastRetiredRevision = revision;
            // Do not unconditionally delete the slot: a newer launch may have arrived in the meantime.
            _coop.SubmitSingleCas(CoopModBridge.ScopePlayer, FlareProtocol.KeyLastActiveFlare, null,
                revision, playerId: owner);
        }

        private void ReceiveBaseline(Guid playerId, uint revision, byte[] value)
        {
            if (!FlareProtocol.TryDecodeBaseline(value, out var stamp, out var launch))
            {
                // Older raw events and damaged values of our format are expendable. Unknown future
                // formats may still be meaningful to another version; never erase them.
                if (value != null && value.Length != 0 && (value[0] == EffectRunStamp.Format ||
                    FlareProtocol.TryDecodeLaunch(value, out _)))
                    RetireOwn(playerId, revision);
                return;
            }
            _pendingLaunches.Enqueue(launch, true, Time.unscaledTime, _dedup, stamp);
            if (playerId != Guid.Empty && playerId == _sessionState.LocalPlayerId &&
                revision > _ownBaselineRevision && revision > _lastRetiredRevision)
            {
                _ownBaselineReceivedAt = Time.unscaledTime;
                _ownBaseline = stamp;
                _ownBaselineRevision = revision;
                CheckOwnBaseline();
            }
        }

        private void CheckOwnBaseline()
        {
            if (!_ownBaseline.IsValid) return;
            // A baseline's full lifetime has elapsed if no run sample was available for that long
            // after receipt. Resolve that observed revision once; a newer launch is safe via CAS.
            if (!_ownBaseline.TryResolveOwnBaseline(Clock(), _ownBaselineReceivedAt, Time.unscaledTime,
                FlareSessionState.ActiveFlareStateTtlSeconds, out double age)) return;
            _ownBaseline = default;
            if (age < 0 || age >= FlareBallistics.TotalDurationSeconds)
            {
                RetireOwn(_sessionState.LocalPlayerId, _ownBaselineRevision);
                return;
            }
            _sessionState.OnLocalBaselineActiveFlare(age, Time.unscaledTime, _ownBaselineRevision);
        }

        private void OnStateChanged(
            byte scope,
            ushort keyId,
            ushort boatIndex,
            Guid vesselId,
            uint itemId,
            Guid playerId,
            string sceneKey,
            uint revision,
            bool deleted,
            bool fromServerPlugin,
            bool isBaseline,
            byte[] value)
        {
            if (_destroyed || deleted || scope != CoopModBridge.ScopePlayer)
                return;
            if (keyId != FlareProtocol.KeyPreferredColor && keyId != FlareProtocol.KeyLastActiveFlare)
                return;

            _coop.RunGuarded(() =>
            {
                if (keyId == FlareProtocol.KeyPreferredColor)
                {
                    if (FlareProtocol.TryDecodePreferredColor(value, out FlareColor savedColor))
                        _sessionState.OnRemotePreferredColor(playerId, savedColor, isBaseline, fromServerPlugin);
                    return;
                }

                if (keyId == FlareProtocol.KeyLastActiveFlare)
                {
                    _sessionState.ObserveActivePublication(playerId, revision, value);
                    if (isBaseline) ReceiveBaseline(playerId, revision, value);
                }
            });
        }

        private void OnFlarePacketReceived(uint senderNetId, ushort msgId, bool reliable, byte[] payload)
        {
            if (_destroyed || payload == null || payload.Length != FlareProtocol.LaunchPayloadBytes)
                return;

            _coop.RunGuarded(() =>
            {
                if (!FlareProtocol.TryDecodeLaunch(payload, out FlareLaunchData launch))
                    return;

                FlareLaunchData safeLaunch = FlareProtocol.SanitizeLaunch(launch);
                if (_dedup.Contains(safeLaunch.FlareUid))
                    return;

                Transform body = FlareCoords.ResolveLocalPlayerBody(_coop);
                bool worldSettled = GameState.playing &&
                                    !GameState.currentlyLoading &&
                                    !GameState.justStarted &&
                                    FlareCoords.IsOriginReady &&
                                    !FlareCoords.IsOriginShifting &&
                                    body != null;

                if (worldSettled && _visuals != null && _visuals.SpawnFlare(
                        safeLaunch,
                        initialAgeSeconds: 0f,
                        playLaunchSound: true,
                        audioVolume: _cfgFlareVolume.Value,
                        lightIntensityMultiplier: _cfgLightIntensityMultiplier.Value))
                {
                    _dedup.TryMarkSeen(safeLaunch.FlareUid);
                }
                else
                {
                    _pendingLaunches.Enqueue(safeLaunch, isBaseline: false, nowRealtimeSec: Time.unscaledTime, dedup: _dedup);
                }
            });
        }

        internal void OnRunnerUpdate()
        {
            if (_destroyed || _visuals == null) return;

            bool inSession = CoopModBridge.IsInSession;
            if (_wasInSession && !inSession)
            {
                // Recover cleanly if a session aborted after IsInSession became true but before SessionStarted/SessionEnded
                ResetStock();
                _leaving = GameState.playing;
                _ownBaseline = default;
                _lastRetiredRevision = _ownBaselineRevision = 0;
                _sessionState.EndSession();
                _dedup.Clear();
                _pendingLaunches.Clear();
            }
            _wasInSession = inSession;
            CheckPending();

            CheckOwnBaseline();
            FlushPendingMaintenance(forceFlushColor: false, inSession: inSession);

            if (!GameState.playing)
            {
                if (_visuals.ActiveCount > 0)
                    _visuals.ClearAll();

                // Prune expired pending flares while waiting on loading/title screens
                _pendingLaunches.DrainReady(
                    worldReady: false,
                    clock: _pendingLaunches.Count == 0 ? default : Clock(),
                    nowRealtimeSec: Time.unscaledTime,
                    observerRealPos: default(FlareVec3),
                    horizonMeters: FlareVisualController.ObserverHorizonCullMeters,
                    dedup: _dedup,
                    spawnAction: null);
                return;
            }

            if (GameState.currentlyLoading)
            {
                _visuals.PauseActiveAudio();
                _pendingLaunches.DrainReady(
                    worldReady: false,
                    clock: _pendingLaunches.Count == 0 ? default : Clock(),
                    nowRealtimeSec: Time.unscaledTime,
                    observerRealPos: default(FlareVec3),
                    horizonMeters: FlareVisualController.ObserverHorizonCullMeters,
                    dedup: _dedup,
                    spawnAction: null);
                return;
            }

            _visuals.Tick(
                Time.deltaTime,
                _cfgFlareVolume.Value,
                _cfgLightIntensityMultiplier.Value);

            DrainPendingFlares();

            if (!IsGameplayInputAllowed())
                return;

            if (_cfgFireKey.Value != KeyCode.None && Input.GetKeyDown(_cfgFireKey.Value))
            {
                var pointer = FindObjectOfType<GoPointer>();
                TryFireLocalFlare(pointer ? pointer.GetHeldItem() as FlareSupply : null);
            }
        }

        internal void OnRunnerLateUpdate()
        {
            if (_destroyed || _visuals == null || !GameState.playing || GameState.currentlyLoading)
                return;

            _visuals.LateTick();
        }

        private void DrainPendingFlares()
        {
            if (_pendingLaunches.Count == 0 || _visuals == null)
                return;

            Transform playerBody = FlareCoords.ResolveLocalPlayerBody(_coop);
            bool worldSettled = GameState.playing &&
                                !GameState.currentlyLoading &&
                                !GameState.justStarted &&
                                FlareCoords.IsOriginReady &&
                                !FlareCoords.IsOriginShifting &&
                                playerBody != null;

            FlareVec3 observerReal = default(FlareVec3);
            if (worldSettled)
            {
                Camera cam = FlareCoords.ResolveActiveCamera();
                Vector3 observerLocal = cam != null ? cam.transform.position : playerBody.position;
                observerReal = FlareCoords.FromUnity(FlareCoords.ToReal(observerLocal));
            }

            _pendingLaunches.DrainReady(
                worldReady: worldSettled,
                clock: _pendingLaunches.Count == 0 ? default : Clock(),
                nowRealtimeSec: Time.unscaledTime,
                observerRealPos: observerReal,
                horizonMeters: FlareVisualController.ObserverHorizonCullMeters,
                dedup: _dedup,
                spawnAction: SpawnFromPending);
        }

        private bool SpawnFromPending(FlareLaunchData launch, float ageSeconds, bool playLaunchSound)
        {
            if (_visuals == null) return false;
            return _visuals.SpawnFlare(
                launch,
                ageSeconds,
                playLaunchSound: playLaunchSound,
                audioVolume: _cfgFlareVolume.Value,
                lightIntensityMultiplier: _cfgLightIntensityMultiplier.Value);
        }

        // The committed cache can already contain our echo when SetState completed synchronously.
        // Match its exact payload; observing any other revision is not sufficient.
        private void ObserveCachedPublication()
        {
            Guid owner = _sessionState.LocalPlayerId;
            if (owner != Guid.Empty && _coop.TryGetState(CoopModBridge.ScopePlayer, FlareProtocol.KeyLastActiveFlare,
                out byte[] value, out uint rev, playerId: owner))
                _sessionState.ObserveActivePublication(owner, rev, value);
        }

        private void FlushPendingMaintenance(bool forceFlushColor, bool inSession)
        {
            _sessionState.PollMaintenance(
                Time.unscaledTime,
                inSession: inSession,
                forceFlushColor: forceFlushColor,
                out bool flushNetworkColor,
                out bool flushConfigSave,
                out bool clearPublishedActiveFlare,
                out byte[] publishDeferredActiveFlare);

            if (flushNetworkColor && _sessionState.LocalPlayerId != Guid.Empty)
            {
                _coop.SetState(
                    scope: CoopModBridge.ScopePlayer,
                    keyId: FlareProtocol.KeyPreferredColor,
                    value: FlareProtocol.EncodePreferredColor(_sessionState.SelectedColor),
                    playerId: _sessionState.LocalPlayerId,
                    visibility: CoopModBridge.VisibilityOwnerOnly);
            }

            if (flushConfigSave)
            {
                _writingDefaultColorConfig = true;
                try
                {
                    _cfgDefaultColor.Value = _sessionState.SelectedColor;
                    if (!Config.SaveOnConfigSet)
                        Config.Save();
                }
                finally
                {
                    _writingDefaultColorConfig = false;
                }
            }

            if (publishDeferredActiveFlare != null && _sessionState.LocalPlayerId != Guid.Empty)
            {
                _coop.SetState(
                    scope: CoopModBridge.ScopePlayer,
                    keyId: FlareProtocol.KeyLastActiveFlare,
                    value: publishDeferredActiveFlare,
                    playerId: _sessionState.LocalPlayerId,
                    visibility: CoopModBridge.VisibilityPublic);
                ObserveCachedPublication();
            }

            if (clearPublishedActiveFlare)
                RetireOwn(_sessionState.LocalPlayerId, _sessionState.TakeCleanupRevision());
        }

        private void OnDefaultColorConfigChanged(object sender, EventArgs e)
        {
            if (_destroyed || _writingDefaultColorConfig || _sessionState == null)
                return;

            _sessionState.OnExternalConfigColorChanged(_cfgDefaultColor.Value, Time.unscaledTime, CoopModBridge.IsInSession);
        }

        private bool IsGameplayInputAllowed()
        {
            return Application.isFocused &&
                   GameState.playing &&
                   !GameState.currentlyLoading &&
                   !GameState.inCursorMenu &&
                   GameState.inBed == null &&
                   !GameState.sleeping &&
                   !GameState.eyesFullyClosed &&
                   !GameState.recovering &&
                   !GameState.justStarted &&
                   GameState.currentShipyard == null &&
                   !GameState.shipyardUpdatingOrder &&
                   Time.timeScale > 0f &&
                   GUIUtility.keyboardControl == 0 &&
                   !FlareCoords.IsExternalFreeCamActive() &&
                   FlareCoords.IsOriginReady &&
                   !FlareCoords.IsOriginShifting;
        }

        internal void TryFireLocalFlare(FlareSupply item)
        {
            if (!CanAct()) return;
            if (!item || !FlareStock.CanUse(item.Prefab, item.amount, item.sold, item.held && item.held.GetHeldItem() == item))
            {
                Reject("Hold a signal flare first");
                return;
            }
            if (Time.unscaledTime < _nextFireAllowedAt || !FlareCoords.IsOriginReady || FlareCoords.IsOriginShifting)
                return;

            _coop.RunGuarded(() =>
            {
                Transform playerBody = FlareCoords.ResolveLocalPlayerBody(_coop);
                if (playerBody == null)
                    return;

                bool inSession = CoopModBridge.IsInSession;
                if (_sessionState.PreferredColorNetworkDirty)
                    FlushPendingMaintenance(forceFlushColor: true, inSession: inSession);

                _nextFireAllowedAt = Time.unscaledTime + Mathf.Clamp(_cfgCooldownSeconds.Value, 0.5f, 30f);

                FlareCoords.ComputeLaunchOriginAndDirection(playerBody, out Vector3 worldOrigin, out Vector3 worldDir);

                Vector3 realOrigin = FlareCoords.ToReal(worldOrigin);
                bool fromBoat = _coop.TryGetBoatIndex(playerBody, out ushort boatIdx);
                FlareCoords.SampleCurrentWind(out float windX, out float windZ);

                uint flareUid = GenerateNonZeroFlareUid();
                FlareLaunchData launch = FlareProtocol.SanitizeLaunch(new FlareLaunchData
                {
                    FlareUid = flareUid,
                    Color = FlareStock.ColorOf(item.Prefab),
                    FromBoat = fromBoat,
                    BoatIndex = fromBoat ? boatIdx : FlareProtocol.NoBoatIndex,
                    FiredAtUtcMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
                    OriginReal = FlareCoords.FromUnity(realOrigin),
                    Direction = FlareCoords.FromUnity(worldDir),
                    WindX = windX,
                    WindZ = windZ,
                });

                Consume(item, () => EmitConfirmed(launch, inSession));
            });
        }

        private void EmitConfirmed(FlareLaunchData launch, bool inSession)
        {
            launch.FiredAtUtcMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            _dedup.TryMarkSeen(launch.FlareUid);
            _visuals.SpawnFlare(
                launch,
                initialAgeSeconds: 0f,
                playLaunchSound: true,
                audioVolume: _cfgFlareVolume.Value,
                lightIntensityMultiplier: _cfgLightIntensityMultiplier.Value);

            if (inSession)
            {
                byte[] payload = FlareProtocol.EncodeLaunch(launch);

                // RouteToAllSessionPeers reaches crews across different spatial bubbles (2-8 km away)
                _coop.SendPacket(
                    routingTarget: CoopModBridge.RouteToAllSessionPeers,
                    messageId: FlareProtocol.MsgFlareLaunched,
                    rawPayload: payload,
                    reliable: true);

                var stamp = Clock();
                byte[] active = stamp.Wrap(payload);
                if (active != null && _sessionState.LocalPlayerId != Guid.Empty)
                {
                    if (_coop.SetState(
                        scope: CoopModBridge.ScopePlayer,
                        keyId: FlareProtocol.KeyLastActiveFlare,
                        value: active,
                        playerId: _sessionState.LocalPlayerId,
                        visibility: CoopModBridge.VisibilityPublic))
                    {
                        _sessionState.RecordPublishedActiveFlare(Time.unscaledTime, active);
                        ObserveCachedPublication();
                    }
                }
                else if (active != null)
                {
                    _sessionState.DeferActiveFlarePublish(active, Time.unscaledTime);
                }
            }

            ShowToast("Fired " + FlarePalette.DisplayName(launch.Color) + " flare", launch.Color, 2.2f);
        }

        private uint GenerateNonZeroFlareUid()
        {
            _localSeq++;
            uint randBits = (uint)_uidRng.Next(1, 0x10000);
            uint uid = (randBits << 16) | (_localSeq & 0xFFFFu);
            return uid == 0u ? 1u : uid;
        }

        private void ShowToast(string text, FlareColor color, float durationSec)
        {
            _toastText = text;
            _toastColor = color;
            _toastUntil = Time.unscaledTime + durationSec;
        }

        internal void OnRunnerGUI()
        {
            try
            {
                if (_destroyed || !GameState.playing)
                    return;
                Event ev = Event.current;
                if (ev == null || ev.type != EventType.Repaint)
                    return;
                if (string.IsNullOrEmpty(_toastText) || Time.unscaledTime > _toastUntil)
                    return;

                EnsureToastStyle();

                float fade = Mathf.Clamp01((_toastUntil - Time.unscaledTime) / 0.45f);
                FlareRgb rgb = FlarePalette.PrimaryRgb(_toastColor);

                const float width = 260f;
                const float height = 34f;
                var rect = new Rect(Screen.width - width - 20f, Screen.height - height - 24f, width, height);

                Color prevColor = GUI.color;
                Color prevContent = GUI.contentColor;

                GUI.color = new Color(1f, 1f, 1f, 0.92f * fade);
                GUI.Box(rect, GUIContent.none, _toastBoxStyle);

                var swatchRect = new Rect(rect.x + 10f, rect.y + 10f, 14f, 14f);
                GUI.color = new Color(rgb.R, rgb.G, rgb.B, fade);
                GUI.DrawTexture(swatchRect, Texture2D.whiteTexture);

                GUI.color = Color.white;
                GUI.contentColor = new Color(1f, 1f, 1f, fade);
                var labelRect = new Rect(rect.x + 32f, rect.y, rect.width - 40f, rect.height);
                GUI.Label(labelRect, _toastText, _toastLabelStyle);

                GUI.contentColor = prevContent;
                GUI.color = prevColor;
            }
            catch
            {
            }
        }

        internal void OnRunnerApplicationQuit()
        {
            if (!_destroyed && _sessionState != null)
                FlushPendingMaintenance(forceFlushColor: true, inSession: CoopModBridge.IsInSession);
        }

        private void EnsureToastStyle()
        {
            if (_toastBgTex == null)
            {
                _toastBgTex = new Texture2D(1, 1, TextureFormat.RGBA32, false)
                {
                    hideFlags = HideFlags.HideAndDontSave,
                };
                _toastBgTex.SetPixel(0, 0, new Color(0.11f, 0.08f, 0.06f, 0.84f));
                _toastBgTex.Apply();
            }

            if (_toastBoxStyle == null || _toastBoxStyle.normal.background == null)
            {
                _toastBoxStyle = new GUIStyle(GUI.skin.box);
                _toastBoxStyle.normal.background = _toastBgTex;
            }

            if (_toastLabelStyle == null)
            {
                _toastLabelStyle = new GUIStyle(GUI.skin.label)
                {
                    fontSize = 13,
                    fontStyle = FontStyle.Bold,
                    alignment = TextAnchor.MiddleLeft,
                    wordWrap = false,
                };
                _toastLabelStyle.normal.textColor = new Color(0.95f, 0.90f, 0.80f, 1f);
            }
        }

        private void OnDestroy()
        {
            if (_destroyed) return;
            _destroyed = true;
            ResetStock();
            if (Instance == this) Instance = null;
            _itemHooks?.UnpatchSelf();

            if (_sessionState != null)
                FlushPendingMaintenance(forceFlushColor: true, inSession: false);

            if (_cfgDefaultColor != null)
                _cfgDefaultColor.SettingChanged -= OnDefaultColorConfigChanged;

            if (_coop != null)
            {
                if (_onSessionStartedHandler != null) _coop.SessionStarted -= _onSessionStartedHandler;
                if (_onSessionEndedHandler != null) _coop.SessionEnded -= _onSessionEndedHandler;
                if (_onStateChangedHandler != null) _coop.StateChanged -= _onStateChangedHandler;
            }

            _pendingLaunches.Clear();
            _dedup.Clear();

            if (_runner != null)
            {
                _runner.Owner = null;
                Destroy(_runner.gameObject);
                _runner = null;
            }

            if (_visuals != null)
            {
                _visuals.Dispose();
                _visuals = null;
            }
            FlareAudio.Dispose();

            if (_toastBgTex != null)
            {
                Destroy(_toastBgTex);
                _toastBgTex = null;
            }
        }

        [DefaultExecutionOrder(200)]
        private sealed class SignalFlaresRunner : MonoBehaviour
        {
            internal SignalFlaresPlugin Owner;

            private void Update()
            {
                if (Owner != null) Owner.OnRunnerUpdate();
            }

            private void LateUpdate()
            {
                if (Owner != null) Owner.OnRunnerLateUpdate();
            }

            private void OnGUI()
            {
                if (Owner != null) Owner.OnRunnerGUI();
            }

            private void OnApplicationQuit()
            {
                if (Owner != null) Owner.OnRunnerApplicationQuit();
            }
        }
    }
}
