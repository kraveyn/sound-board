using System;
using System.Drawing;

namespace SoundBoard
{
    /// <summary>
    /// Where the widget sits on screen. Its bar is its own title: the widget opens from the bar's spot and folds back
    /// into it. Kept apart from the window so the tests can check it.
    /// </summary>
    internal static class Placement
    {
        /// <summary>
        /// The open widget, with its title (its top-left corner) at the bar's spot, moved only as far as it must to be
        /// whole on screen: left when it would cross the right edge, right for the left edge, up for the bottom, down
        /// for the top. Taller than the screen, it gets as tall as the screen.
        /// </summary>
        public static Rectangle Fit(Point title, Size widget, Rectangle work)
        {
            int w = Math.Min(widget.Width, work.Width), h = Math.Min(widget.Height, work.Height);
            int x = Math.Max(work.Left, Math.Min(title.X, work.Right - w));
            int y = Math.Max(work.Top, Math.Min(title.Y, work.Bottom - h));
            return new Rectangle(x, y, w, h);
        }

        /// <summary>The bar's spot, moved only as far as it must for the whole bar to be on screen.</summary>
        public static Point KeepOn(Point at, Size bar, Rectangle work)
        {
            return Fit(at, bar, work).Location;
        }
    }
}
