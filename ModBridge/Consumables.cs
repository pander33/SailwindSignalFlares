using System;
using UnityEngine;

namespace SailwindCoop.ModBridge
{
    // Keep the extension separate from the base API: old clients must not masquerade as Solo.
    public sealed partial class CoopModBridge
    {
        private delegate bool Request(string guid, string requestId, byte op, uint sourceId,
            int prefabIndex, int expectedAmount, string offerKey, Action<bool, uint, int, string> completed);
        private Request _request;
        private Func<string, GameObject[], bool> _register;
        private Func<string, uint, GameObject, bool> _bind;
        private Func<string, bool> _ready;
        private Func<string, bool> _network;

        public bool RegisterConsumables(GameObject[] prefabs)
        {
            if (!EnsureBound()) return false;
            if (_register == null)
            {
                Type entry = FindBridgeEntryType();
                if (entry == null) return false;
                try
                {
                    _request = Bind<Request>(entry, "TryRequestConsumable");
                    _bind = Bind<Func<string, uint, GameObject, bool>>(entry, "TryBindConsumable");
                    _ready = Bind<Func<string, bool>>(entry, "IsConsumableSessionReady");
                    _network = Bind<Func<string, bool>>(entry, "IsConsumableNetworkGame");
                    _register = Bind<Func<string, GameObject[], bool>>(entry, "RegisterConsumablePrefabs");
                }
                catch (MissingMethodException) { return false; }
                catch (ArgumentException) { return false; }
            }
            return _register(ModGuid, prefabs);
        }

        public bool IsNetworkWorld => IsInSession || Topology != TopologyOffline || (_network != null && _network(ModGuid));

        public bool ConsumablesReady => _register != null && IsInSession && _ready(ModGuid);

        public bool RequestConsumable(string requestId, byte op, uint id, int prefab, int amount,
            string key, Action<bool, uint, int, string> completed) =>
            ConsumablesReady && _request(ModGuid, requestId, op, id, prefab, amount, key ?? "", completed);

        public bool BindConsumable(uint id, GameObject instance) =>
            ConsumablesReady && id != 0 && _bind(ModGuid, id, instance);
    }
}
