using System;
using System.Collections.Generic;

namespace SailwindSignalFlares.Core
{
    /// <summary>
    /// Buffers incoming live and baseline flare launches until the local world, floating origin, and
    /// post-join teleport settle so pre-teleport 8 km horizon checks do not prematurely cull active flares.
    /// Live cross-bubble flares wait until burnout so ships sailing into 8 km range still render them;
    /// distant baseline flares use a 2.5 s settled grace window after join/teleport. Pure C#.
    /// </summary>
    public sealed class FlarePendingQueue
    {
        public const int MaxPending = 32;
        public const double SettledBaselineCullGraceSeconds = 2.5;

        private sealed class Entry
        {
            public FlareLaunchData Launch;
            public bool IsBaseline;
            public EffectRunStamp Stamp;
            public double ReceivedRealtimeSec;
            public double FirstSettledOutOfRangeRealtimeSec;
        }

        private readonly List<Entry> _entries = new List<Entry>();

        public int Count => _entries.Count;

        public bool Enqueue(in FlareLaunchData launch, bool isBaseline, double nowRealtimeSec, FlareDeduplicator dedup, EffectRunStamp stamp = default)
        {
            if (isBaseline && !stamp.IsValid) return false;
            if (launch.FlareUid == 0u)
                return false;
            if (dedup != null && dedup.Contains(launch.FlareUid))
                return false;

            for (int i = 0; i < _entries.Count; i++)
            {
                if (_entries[i].Launch.FlareUid == launch.FlareUid)
                {
                    if (!isBaseline && _entries[i].IsBaseline)
                    {
                        // A live packet wins over an unverified/stale baseline with the same UID.
                        _entries.RemoveAt(i);
                        break;
                    }
                    return false;
                }
            }

            if (_entries.Count >= MaxPending)
                _entries.RemoveAt(0);

            _entries.Add(new Entry
            {
                Launch = launch,
                IsBaseline = isBaseline,
                Stamp = stamp,
                ReceivedRealtimeSec = nowRealtimeSec,
                FirstSettledOutOfRangeRealtimeSec = -1.0,
            });
            return true;
        }

        public void DrainReady(
            bool worldReady,
            EffectRunStamp clock,
            double nowRealtimeSec,
            in FlareVec3 observerRealPos,
            float horizonMeters,
            FlareDeduplicator dedup,
            Func<FlareLaunchData, float, bool, bool> spawnAction)
        {
            if (_entries.Count == 0)
                return;

            double maxDistSq = (double)horizonMeters * horizonMeters;

            for (int i = 0; i < _entries.Count; i++)
            {
                Entry entry = _entries[i];
                if (dedup != null && dedup.Contains(entry.Launch.FlareUid))
                {
                    _entries.RemoveAt(i--);
                    continue;
                }

                float ageSeconds;
                if (entry.IsBaseline)
                {
                    // Baselines can precede the first sample. Never guess their UTC age or replay
                    // them after a restart. Missing-clock entries age out even on older runtimes.
                    if (!clock.IsValid && nowRealtimeSec - entry.ReceivedRealtimeSec < FlareBallistics.TotalDurationSeconds) continue;
                    if (!entry.Stamp.TryAge(clock, out double age) || age >= FlareBallistics.TotalDurationSeconds - 0.5)
                    {
                        _entries.RemoveAt(i--);
                        continue;
                    }
                    ageSeconds = (float)age;
                }
                else
                {
                    double liveAge = nowRealtimeSec - entry.ReceivedRealtimeSec;
                    if (liveAge < -0.1 || liveAge >= FlareBallistics.TotalDurationSeconds - 0.5)
                    {
                        _entries.RemoveAt(i--);
                        continue;
                    }
                    ageSeconds = (float)(liveAge < 0.0 ? 0.0 : liveAge);
                }

                if (!worldReady)
                {
                    entry.FirstSettledOutOfRangeRealtimeSec = -1.0;
                    continue;
                }

                FlareKinematicsSample sample = FlareBallistics.Evaluate(entry.Launch, ageSeconds);
                if (sample.ExpiredOrQuenched)
                {
                    if (dedup != null) dedup.TryMarkSeen(entry.Launch.FlareUid);
                    _entries.RemoveAt(i--);
                    continue;
                }

                double dx = (double)sample.RealPosition.X - observerRealPos.X;
                double dy = (double)sample.RealPosition.Y - observerRealPos.Y;
                double dz = (double)sample.RealPosition.Z - observerRealPos.Z;
                double distSq = dx * dx + dy * dy + dz * dz;

                if (distSq <= maxDistSq)
                {
                    bool spawned = spawnAction == null || spawnAction(entry.Launch, ageSeconds, !entry.IsBaseline);
                    if (spawned)
                    {
                        if (dedup != null) dedup.TryMarkSeen(entry.Launch.FlareUid);
                        _entries.RemoveAt(i--);
                        continue;
                    }
                }

                if (entry.IsBaseline)
                {
                    if (entry.FirstSettledOutOfRangeRealtimeSec < 0.0)
                        entry.FirstSettledOutOfRangeRealtimeSec = nowRealtimeSec;
                    else if (nowRealtimeSec - entry.FirstSettledOutOfRangeRealtimeSec >= SettledBaselineCullGraceSeconds)
                    {
                        if (dedup != null) dedup.TryMarkSeen(entry.Launch.FlareUid);
                        _entries.RemoveAt(i--);
                    }
                }
            }
        }

