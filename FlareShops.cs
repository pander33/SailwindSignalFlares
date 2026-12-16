using System;
using HarmonyLib;
using SailwindSignalFlares.Core;
using UnityEngine;

namespace SailwindSignalFlares
{
    internal static class FlareShops
    {
        private static readonly System.Reflection.FieldInfo Area = AccessTools.Field(typeof(ShipItem), "shopArea");
        private static readonly System.Reflection.FieldInfo SpawnerItem = AccessTools.Field(typeof(ShopItemSpawner), "item");
        private static readonly System.Reflection.FieldInfo Available = AccessTools.Field(typeof(ShopItemSpawner), "itemAvailableAtShop");
        private static readonly System.Reflection.FieldInfo Respawn = AccessTools.Field(typeof(ShopItemSpawner), "respawnTimer");

        internal static bool HasShop(ShipItem item) => GetArea(item)?.GetShopkeeper() != null;
        private static ShopArea GetArea(ShipItem item) => Area.GetValue(item) as ShopArea;

        internal static void Install(Harmony harmony)
        {
            // Block only additional local button-downs for that hand while waiting. Do not
            // suppress network-driven drops, authoritative despawns, or other players.
            harmony.Patch(AccessTools.Method(typeof(GoPointer), nameof(GoPointer.MainButtonDown)),
                prefix: Method(nameof(HandInput)));
            harmony.Patch(AccessTools.Method(typeof(GoPointer), nameof(GoPointer.AltButtonDown)),
                prefix: Method(nameof(HandInput)));
            harmony.Patch(AccessTools.Method(typeof(PrefabsDirectory), "Start"),
                prefix: Method(nameof(OnDirectory)));
            harmony.Patch(AccessTools.Method(typeof(ShopItemSpawner), "Start"),
                postfix: Method(nameof(OnSpawner)));
            harmony.Patch(AccessTools.Method(typeof(Shopkeeper), nameof(Shopkeeper.TryToSellItem)),
                prefix: Method(nameof(Buy)));
            harmony.Patch(AccessTools.Method(typeof(Shopkeeper), nameof(Shopkeeper.TryToBuyItem)),
                prefix: Method(nameof(Resell)));
            harmony.Patch(AccessTools.Method(typeof(Shopkeeper), nameof(Shopkeeper.GetLocalPrice)),
                postfix: Method(nameof(Quote)));
            harmony.Patch(AccessTools.Method(typeof(Shopkeeper), nameof(Shopkeeper.GetLocalPriceString)),
                postfix: Method(nameof(QuoteString)));
            harmony.Patch(AccessTools.Method(typeof(BuyItemUI), nameof(BuyItemUI.ActivateUI)),
                prefix: Method(nameof(Offer)));
            harmony.Patch(AccessTools.Method(typeof(BuyItemUI), "Update"),
                postfix: new HarmonyMethod(AccessTools.Method(typeof(FlareShops), nameof(RefreshPrice))) { priority = Priority.Last });
            if (PrefabsDirectory.instance) OnDirectory(PrefabsDirectory.instance);
        }

        private static bool HandInput(GoPointer __instance, ref bool __result)
        {
            if (!SignalFlaresPlugin.Instance || !SignalFlaresPlugin.Instance.ReserveInput(__instance)) return true;
            __result = false;
            return false;
        }

        private static HarmonyMethod Method(string name) =>
            new HarmonyMethod(AccessTools.Method(typeof(FlareShops), name)) { priority = Priority.First };

        private static void OnDirectory(PrefabsDirectory __instance)
        {
            try { FlareCatalog.Register(__instance); }
            catch (Exception e) { SignalFlaresPlugin.Instance?.RegistrationError(e); }
        }

        internal static int Port(int scene) => scene == 1 ? 0 : scene == 9 ? 9 : scene == 15 ? 15 : -1;

