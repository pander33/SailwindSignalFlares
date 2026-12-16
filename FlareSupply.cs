using System;
using SailwindSignalFlares.Core;
using UnityEngine;

namespace SailwindSignalFlares
{
    public sealed class FlareSupply : ShipItem
    {
        private int _drawn = -1;
        private MeshFilter _mesh;
        private void LateUpdate()
        {
            if (!FlareStock.IsBox(Prefab) || _drawn == (int)amount) return;
            _drawn = (int)amount;
            if (!_mesh) _mesh = GetComponent<MeshFilter>();
            if (_mesh) FlareArtwork.SetCount(_mesh, _drawn);
            UpdateLookText();
        }

        public int Prefab => saveable ? saveable.prefabIndex : GetComponent<SaveablePrefab>().prefabIndex;
        public GoPointer Buyer => held != null ? held : pointedAtBy;

        public override void OnLoad()
        {
            base.OnLoad();
            UpdateLookText();
        }

        public override void UpdateLookText()
        {
            if (!sold) { base.UpdateLookText(); return; }
            if (FlareStock.IsBox(Prefab))
            {
                lookText = name + " (" + (int)amount + "/" + FlareStock.Capacity + ")";
                if (amount > 0) lookText += held ? "\nSet down to open" : "\nActivate: Take one";
            }
            else lookText = name + (held ? "\nActivate: Signal" : "");
        }

        // GoPointer calls both overloads every time. Never use a newly purchased item on that same click.
        public override void OnAltActivate() { }
        public override void OnAltActivate(GoPointer pointer)
        {
            var owner = SignalFlaresPlugin.Instance;
            if (!owner || !pointer) return;
            if (!sold)
            {
                if (FlareShops.HasShop(this)) base.OnAltActivate();
                return;
            }
            if (FlareStock.IsBox(Prefab)) owner.TakeOne(this, pointer);
            else if (pointer.GetHeldItem() == this) owner.TryFireLocalFlare(this);
        }
    }

    internal static class FlareCatalog
    {
        private static GameObject[] _items;
        private static Transform _root;
        internal static GameObject Find(int id) =>
            _items == null || (!FlareStock.IsBox(id) && !FlareStock.IsSingle(id)) ? null : _items[id - FlareStock.FirstBox];

        internal static void Register(PrefabsDirectory directory)
        {
            if (!directory || directory.directory == null) return;
            int end = FlareStock.FirstSingle + FlarePalette.Count;
            for (int i = FlareStock.FirstBox; i < end && i < directory.directory.Length; i++)
            {
                var old = directory.directory[i];
                if (old && old != Find(i))
                    throw new InvalidOperationException("Another item occupies Signal Flares prefab ID " + i);
            }
            if (!_root)
            {
                // Inactive parent suppresses Awake on templates; clones are active when instantiated elsewhere.
                var root = new GameObject("Signal Flares / templates");
                root.SetActive(false);
                UnityEngine.Object.DontDestroyOnLoad(root);
                root.hideFlags = HideFlags.HideAndDontSave;
                var all = new GameObject[end - FlareStock.FirstBox];
                try
                {
                    for (int i = FlareStock.FirstBox; i < end; i++)
                        all[i - FlareStock.FirstBox] = Build(root.transform, i);
                }
                catch { UnityEngine.Object.Destroy(root); throw; }
                _items = all;
                _root = root.transform;
            }
            if (directory.directory.Length < end) Array.Resize(ref directory.directory, end);
            if (directory.shipItems == null || directory.shipItems.Length < end) Array.Resize(ref directory.shipItems, end);
            for (int i = FlareStock.FirstBox; i < end; i++)
            {
                directory.directory[i] = Find(i);
                directory.shipItems[i] = Find(i).GetComponent<ShipItem>();
            }
            if (SignalFlaresPlugin.Instance) SignalFlaresPlugin.Instance.BindStock(_items);
        }

        private static GameObject Build(Transform parent, int id)
        {
            var color = FlareStock.ColorOf(id);
            bool box = FlareStock.IsBox(id);
            string label = FlarePalette.DisplayName(color) + (box ? " Signal Box" : " Signal Flare");
            var go = new GameObject(label);
            go.transform.SetParent(parent, false);
            var size = box ? new Vector3(.26f, .14f, .18f) : new Vector3(.055f, .20f, .055f);
            FlareArtwork.Build(go, size, color, box);
            go.AddComponent<BoxCollider>().size = size;
            var rb = go.AddComponent<Rigidbody>();
            rb.isKinematic = true;
            var item = go.AddComponent<FlareSupply>();
            var save = go.AddComponent<SaveablePrefab>();
            save.prefabIndex = id;
            item.name = label;
            item.description = box ? "Eight single-use signals. Set the box down and activate to take one." :
                "Hold and activate to send a signal.";
            item.category = TransactionCategory.toolsAndSupplies;
            item.amount = box ? FlareStock.Capacity : 1;
            item.health = 1;
            item.mass = box ? 1.4f : .12f;
            item.value = box ? FlareStock.Price : 0;
            item.sold = !box;
            item.holdDistance = .7f;
            item.inventoryScale = box ? .45f : .75f;
            return go;
        }
    }
}
