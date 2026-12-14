using System;
using System.Drawing;
using System.Runtime.InteropServices;

namespace MiniMonitor
{
    // WinForms Opacity would also fade the readings. Send the premultiplied
    // pixels to the compositor so only the background takes the chosen opacity.
    internal static class LayeredPanel
    {
        [StructLayout(LayoutKind.Sequential)]
        private struct Blend
        {
            internal byte Operation, Flags, Alpha, AlphaFormat;
        }

        [DllImport("user32.dll")]
        private static extern bool UpdateLayeredWindow(IntPtr window, IntPtr screen, IntPtr position,
            ref Size size, IntPtr source, ref Point origin, uint key, ref Blend blend, uint flags);
        [DllImport("gdi32.dll")]
        private static extern IntPtr CreateCompatibleDC(IntPtr dc);
        [DllImport("gdi32.dll")]
        private static extern IntPtr SelectObject(IntPtr dc, IntPtr obj);
        [DllImport("gdi32.dll")]
        private static extern bool DeleteObject(IntPtr obj);
        [DllImport("gdi32.dll")]
        private static extern bool DeleteDC(IntPtr dc);

        internal static bool Present(IntPtr window, Bitmap bitmap)
        {
            IntPtr dc = CreateCompatibleDC(IntPtr.Zero);
            if (dc == IntPtr.Zero) return false;
            IntPtr pixels = IntPtr.Zero, previous = IntPtr.Zero;
            try
            {
                pixels = bitmap.GetHbitmap(Color.FromArgb(0));
                previous = SelectObject(dc, pixels);
                if (previous == IntPtr.Zero) return false;
                var origin = Point.Empty;
                var size = bitmap.Size;
                var blend = new Blend { Alpha = 255, AlphaFormat = 1 };
                const uint useAlpha = 2;
                return UpdateLayeredWindow(window, IntPtr.Zero, IntPtr.Zero, ref size,
                    dc, ref origin, 0, ref blend, useAlpha);
            }
            finally
            {
                if (previous != IntPtr.Zero) SelectObject(dc, previous);
                if (pixels != IntPtr.Zero) DeleteObject(pixels);
                DeleteDC(dc);
            }
        }
    }
}
