using System;
using HarmonyLib;
using SailwindCoop.ModBridge;
using SailwindSignalFlares.Core;
using UnityEngine;

namespace SailwindSignalFlares
{
    public sealed partial class SignalFlaresPlugin
    {
        internal static SignalFlaresPlugin Instance { get; private set; }
        private Harmony _itemHooks;
        private readonly FlareOperationGate _gate = new FlareOperationGate();
        private bool _requiresBridge;
        private bool _bindings;
        private bool _needsReconnect;
        private float _pendingSince;
        private int _lastOperationFrame = -1;
        internal bool ItemsReady { get; private set; }
        private GoPointer _reservedHand;
        private bool _leaving;
        private bool _localClassicOwner;
        internal bool ReserveInput(GoPointer hand) => _gate.Pending != null && !_needsReconnect && hand == _reservedHand;
        internal bool NetworkGame => _leaving || _coop.IsNetworkWorld ||
            (_requiresBridge && !CoopModBridge.IsCoopLoaded);

        private void InstallItems()
        {
            Instance = this;
            _requiresBridge = BepInEx.Bootstrap.Chainloader.PluginInfos.ContainsKey("com.sailwind.coop");
            _itemHooks = new Harmony(ModGuid);
            try { FlareShops.Install(_itemHooks); }
            catch (Exception e) { RegistrationError(e); }
        }

        internal void RegistrationError(Exception error)
        {
            ItemsReady = _bindings = false;
            Logger.LogError("[SignalFlares] Unable to register consumables: " + error);
        }

        internal void BindStock(GameObject[] prefabs)
        {
            ItemsReady = true;
            _bindings = _coop.RegisterConsumables(prefabs);
            if (!_bindings && (_requiresBridge || CoopModBridge.IsCoopLoaded))
                Logger.LogWarning("[SignalFlares] Co-op consumables API unavailable. Multiplayer purchases and use are disabled.");
        }

        private void ResetStock()
        {
            _gate.Reset();
            _reservedHand = null;
            _needsReconnect = false;
            _lastOperationFrame = -1;
        }

        private void CheckPending()
        {
            // Classic hosts can close the session while continuing to play their original save.
            // Never enable solo mutations in a guest copy when the transport drops.
            if (!GameState.playing || (_leaving && _localClassicOwner && _bindings &&
                !GameState.currentlyLoading && !_coop.IsNetworkWorld))
            {
                _leaving = false;
                _localClassicOwner = false;
            }
            if (_gate.Pending != null && !_needsReconnect && Time.realtimeSinceStartup - _pendingSince >= 20f)
                UnknownOutcome();
        }

        private void UnknownOutcome()
        {
            _needsReconnect = true;
            ShowToast("Item sync pending. Please reconnect.", FlareColor.WarningAmber, 5f);
        }

        private void Reject(string reason) =>
            ShowToast(string.IsNullOrEmpty(reason) ? "Action cancelled" : reason, FlareColor.WarningAmber, 3f);

        private bool CanAct()
        {
            if (!ItemsReady || _destroyed || !IsGameplayInputAllowed() || _lastOperationFrame == Time.frameCount)
                return false;
            if (_needsReconnect) { Reject("Reconnect to refresh items"); return false; }
            if (_gate.Pending != null) { Reject("Waiting for confirmation"); return false; }
            if (NetworkGame && (!_bindings || !_coop.ConsumablesReady))
            {
                Reject("Signal items unavailable in this session");
                return false;
            }
            return true;
        }

        private void Submit(byte op, FlareSupply source, GoPointer hand, string offerKey, int expectedRemaining, Action<uint> apply)
        {
            uint id = 0;
            if (op != FlareStock.Buy && (!_coop.TryGetItemId(source, out id) || id == 0))
            {
                Reject("Waiting for shared item");
                return;
            }
            if (!_gate.Begin(out string token)) return;
            _reservedHand = hand;
            _pendingSince = Time.realtimeSinceStartup;
            _lastOperationFrame = Time.frameCount;
            try
            {
                // Classic host can call back inline. Never initiate another request on a timeout.
                bool queued = _coop.RequestConsumable(token, op, id, source.Prefab, (int)source.amount, offerKey,
                    (success, grant, remaining, reason) =>
                    {
                        if (!_gate.Complete(token) || _destroyed || !CoopModBridge.IsInSession) return;
                        if (!success)
                        {
                            if (string.IsNullOrEmpty(reason) ||
                                reason.IndexOf("timeout", StringComparison.OrdinalIgnoreCase) >= 0 ||
                                reason.IndexOf("no confirmation", StringComparison.OrdinalIgnoreCase) >= 0 ||
                                reason.IndexOf("unknown", StringComparison.OrdinalIgnoreCase) >= 0)
                                UnknownOutcome();
                            else Reject(reason);
                            return;
                        }
                        if (remaining != expectedRemaining || (op == FlareStock.Use) != (grant == 0))
                        {
                            UnknownOutcome();
                            return;
                        }
                        try { apply(grant); }
                        catch (Exception e) { Logger.LogError("[SignalFlares] Grant projection: " + e); UnknownOutcome(); }
                    });
                if (!queued && _gate.Complete(token)) Reject("Could not request item");
            }
            catch (Exception e)
            {
                if (_gate.Complete(token)) UnknownOutcome();
                Logger.LogWarning("[SignalFlares] Consumable request: " + e.Message);
            }
        }

