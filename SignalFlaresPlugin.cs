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
    /// Demonstrates zero-dependency multiplayer integration via CoopModBridge (PolicyClientOptional),
    /// cross-bubble packet broadcasting, Floating Origin Real Space math, and ScopePlayer state sync.
    /// </summary>
    [BepInPlugin(ModGuid, ModName, ModVersion)]
    [BepInDependency("com.sailwind.coop", BepInDependency.DependencyFlags.SoftDependency)]
    public sealed class SignalFlaresPlugin : BaseUnityPlugin
    {
        public const string ModGuid = "com.pander33.sailwind.signalflares";
        public const string ModName = "Signal Flares";
        public const string ModVersion = "1.0.0";

        private ConfigEntry<KeyCode> _cfgFireKey;
        private ConfigEntry<KeyCode> _cfgCycleColorKey;
        private ConfigEntry<FlareColor> _cfgDefaultColor;
        private ConfigEntry<float> _cfgCooldownSeconds;
        private ConfigEntry<float> _cfgLightIntensityMultiplier;
        private ConfigEntry<float> _cfgFlareVolume;

        private CoopModBridge _coop;
        private FlareVisualController _visuals;
        private readonly FlareDeduplicator _dedup = new FlareDeduplicator();

        private FlareColor _selectedColor;
        private Guid _localPlayerId;
        private float _nextFireAllowedAt;
        private uint _localSeq;

        private string _toastText = "";
        private FlareColor _toastColor;
        private float _toastUntil;
        private Texture2D _toastBgTex;
        private GUIStyle _toastBoxStyle;
        private GUIStyle _toastLabelStyle;

        private void Awake()
        {
            _cfgFireKey = Config.Bind("Controls", "FireFlareKey", KeyCode.K, "Key to fire a parachute signal flare into the sky.");
            _cfgCycleColorKey = Config.Bind("Controls", "CycleColorKey", KeyCode.J, "Key to cycle the active flare color (Shift + FireFlareKey also cycles).");
            _cfgDefaultColor = Config.Bind("General", "DefaultColor", FlareColor.DistressRed, "Default signal flare color when starting a session.");
            _cfgCooldownSeconds = Config.Bind("General", "CooldownSeconds", 1.5f, new ConfigDescription("Minimum delay in seconds between firing flares.", new AcceptableValueRange<float>(0.5f, 30f)));
            _cfgLightIntensityMultiplier = Config.Bind("Visuals", "LightIntensityMultiplier", 1.0f, new ConfigDescription("Scale factor for the point light cast onto decks and waves.", new AcceptableValueRange<float>(0.1f, 3.0f)));
            _cfgFlareVolume = Config.Bind("Audio", "FlareVolume", 0.85f, new ConfigDescription("Volume for procedural flare launch, pop, and burn audio.", new AcceptableValueRange<float>(0f, 1.0f)));

            _selectedColor = FlarePalette.Sanitize(_cfgDefaultColor.Value);
            _visuals = new FlareVisualController(Logger);
            FlareAudio.EnsureBuilt(Logger);

            // 1. Register as ClientOptional via the zero-reference CoopModBridge:
            //    - Vanilla / Solo sessions work seamlessly without SailwindCoop installed.
            //    - In multiplayer, compatible peers (all bubbles or LAN) receive live flare broadcasts.
            _coop = new CoopModBridge(
                modGuid: ModGuid,
                displayName: ModName,
                modVersion: ModVersion,
                schemaVersion: FlareProtocol.SchemaVersion,
                requirementPolicy: CoopModBridge.PolicyClientOptional);

            _coop.SessionStarted += OnSessionStarted;
            _coop.SessionEnded += OnSessionEnded;
            _coop.StateChanged += OnStateChanged;
            _coop.RegisterPacketHandler(FlareProtocol.MsgFlareLaunched, reliable: true, OnFlarePacketReceived);

            Logger.LogInfo("[SignalFlares] Initialized v" + ModVersion +
                " (SailwindCoop loaded=" + CoopModBridge.IsCoopLoaded +
                ", BridgeApi=" + CoopModBridge.BridgeApiVersion + ")");
        }

        private void OnSessionStarted(byte topology, uint localNetId, Guid localPlayerId, bool isBubbleLeader, bool isWorldAuthority)
        {
            _coop.RunGuarded(() =>
            {
                _localPlayerId = localPlayerId;
                _dedup.Clear();

                if (_localPlayerId == Guid.Empty)
                    return;

                // Restore personal flare color stored privately on the server (VisibilityOwnerOnly)
                if (_coop.TryGetState(CoopModBridge.ScopePlayer, FlareProtocol.KeyPreferredColor, out byte[] rawColor, out _, playerId: _localPlayerId) &&
                    FlareProtocol.TryDecodePreferredColor(rawColor, out FlareColor savedColor))
                {
                    _selectedColor = savedColor;
                    _cfgDefaultColor.Value = savedColor;
                }
                else
                {
                    PersistPreferredColor(_selectedColor);
                }
            });
        }

        private void OnSessionEnded(string reason)
        {
            _localPlayerId = Guid.Empty;
            _dedup.Clear();
            _visuals.ClearAll();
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
            _coop.RunGuarded(() =>
            {
                if (deleted) return;

                if (scope == CoopModBridge.ScopePlayer &&
                    keyId == FlareProtocol.KeyPreferredColor &&
                    playerId == _localPlayerId &&
                    _localPlayerId != Guid.Empty &&
                    FlareProtocol.TryDecodePreferredColor(value, out FlareColor savedColor))
                {
                    _selectedColor = savedColor;
                    _cfgDefaultColor.Value = savedColor;
                    return;
                }

                // Spawn active mid-air flares on WorldJoin / Reconnect baselines
                if (scope == CoopModBridge.ScopePlayer &&
                    keyId == FlareProtocol.KeyLastActiveFlare &&
                    isBaseline &&
                    GameState.playing &&
                    !GameState.currentlyLoading &&
                    FlareProtocol.TryDecodeLaunch(value, out FlareLaunchData launch))
                {
                    double ageSeconds = (DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() - launch.FiredAtUtcMs) * 0.001;
                    if (ageSeconds < -2.0 || ageSeconds >= FlareBallistics.TotalDurationSeconds - 0.5f)
                        return;

                    float clampedAge = ageSeconds < 0.0 ? 0f : (float)ageSeconds;
                    if (_dedup.TryMarkSeen(launch.FlareUid))
                    {
                        _visuals.SpawnFlare(
                            launch,
                            clampedAge,
                            playLaunchSound: false,
                            audioVolume: _cfgFlareVolume.Value,
                            lightIntensityMultiplier: _cfgLightIntensityMultiplier.Value);
                    }
                }
            });
        }

        private void OnFlarePacketReceived(uint senderNetId, ushort msgId, bool reliable, byte[] payload)
        {
            _coop.RunGuarded(() =>
            {
                if (!GameState.playing || GameState.currentlyLoading)
                    return;

                if (FlareProtocol.TryDecodeLaunch(payload, out FlareLaunchData launch) &&
                    _dedup.TryMarkSeen(launch.FlareUid))
                {
                    _visuals.SpawnFlare(
                        launch,
                        initialAgeSeconds: 0f,
                        playLaunchSound: true,
                        audioVolume: _cfgFlareVolume.Value,
                        lightIntensityMultiplier: _cfgLightIntensityMultiplier.Value);
                }
            });
        }

        private void Update()
        {
            if (!GameState.playing)
            {
                if (_visuals.ActiveCount > 0)
                    _visuals.ClearAll();
                return;
            }

            if (GameState.currentlyLoading)
                return;

            _visuals.Tick(
                Time.deltaTime,
                _cfgFlareVolume.Value,
                _cfgLightIntensityMultiplier.Value);

            if (!IsGameplayInputAllowed())
                return;

            bool cyclePressed = _cfgCycleColorKey.Value != KeyCode.None && Input.GetKeyDown(_cfgCycleColorKey.Value);
            bool fireKeyPressed = _cfgFireKey.Value != KeyCode.None && Input.GetKeyDown(_cfgFireKey.Value);
            bool shiftHeld = Input.GetKey(KeyCode.LeftShift) || Input.GetKey(KeyCode.RightShift);

            if (cyclePressed || (fireKeyPressed && shiftHeld))
            {
                CycleSelectedColor();
                return;
            }

            if (fireKeyPressed && !shiftHeld)
            {
                TryFireLocalFlare();
            }
        }

        private static bool IsGameplayInputAllowed()
        {
            return Application.isFocused &&
                   GameState.playing &&
                   !GameState.currentlyLoading &&
                   !GameState.inCursorMenu &&
                   GameState.inBed == null &&
                   Time.timeScale > 0f;
        }

        private void CycleSelectedColor()
        {
            _selectedColor = FlarePalette.CycleNext(_selectedColor);
            _cfgDefaultColor.Value = _selectedColor;

            if (CoopModBridge.IsInSession && _localPlayerId != Guid.Empty)
                PersistPreferredColor(_selectedColor);

            ShowToast("Flare: " + FlarePalette.DisplayName(_selectedColor), _selectedColor, 2.4f);
        }

        private void PersistPreferredColor(FlareColor color)
        {
            if (_localPlayerId == Guid.Empty) return;
            _coop.SetState(
                scope: CoopModBridge.ScopePlayer,
                keyId: FlareProtocol.KeyPreferredColor,
                value: FlareProtocol.EncodePreferredColor(color),
                playerId: _localPlayerId,
                visibility: CoopModBridge.VisibilityOwnerOnly);
        }

        private void TryFireLocalFlare()
        {
            if (Time.unscaledTime < _nextFireAllowedAt)
                return;

            _coop.RunGuarded(() =>
            {
                Transform playerBody = FlareCoords.ResolveLocalPlayerBody(_coop);
                if (playerBody == null)
                    return;

                _nextFireAllowedAt = Time.unscaledTime + Mathf.Clamp(_cfgCooldownSeconds.Value, 0.5f, 30f);

                FlareCoords.ComputeLaunchOriginAndDirection(playerBody, out Vector3 worldOrigin, out Vector3 worldDir);

                // Always transmit open-world positions in Real Space so Sailwind's floating origin shifts match across clients
                Vector3 realOrigin = FlareCoords.ToReal(worldOrigin);
                bool fromBoat = _coop.TryGetBoatIndex(playerBody, out ushort boatIdx);
                FlareCoords.SampleCurrentWind(out float windX, out float windZ);

                uint flareUid = GenerateNonZeroFlareUid();
                var launch = new FlareLaunchData
                {
                    FlareUid = flareUid,
                    Color = _selectedColor,
                    FromBoat = fromBoat,
                    BoatIndex = fromBoat ? boatIdx : ushort.MaxValue,
                    FiredAtUtcMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
                    OriginReal = FlareCoords.FromUnity(realOrigin),
                    Direction = FlareCoords.FromUnity(worldDir),
                    WindX = windX,
                    WindZ = windZ,
                };

                _dedup.TryMarkSeen(flareUid);
                _visuals.SpawnFlare(
                    launch,
                    initialAgeSeconds: 0f,
                    playLaunchSound: true,
                    audioVolume: _cfgFlareVolume.Value,
                    lightIntensityMultiplier: _cfgLightIntensityMultiplier.Value);

                if (CoopModBridge.IsInSession)
                {
                    byte[] payload = FlareProtocol.EncodeLaunch(launch);

                    // RouteToAllSessionPeers reaches crews across different spatial bubbles (2-5+ km away)
                    _coop.SendPacket(
                        routingTarget: CoopModBridge.RouteToAllSessionPeers,
                        messageId: FlareProtocol.MsgFlareLaunched,
                        rawPayload: payload,
                        reliable: true);

                    // Keep the latest shot visible in public player state for late joiners
                    if (_localPlayerId != Guid.Empty)
                    {
                        _coop.SetState(
                            scope: CoopModBridge.ScopePlayer,
                            keyId: FlareProtocol.KeyLastActiveFlare,
                            value: payload,
                            playerId: _localPlayerId,
                            visibility: CoopModBridge.VisibilityPublic);
                    }
                }

                ShowToast("Fired " + FlarePalette.DisplayName(_selectedColor) + " flare", _selectedColor, 2.2f);
            });
        }

        private uint GenerateNonZeroFlareUid()
        {
            _localSeq++;
            byte[] entropy = Guid.NewGuid().ToByteArray();
            uint randBits = BitConverter.ToUInt32(entropy, 0);
            uint uid = (randBits & 0xFFFF0000u) | (_localSeq & 0x0000FFFFu);
            return uid == 0u ? 1u : uid;
        }

        private void ShowToast(string text, FlareColor color, float durationSec)
        {
            _toastText = text;
            _toastColor = color;
            _toastUntil = Time.unscaledTime + durationSec;
        }

        private void OnGUI()
        {
            try
            {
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
                GUI.contentColor = new Color(0.95f, 0.90f, 0.80f, fade);
                var labelRect = new Rect(rect.x + 32f, rect.y, rect.width - 40f, rect.height);
                GUI.Label(labelRect, _toastText, _toastLabelStyle);

                GUI.contentColor = prevContent;
                GUI.color = prevColor;
            }
            catch
            {
            }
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

            if (_toastBoxStyle == null)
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
    }
}