        public void Clear()
        {
            _entries.Clear();
        }
    }

    /// <summary>
    /// Coordinates client flare color preferences (handling pre-SessionStarted joins, P2P late baselines,
    /// self-echo races, and external config changes), debounced flushes, and ephemeral server state cleanup.
    /// Pure C# for headless testing.
    /// </summary>
    public sealed class FlareSessionState
    {
        public const float NetworkColorDebounceSeconds = 0.45f;
        public const float ConfigColorDebounceSeconds = 1.25f;
        public const float ActiveFlareStateTtlSeconds = FlareBallistics.TotalDurationSeconds + 1.0f;

        private float _flushNetworkAt;
        private float _flushConfigAt;
        private float _clearPublishedAt;
        private uint _activeRevision, _dueCleanupRevision;
        private byte[] _awaitingActivePublication;

        private void ResetCleanup()
        {
            _activeRevision = _dueCleanupRevision = 0;
            _awaitingActivePublication = null;
        }

        // Match a local publication only to its own committed state echo, never to whatever value
        // happens to occupy the player's active-effect key at expiration.
        public void ObserveActivePublication(Guid playerId, uint revision, byte[] payload)
        {
            if (playerId == Guid.Empty || playerId != LocalPlayerId || revision == 0 ||
                _awaitingActivePublication == null || payload == null ||
                payload.Length != _awaitingActivePublication.Length) return;
            for (int i = 0; i < payload.Length; ++i)
                if (payload[i] != _awaitingActivePublication[i]) return;
            _activeRevision = revision;
            _awaitingActivePublication = null;
        }

        public uint TakeCleanupRevision()
        {
            uint revision = _dueCleanupRevision;
            _dueCleanupRevision = 0;
            return revision;
        }

        private void ExpireCleanup()
        {
            _dueCleanupRevision = _activeRevision;
            _activeRevision = 0;
            _awaitingActivePublication = null;
        }
        private bool _preSessionNetworkColorPending;
        private bool _needsDeleteStalePublishedFlare;
        private byte[] _deferredActiveFlarePayload;
        private float _deferredActiveFlareAt;

        public FlareColor SelectedColor { get; private set; }
        public Guid LocalPlayerId { get; private set; }
        public bool PreferredColorNetworkDirty { get; private set; }
        public bool ConfigDirty { get; private set; }
        public bool HasPublishedActiveFlare { get; private set; }

        public FlareSessionState(FlareColor initialColor)
        {
            SelectedColor = FlarePalette.Sanitize(initialColor);
        }

        public void BeginSession(Guid localPlayerId, bool hasServerColor, FlareColor serverColor)
        {
            ResetCleanup();
            LocalPlayerId = localPlayerId;
            HasPublishedActiveFlare = false;
            _needsDeleteStalePublishedFlare = false;

            if (localPlayerId == Guid.Empty)
                return;

            if (_preSessionNetworkColorPending)
            {
                // Preserve user color cycled while IsInSession was true before SessionStarted fired
                _preSessionNetworkColorPending = false;
                PreferredColorNetworkDirty = true;
                _flushNetworkAt = 0f;
                return;
            }

            PreferredColorNetworkDirty = false;

            if (hasServerColor)
            {
                FlareColor sanitized = FlarePalette.Sanitize(serverColor);
                if (SelectedColor != sanitized)
                {
                    SelectedColor = sanitized;
                    ConfigDirty = true;
                    _flushConfigAt = 0f;
                }
            }
        }

        public void EndSession()
        {
            ResetCleanup();
            LocalPlayerId = Guid.Empty;
            PreferredColorNetworkDirty = false;
            _preSessionNetworkColorPending = false;
            HasPublishedActiveFlare = false;
            _needsDeleteStalePublishedFlare = false;
            _deferredActiveFlarePayload = null;
        }

        public bool OnRemotePreferredColor(Guid playerId, FlareColor serverColor, bool isBaseline, bool fromServerPlugin)
        {
            if (LocalPlayerId == Guid.Empty || playerId != LocalPlayerId)
                return false;
            if (!isBaseline && !fromServerPlugin)
                return false;
            if (PreferredColorNetworkDirty || _preSessionNetworkColorPending)
                return false;

            FlareColor sanitized = FlarePalette.Sanitize(serverColor);
            if (SelectedColor != sanitized)
            {
                SelectedColor = sanitized;
                ConfigDirty = true;
                _flushConfigAt = 0f;
                return true;
            }
            return false;
        }