        internal void BuyBox(FlareSupply box, ShopItemSpawner shelf, ShopArea area, int port)
        {
            if (!CanAct() || !NetworkGame || box.amount != FlareStock.Capacity) return;
            var hand = box.Buyer;
            if (!hand || (hand.GetHeldItem() && hand.GetHeldItem() != box)) { Reject("Free your hand first"); return; }
            int prefab = box.Prefab;
            Vector3 at = CoopModBridge.ToRealPos(shelf.transform.position);
            string key = FlareStock.OfferKey(port, prefab, at.x, at.y, at.z);
            if (key == null) return;
            Submit(FlareStock.Buy, box, hand, key, FlareStock.Capacity, grant =>
            {
                FlareShops.Retire(box, shelf, area);
                if (!ProjectGrant(hand, prefab, grant)) UnknownOutcome();
                else ShowToast("Bought " + FlarePalette.DisplayName(FlareStock.ColorOf(prefab)) + " box (8)", FlareStock.ColorOf(prefab), 2f);
            });
        }

        internal void TakeOne(FlareSupply box, GoPointer pointer)
        {
            if (!CanAct() || !pointer || !box || box.held || pointer.GetHeldItem() != null) return;
            if (!FlareStock.TryTake(box.Prefab, box.amount, box.sold, true, out int remaining, out int single))
            {
                Reject("No signals left");
                return;
            }
            if (!NetworkGame)
            {
                _lastOperationFrame = Time.frameCount;
                if (ProjectGrant(pointer, single, 0))
                {
                    box.amount = remaining;
                    box.UpdateLookText();
                }
                return;
            }
            Submit(FlareStock.Take, box, pointer, "", remaining, grant =>
            {
                // The replicated item update owns the count; do not subtract a second time.
                if (box && box.amount > remaining) { box.amount = remaining; box.UpdateLookText(); }
                if (!ProjectGrant(pointer, single, grant)) UnknownOutcome();
            });
        }

        private bool ProjectGrant(GoPointer hand, int prefab, uint granted)
        {
            if (!hand || !GameState.playing || GameState.currentlyLoading) return false;
            bool shared = granted != 0;
            if (shared != NetworkGame) return false;
            if (shared && _coop.TryGetItem(granted, out GameObject existing) && existing)
            {
                var ready = existing.GetComponent<FlareSupply>();
                if (!ready || !ready.sold || ready.Prefab != prefab) return false;
                if (!hand.GetHeldItem() && !ready.held) hand.PickUpItem(ready);
                return hand.GetHeldItem() == ready;
            }
            if (!shared && hand.GetHeldItem()) return false;
            var template = FlareCatalog.Find(prefab);
            if (!template || !FloatingOriginManager.instance) return false;
            var go = Instantiate(template, hand.transform.position + hand.transform.forward * .6f, Quaternion.identity);
            var item = go.GetComponent<FlareSupply>();
            var save = go.GetComponent<SaveablePrefab>();
            item.sold = true;
            go.transform.SetParent(FloatingOriginManager.instance.transform, true);
            if (shared && !_coop.BindConsumable(granted, go))
            {
                Destroy(go);
                return false;
            }
            save.RegisterToSave();
            if (hand.GetHeldItem()) return false;
            hand.PickUpItem(item);
            if (hand.GetHeldItem() == item) return true;
            if (!shared) item.DestroyItem();
            return false;
        }

        private void Consume(FlareSupply item, Action confirmed)
        {
            if (NetworkGame)
            {
                // ItemSync removes the confirmed item and clears the pointer before the callback.
                Submit(FlareStock.Use, item, item.held, "", 0, _ => confirmed());
                return;
            }
            _lastOperationFrame = Time.frameCount;
            var hand = item.held;
            hand.DropItem();
            item.amount = 0;
            item.DestroyItem();
            confirmed();
        }
    }
}
