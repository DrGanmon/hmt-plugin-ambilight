using System;

namespace HyperTizen
{
    public static class VideoFrameMath
    {
        public static bool ValidGeometry(int w, int h, int yp, int cp, int yCapacity, int cCapacity)
        {
            return w >= 2 && w <= 960 && h >= 2 && h <= 540 && w % 2 == 0 && h % 2 == 0
                && yp >= w && cp >= w && (long)yp * h <= yCapacity && (long)cp * (h / 2) <= cCapacity;
        }

        // NV12, studio range BT.709. HDR transfer/gamut calibration is not inferred here.
        public static Color Rgb(byte y, byte u, byte v)
        {
            int luma = Math.Max(0, y - 16), cb = u - 128, cr = v - 128;
            return new Color {
                R = Clamp((298 * luma + 459 * cr + 128) >> 8),
                G = Clamp((298 * luma - 55 * cb - 136 * cr + 128) >> 8),
                B = Clamp((298 * luma + 541 * cb + 128) >> 8)
            };
        }
        private static int Clamp(int v) { return Math.Max(0, Math.Min(255, v)); }
    }
}
