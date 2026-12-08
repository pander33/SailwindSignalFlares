namespace SailwindSignalFlares.Core
{
    public readonly struct FlareRgb
    {
        public readonly float R;
        public readonly float G;
        public readonly float B;

        public FlareRgb(float r, float g, float b)
        {
            R = r;
            G = g;
            B = b;
        }
    }

    public enum FlareColor : byte
    {
        DistressRed = 0,
        RendezvousGreen = 1,
        IlluminationWhite = 2,
        WarningAmber = 3,
    }

    public static class FlarePalette
    {
        public const int Count = 4;

        public static bool IsValid(byte raw)
        {
            return raw <= (byte)FlareColor.WarningAmber;
        }

        public static FlareColor Sanitize(FlareColor color)
        {
            return IsValid((byte)color) ? color : FlareColor.DistressRed;
        }

        public static FlareColor CycleNext(FlareColor current)
        {
            byte raw = (byte)current;
            if (!IsValid(raw))
                return FlareColor.DistressRed;
            return (FlareColor)((raw + 1) % Count);
        }

        public static string DisplayName(FlareColor color)
        {
            switch (color)
            {
                case FlareColor.DistressRed: return "Distress Red";
                case FlareColor.RendezvousGreen: return "Rendezvous Green";
                case FlareColor.IlluminationWhite: return "Illumination White";
                case FlareColor.WarningAmber: return "Warning Amber";
                default: return "Distress Red";
            }
        }

        public static FlareRgb PrimaryRgb(FlareColor color)
        {
            switch (color)
            {
                case FlareColor.DistressRed: return new FlareRgb(1.00f, 0.18f, 0.12f);
                case FlareColor.RendezvousGreen: return new FlareRgb(0.16f, 1.00f, 0.36f);
                case FlareColor.IlluminationWhite: return new FlareRgb(1.00f, 0.96f, 0.86f);
                case FlareColor.WarningAmber: return new FlareRgb(1.00f, 0.64f, 0.10f);
                default: return new FlareRgb(1.00f, 0.18f, 0.12f);
            }
        }

        public static FlareRgb HotCoreRgb(FlareColor color)
        {
            switch (color)
            {
                case FlareColor.DistressRed: return new FlareRgb(1.00f, 0.72f, 0.62f);
                case FlareColor.RendezvousGreen: return new FlareRgb(0.72f, 1.00f, 0.80f);
                case FlareColor.IlluminationWhite: return new FlareRgb(1.00f, 1.00f, 0.98f);
                case FlareColor.WarningAmber: return new FlareRgb(1.00f, 0.90f, 0.60f);
                default: return new FlareRgb(1.00f, 0.72f, 0.62f);
            }
        }

        public static float LightRangeMultiplier(FlareColor color)
        {
            switch (color)
            {
                case FlareColor.DistressRed: return 1.00f;
                case FlareColor.RendezvousGreen: return 1.00f;
                case FlareColor.IlluminationWhite: return 1.35f;
                case FlareColor.WarningAmber: return 1.05f;
                default: return 1.00f;
            }
        }
    }
}
