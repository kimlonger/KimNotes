using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using KimNotes.Windows.Notes;

namespace KimNotes.Windows.Presentation
{
    internal class WindowFrame : Border
    {
        internal const double NoteRadius = 11;
        internal bool UsesNoteFrame { get; private set; }
        internal NoteShadow Shadow { get; private set; }
        private Pen cachedPen;
        private Brush cachedPenBrush;
        private double cachedPenThickness;
        private double surfaceOpacity = 1;

        internal double SurfaceOpacity
        {
            get => surfaceOpacity;
            set
            {
                double clamped = Math.Max(0, Math.Min(1, value));
                if (Math.Abs(surfaceOpacity - clamped) < 0.0001) return;
                surfaceOpacity = clamped;
                InvalidateVisual();
            }
        }

        public WindowFrame()
        {
            BorderThickness = new Thickness(1);
            SetResourceReference(BorderBrushProperty, DesktopCardTheme.WindowEdge);
        }

        internal static WindowFrame NoteOutline()
        {
            var outline = new WindowFrame { CornerRadius = new CornerRadius(NoteRadius), IsHitTestVisible = false };
            outline.SetResourceReference(BorderBrushProperty, DesktopCardTheme.NoteEdge);
            return outline;
        }

        internal void AttachChrome(Window window, bool useNoteFrame)
        {
            UsesNoteFrame = useNoteFrame;
            if (useNoteFrame)
            {
                // BorderThickness also insets the entire child tree. Let the header, sidebar
                // and modal scrim reach the perimeter, then draw one stroke above them.
                var layout = Child;
                Child = null;
                BorderThickness = new Thickness(0);
                Child = new Grid { Children = { layout, NoteOutline() } };
                AttachNoteChrome(window);
            }
            else new NoteWindowChrome(window);
        }

        internal void AttachNoteChrome(Window window, Func<bool> allowVerticalResize = null, Action<bool> onResizing = null)
        {
            Shadow = new NoteShadow(window, this);
            new NoteWindowChrome(window, active =>
            {
                Shadow.SetResizing(active);
                onResizing?.Invoke(active);
            }, allowVerticalResize);
        }

        protected override void OnRender(DrawingContext drawing)
        {
            var bounds = new Rect(RenderSize);
            double radius = Math.Min(CornerRadius.TopLeft, Math.Min(bounds.Width, bounds.Height) / 2);
            bool translucent = surfaceOpacity < 0.9999;
            if (translucent) drawing.PushOpacity(surfaceOpacity);
            // Carry the fill through the edge so the outline always blends with the card.
            drawing.DrawRoundedRectangle(Background, null, bounds, radius, radius);
            if (translucent) drawing.Pop();

            double thickness = BorderThickness.Left;
            if (BorderBrush == null || thickness <= 0 || bounds.Width <= thickness || bounds.Height <= thickness) return;
            double inset = thickness / 2;
            bounds.Inflate(-inset, -inset);
            radius = Math.Max(0, radius - inset);
            if (cachedPen == null || !ReferenceEquals(cachedPenBrush, BorderBrush) || cachedPenThickness != thickness)
            {
                cachedPenBrush = BorderBrush;
                cachedPenThickness = thickness;
                cachedPen = new Pen(BorderBrush, thickness);
                if (BorderBrush.IsFrozen) cachedPen.Freeze();
            }
            if (translucent) drawing.PushOpacity(0.45 + 0.55 * surfaceOpacity);
            drawing.DrawRoundedRectangle(null, cachedPen, bounds, radius, radius);
            if (translucent) drawing.Pop();
        }
    }
}
