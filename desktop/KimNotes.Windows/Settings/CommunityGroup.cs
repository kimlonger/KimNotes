using System;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using KimNotes.Windows.Presentation;

namespace KimNotes.Windows.Settings
{
    internal static class CommunityGroup
    {
        internal const string Number = "1135382915";

        internal static TextBlock CreateEntry(Window owner, TextBlock website, FrameworkElement introduction, FrameworkElement versionRow)
        {
            var popup = new Popup { Placement = PlacementMode.Custom, AllowsTransparency = true, StaysOpen = false };
            var link = FeatureWindow.Link(Number, () =>
            {
                if (popup.Child == null) popup.Child = CreateCard();
                popup.IsOpen = true;
            });
            link.SetResourceReference(TextElement.ForegroundProperty, DesktopCardTheme.SettingsAccent);
            AutomationProperties.SetName(link, "QQ群 " + Number);
            AutomationProperties.SetHelpText(link, "打开小羊工具箱群二维码");
            var entry = new TextBlock(link) { HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Center };
            popup.PlacementTarget = entry;
            popup.CustomPopupPlacementCallback = (card, target, offset) =>
            {
                // WPF supplies the measured target and popup in the same coordinate space.
                double scaleX = entry.ActualWidth > 0 ? target.Width / entry.ActualWidth : 1;
                double scaleY = entry.ActualHeight > 0 ? target.Height / entry.ActualHeight : 1;
                var siteEnd = website.TranslatePoint(new Point(website.ActualWidth, 0), entry);
                var introEnd = introduction.TranslatePoint(new Point(0, introduction.ActualHeight), entry);
                var versionStart = versionRow.TranslatePoint(new Point(), entry);
                var versionEnd = versionRow.TranslatePoint(new Point(versionRow.ActualWidth, versionRow.ActualHeight), entry);
                var versionBounds = new Rect(new Point(versionStart.X * scaleX, versionStart.Y * scaleY),
                    new Point(versionEnd.X * scaleX, versionEnd.Y * scaleY));
                double roomBelow = (owner.ActualHeight - entry.TranslatePoint(new Point(), owner).Y - 4) * scaleY;
                double gap = 8 * scaleX;
                double right = Math.Max(target.Width, siteEnd.X * scaleX) + gap;
                double top = Math.Max(introEnd.Y * scaleY + 6 * scaleY, Math.Min(0, roomBelow - card.Height));
                var choices = new[]
                {
                    new CustomPopupPlacement(new Point(right, top), PopupPrimaryAxis.Vertical),
                    new CustomPopupPlacement(new Point(versionBounds.Right + gap, top), PopupPrimaryAxis.Vertical),
                    new CustomPopupPlacement(new Point(0, versionBounds.Bottom + gap), PopupPrimaryAxis.Horizontal),
                    new CustomPopupPlacement(new Point(0, target.Height + gap), PopupPrimaryAxis.Horizontal),
                    new CustomPopupPlacement(new Point(-card.Width - gap, top), PopupPrimaryAxis.Vertical),
                    new CustomPopupPlacement(new Point(introEnd.X * scaleX - card.Width - gap, target.Height - card.Height), PopupPrimaryAxis.Vertical),
                    new CustomPopupPlacement(new Point(right, target.Height - card.Height), PopupPrimaryAxis.Vertical),
                    new CustomPopupPlacement(new Point(0, -card.Height - gap), PopupPrimaryAxis.Horizontal)
                };
                var anchor = entry.PointToScreen(new Point(entry.ActualWidth / 2, entry.ActualHeight / 2));
                var area = System.Windows.Forms.Screen.FromPoint(new System.Drawing.Point((int)anchor.X, (int)anchor.Y)).WorkingArea;
                var start = entry.PointFromScreen(new Point(area.Left, area.Top));
                var end = entry.PointFromScreen(new Point(area.Right, area.Bottom));
                var bounds = new Rect(new Point(start.X * scaleX, start.Y * scaleY), new Point(end.X * scaleX, end.Y * scaleY));
                var fitting = Array.FindAll(choices, choice => bounds.Contains(new Rect(choice.Point, card)));
                var clear = Array.FindAll(fitting, choice => !versionBounds.IntersectsWith(new Rect(choice.Point, card)));
                if (clear.Length > 0) return clear;
                return fitting.Length > 0 ? fitting : choices;
            };
            link.PreviewKeyDown += (sender, args) =>
            {
                if (args.Key != Key.Escape || !popup.IsOpen) return;
                args.Handled = true;
                popup.IsOpen = false;
            };
            void ClosePopup(object sender, EventArgs args) => popup.IsOpen = false;
            entry.Loaded += (sender, args) =>
            {
                owner.LocationChanged += ClosePopup;
                owner.SizeChanged += ClosePopup;
                owner.Deactivated += ClosePopup;
                owner.Closed += ClosePopup;
            };
            entry.Unloaded += (sender, args) =>
            {
                owner.LocationChanged -= ClosePopup;
                owner.SizeChanged -= ClosePopup;
                owner.Deactivated -= ClosePopup;
                owner.Closed -= ClosePopup;
                popup.IsOpen = false;
            };
            popup.Closed += (sender, args) =>
            {
                popup.Child = null;
                MemoryReclaimer.ImagesReleased(380L * 380);
                MemoryReclaimer.SurfacesReleased();
            };
            return entry;

        }

        private static Border CreateCard()
        {
            var image = new BitmapImage();
            image.BeginInit();
            image.CreateOptions = BitmapCreateOptions.IgnoreImageCache;
            image.DecodePixelWidth = 380;
            image.UriSource = new Uri("pack://application:,,,/KimNotes.WpfPreview;component/Resources/CommunityGroupQr.jpg");
            image.CacheOption = BitmapCacheOption.OnLoad;
            image.EndInit();
            image.Freeze();
            var qr = new Image { Width = 190, Height = 190, Source = image };
            AutomationProperties.SetName(qr, "小羊工具箱 QQ 群二维码");
            RenderOptions.SetBitmapScalingMode(qr, BitmapScalingMode.HighQuality);
            var card = new Border { CornerRadius = new CornerRadius(8), BorderThickness = new Thickness(1),
                Padding = new Thickness(4), Child = qr };
            DesktopCardTheme.UseOn(card);
            card.SetResourceReference(Border.BackgroundProperty, DesktopCardTheme.SettingsPopup);
            card.SetResourceReference(Border.BorderBrushProperty, DesktopCardTheme.SettingsLine);
            return card;
        }
    }
}