        // Native equipment stalls: use the surveyed fishing-hook stand only, never every shop.
        private static void OnSpawner(ShopItemSpawner __instance)
        {
            if (!__instance || !__instance.itemPrefab) return;
            int scene = __instance.gameObject.scene.buildIndex;
            string anchor = scene == 1 ? "shop item (147)" :
                scene == 9 ? "shop item spawner (69)" : scene == 15 ? "shop item (80)" : null;
            if (anchor == null || __instance.name != anchor) return;
            var save = __instance.itemPrefab.GetComponent<SaveablePrefab>();
            if (!save || save.prefabIndex != 104) return;
            var parent = __instance.transform.parent;
            if (!parent || !FlareCatalog.Find(FlareStock.FirstBox)) return;
            Quaternion yaw = Quaternion.Euler(0, __instance.transform.eulerAngles.y, 0);
            const string display = "SignalFlares.Rack";
            if (!parent.Find(display))
            {
                var rack = new GameObject(display);
                UnityEngine.SceneManagement.SceneManager.MoveGameObjectToScene(rack, __instance.gameObject.scene);
                rack.transform.SetPositionAndRotation(__instance.transform.position, yaw);
                rack.transform.SetParent(parent, true);
                FlareArtwork.BuildRack(rack);
            }
            for (int color = 0; color < FlarePalette.Count; ++color)
            {
                string key = Name(color);
                if (parent.Find(key)) continue;
                var go = new GameObject(key);
                go.SetActive(false);
                UnityEngine.SceneManagement.SceneManager.MoveGameObjectToScene(go, __instance.gameObject.scene);
                // World metres, not local units: Gold Rock's scenery is scaled.
                var offset = new Vector3((color % 2 - .5f) * .28f, .34f, (color / 2 - .5f) * .20f);
                go.transform.SetPositionAndRotation(__instance.transform.position + yaw * offset, yaw);
                go.transform.SetParent(parent, true);
                go.AddComponent<MeshFilter>();
                go.AddComponent<MeshRenderer>().enabled = false;
                var shelf = go.AddComponent<ShopItemSpawner>();
                shelf.itemPrefab = FlareCatalog.Find(FlareStock.FirstBox + color);
                shelf.availableAtNight = __instance.availableAtNight;
                go.SetActive(true);
            }
        }

        private static string Name(int color) => "SignalFlares.Offer." + color;

        private static bool Buy(Shopkeeper __instance, ShipItem __0)
        {
            if (!(__0 is FlareSupply box)) return true;
            var owner = SignalFlaresPlugin.Instance;
            if (!owner || !owner.ItemsReady || box.sold || !FlareStock.IsBox(box.Prefab)) return false;
            var shelf = box.transform.parent ? box.transform.parent.GetComponent<ShopItemSpawner>() : null;
            int port = shelf ? Port(shelf.gameObject.scene.buildIndex) : -1;
            var area = GetArea(box);
            if (port < 0 || !area || area.GetShopkeeper() != __instance ||
                shelf.name != Name(box.Prefab - FlareStock.FirstBox) ||
                shelf.itemPrefab != FlareCatalog.Find(box.Prefab) || !area.itemsForSale.Contains(box))
                return false;

            if (!owner.NetworkGame) return true; // Solo retains native payment, notifications and save hooks.
            owner.BuyBox(box, shelf, area, port);
            return false; // no vanilla/EO/ShopSync debit or generic grant in multiplayer
        }

        private static bool Resell(ShipItem __0) => !(__0 is FlareSupply);
        private static bool Offer(ShipItem __0, bool __3) => !(__0 is FlareSupply) || !__3;

        private static void Quote(ShipItem __0, ref int __result)
        {
            if (__0 is FlareSupply && !__0.sold && SignalFlaresPlugin.Instance && SignalFlaresPlugin.Instance.NetworkGame)
                __result = FlareStock.Price;
        }

        private static void QuoteString(ShipItem __0, ref string __result)
        {
            if (__0 is FlareSupply && !__0.sold && SignalFlaresPlugin.Instance && SignalFlaresPlugin.Instance.NetworkGame)
                __result = PriceText(__0);
        }

        private static void RefreshPrice(BuyItemUI __instance)
        {
            if (__instance.activeItem is FlareSupply item && !item.sold && __instance.menu.activeInHierarchy &&
                SignalFlaresPlugin.Instance && SignalFlaresPlugin.Instance.NetworkGame)
            {
                string price = "Buy (" + PriceText(item) + ")";
                if (__instance.buttonText.text != price) __instance.buttonText.text = price;
            }
        }

        internal static string PriceText(ShipItem item)
        {
            int port = Port(item.transform.parent ? item.transform.parent.gameObject.scene.buildIndex : item.gameObject.scene.buildIndex);
            return FlareStock.Price + " " + PlayerGold.GetCurrencyName(port == 15 ? 2 : port == 9 ? 1 : 0);
        }

        internal static void Retire(FlareSupply box, ShopItemSpawner shelf, ShopArea area)
        {
            if (BuyItemUI.instance && ReferenceEquals(BuyItemUI.instance.activeItem, box)) BuyItemUI.instance.DeactivateUI();
            if (box && !box.sold)
            {
                if (box.held && box.held.GetHeldItem() == box) box.held.DropItem();
                if (area) area.itemsForSale.Remove(box);
                // The display was never a registered save/Co-op item.
                if (shelf && SpawnerItem.GetValue(shelf) as ShipItem == box)
                {
                    SpawnerItem.SetValue(shelf, null);
                    Available.SetValue(shelf, false);
                    Respawn.SetValue(shelf, 120f);
                }
                UnityEngine.Object.Destroy(box.gameObject);
            }
        }
    }
}
