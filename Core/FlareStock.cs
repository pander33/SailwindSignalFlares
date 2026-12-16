using System;
using System.Globalization;

namespace SailwindSignalFlares.Core
{
    // Persistent prefab IDs, not generated from load order. Never renumber existing saves.
    public static class FlareStock
    {
        public const int FirstBox = 24560;
        public const int FirstSingle = FirstBox + FlarePalette.Count;
        public const int Capacity = 8;
        public const int Price = 80;
        public const uint Fingerprint = 0x53460208u;
        public const byte Buy = 1, Take = 2, Use = 3;

        public static bool IsBox(int id) => id >= FirstBox && id < FirstSingle;
        public static bool IsSingle(int id) => id >= FirstSingle && id < FirstSingle + FlarePalette.Count;
        public static FlareColor ColorOf(int id)
        {
            if (!IsBox(id) && !IsSingle(id)) throw new ArgumentOutOfRangeException(nameof(id));
            return (FlareColor)(id - (IsBox(id) ? FirstBox : FirstSingle));
        }

        public static bool TryTake(int id, float amount, bool sold, bool emptyHand, out int remaining, out int single)
        {
            remaining = single = 0;
            if (!IsBox(id) || !sold || !emptyHand || !(amount >= 1 && amount <= Capacity) || amount != (int)amount)
                return false;
            remaining = (int)amount - 1;
            single = FirstSingle + (int)ColorOf(id);
            return true;
        }

        public static bool CanUse(int id, float amount, bool sold, bool held) =>
            IsSingle(id) && amount == 1 && sold && held;

        public static string OfferKey(int port, int box, float x, float y, float z)
        {
            if ((port != 0 && port != 9 && port != 15) || !IsBox(box) ||
                !(Math.Abs(x) <= 1e7f && Math.Abs(y) <= 1e7f && Math.Abs(z) <= 1e7f))
                return null;
            return string.Format(CultureInfo.InvariantCulture, "{0}:{1}:{2:R}:{3:R}:{4:R}",
                port, box - FirstBox, x, y, z);
        }
    }

    // Reject a repeated callback, including one for an operation from an old session.
    public sealed class FlareOperationGate
    {
        public string Pending { get; private set; }

        public bool Begin(out string request)
        {
            request = null;
            if (Pending != null) return false;
            Pending = request = Guid.NewGuid().ToString("N");
            return true;
        }

        public bool Complete(string request)
        {
            if (request == null || request != Pending) return false;
            Reset();
            return true;
        }

        public void Reset() => Pending = null;
    }
}
