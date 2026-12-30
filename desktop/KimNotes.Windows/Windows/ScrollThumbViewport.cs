using System;
using System.Globalization;
using System.Windows.Data;

namespace KimNotes.Windows.Presentation
{
    public sealed class ScrollThumbViewport : IMultiValueConverter
    {
        public object Convert(object[] values, Type targetType, object parameter, CultureInfo culture)
        {
            if (!(values[0] is double viewport) || !(values[1] is double maximum) ||
                !(values[2] is double minimum) || !(values[3] is double height) || height <= 0)
                return 0d;

            double range = maximum - minimum;
            if (range <= 0) return viewport;

            // Bound the actual Track thumb, not just its paint, so dragging
            // still covers the full range when only one row overflows.
            double natural = height * viewport / (range + viewport);
            double grip = Math.Min(height / 3, Math.Max(36, Math.Min(60, natural)));
            return range * grip / (height - grip);
        }

        public object[] ConvertBack(object value, Type[] targetTypes, object parameter, CultureInfo culture) =>
            throw new NotSupportedException();
    }
}