        public FlareColor CycleColor(float nowUnscaled, bool inSession)
        {
            SelectedColor = FlarePalette.CycleNext(SelectedColor);
            ConfigDirty = true;
            _flushConfigAt = nowUnscaled + ConfigColorDebounceSeconds;

            if (inSession)
            {
                if (LocalPlayerId != Guid.Empty)
                {
                    PreferredColorNetworkDirty = true;
                    _preSessionNetworkColorPending = false;
                    _flushNetworkAt = nowUnscaled + NetworkColorDebounceSeconds;
                }
                else
                {
                    _preSessionNetworkColorPending = true;
                }
            }
            return SelectedColor;
        }

        public void OnExternalConfigColorChanged(FlareColor newColor, float nowUnscaled, bool inSession)
        {
            FlareColor sanitized = FlarePalette.Sanitize(newColor);
            bool changed = SelectedColor != sanitized;
            SelectedColor = sanitized;
            ConfigDirty = false;

            if (changed && inSession)
            {
                if (LocalPlayerId != Guid.Empty)
                {
                    PreferredColorNetworkDirty = true;
                    _preSessionNetworkColorPending = false;
                    _flushNetworkAt = nowUnscaled + NetworkColorDebounceSeconds;
                }
                else
                {
                    _preSessionNetworkColorPending = true;
                }
            }
        }

        public void RecordPublishedActiveFlare(float nowUnscaled, byte[] payload = null)
        {
            ResetCleanup();
            _awaitingActivePublication = payload;
            HasPublishedActiveFlare = true;
            _clearPublishedAt = nowUnscaled + ActiveFlareStateTtlSeconds;
            _needsDeleteStalePublishedFlare = false;
            _deferredActiveFlarePayload = null;
        }

        public void DeferActiveFlarePublish(byte[] payload, float nowUnscaled)
        {
            _deferredActiveFlarePayload = payload;
            _deferredActiveFlareAt = nowUnscaled;
            _needsDeleteStalePublishedFlare = false;
        }

        public void OnLocalBaselineActiveFlare(double ageSeconds, float nowUnscaled, uint revision = 0)
        {
            if (_deferredActiveFlarePayload != null || _awaitingActivePublication != null ||
                (HasPublishedActiveFlare && (revision == 0 || revision <= _activeRevision)))
                return;
            _activeRevision = revision;
            _needsDeleteStalePublishedFlare = false;
            HasPublishedActiveFlare = false;

            if (ageSeconds < 0 || ageSeconds >= FlareBallistics.TotalDurationSeconds)
            {
                _needsDeleteStalePublishedFlare = true;
            }
            else
            {
                double rem = ActiveFlareStateTtlSeconds - Math.Max(0.0, ageSeconds);
                HasPublishedActiveFlare = true;
                _clearPublishedAt = nowUnscaled + (float)Math.Max(0.5, rem);
            }
        }

        public void PollMaintenance(
            float nowUnscaled,
            bool inSession,
            bool forceFlushColor,
            out bool flushNetworkColor,
            out bool flushConfigSave,
            out bool clearPublishedActiveFlare,
            out byte[] publishDeferredActiveFlare)
        {
            flushNetworkColor = false;
            flushConfigSave = false;
            clearPublishedActiveFlare = false;
            publishDeferredActiveFlare = null;

            if (!inSession)
            {
                _preSessionNetworkColorPending = false;
                _deferredActiveFlarePayload = null;
            }

            if (inSession && LocalPlayerId != Guid.Empty && PreferredColorNetworkDirty &&
                (forceFlushColor || nowUnscaled >= _flushNetworkAt))
            {
                PreferredColorNetworkDirty = false;
                flushNetworkColor = true;
            }

            if (ConfigDirty && (forceFlushColor || nowUnscaled >= _flushConfigAt))
            {
                ConfigDirty = false;
                flushConfigSave = true;
            }

            if (inSession && LocalPlayerId != Guid.Empty && _deferredActiveFlarePayload != null)
            {
                byte[] payload = _deferredActiveFlarePayload;
                float firedAt = _deferredActiveFlareAt;
                _deferredActiveFlarePayload = null;

                if (nowUnscaled - firedAt < FlareBallistics.TotalDurationSeconds - 0.5f)
                {
                    publishDeferredActiveFlare = payload;
                    RecordPublishedActiveFlare(firedAt, payload);
                }
            }

            if (inSession && LocalPlayerId != Guid.Empty &&
                (_needsDeleteStalePublishedFlare || (HasPublishedActiveFlare && nowUnscaled >= _clearPublishedAt)))
            {
                _needsDeleteStalePublishedFlare = false;
                HasPublishedActiveFlare = false;
                ExpireCleanup();
                clearPublishedActiveFlare = true;
            }
        }
    }
}
