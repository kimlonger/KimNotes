using System;
using System.IO;
using System.Windows;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Threading;
using KimNotes.utils;
using KimNotes.Windows.Presentation;

namespace KimNotes.Windows.Notes
{
    internal partial class NoteWindow
    {
        private Popup morePopup;
        private bool IsMoreOpen => morePopup?.IsOpen == true;
        internal void ApplyCardTheme() => DesktopCardTheme.Apply(themeId);

        private void ConnectMorePanel()
        {
            Activated += (sender, args) => ApplyCardTheme();
            PreviewMouseDown += (sender, args) =>
            {
                if (IsMoreOpen && !MoreButton.IsMouseOver && !morePopup.Child.IsMouseOver) HideMorePanel();
            };
            PreviewKeyDown += CloseMoreOnEscape;
            Deactivated += (sender, args) => HideMorePanel();
            IsVisibleChanged += (sender, args) => { if (!IsVisible) HideMorePanel(); };
            LocationChanged += (sender, args) => HideMorePanel();
            SizeChanged += (sender, args) => HideMorePanel();
            Closed += (sender, args) => HideMorePanel();
        }

        private void MoreClick(object sender, RoutedEventArgs e)
        {
            if (workspace == null) return;
            if (IsMoreOpen) { HideMorePanel(); return; }

            CloseToolsPopup();
            var popup = GetMorePopup();
            var panel = (NoteQuickPanel)popup.Child;
            panel.ApplyTheme(themeId);
            UpdateMorePanelOpacity(panel);
            SetPopupButtonSelected(MoreButton, true);
            popup.IsOpen = true;
            if (MoreButton.IsKeyboardFocused && !MoreButton.IsMouseOver)
                Dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(() => { if (IsMoreOpen) panel.FocusCurrentSwatch(); }));
        }

        private Popup GetMorePopup()
        {
            if (morePopup != null) return morePopup;
            var panel = new NoteQuickPanel(SelectTheme,
                PreviewOpacity, CommitOpacity, ResetOpacity,
                () => RunMoreAction(workspace.ShowCatalog),
                () => RunMoreAction(workspace.ShowSettings));
            panel.PreviewKeyDown += CloseMoreOnEscape;
            morePopup = new Popup
            {
                Child = panel, PlacementTarget = TitleChrome, Placement = PlacementMode.Custom,
                AllowsTransparency = true, StaysOpen = true, PopupAnimation = PopupAnimation.Fade,
                CustomPopupPlacementCallback = PlaceMorePanel
            };
            morePopup.Closed += (sender, args) => MemoryReclaimer.SurfacesReleased();
            return morePopup;
        }

        private static CustomPopupPlacement[] PlaceMorePanel(Size panel, Size title, Point offset)
        {
            const double inset = 7;
            const double gap = 4;
            double x = title.Width - panel.Width - inset + offset.X;
            return new[]
            {
                new CustomPopupPlacement(new Point(x, title.Height + gap + offset.Y), PopupPrimaryAxis.Horizontal),
                new CustomPopupPlacement(new Point(x, -panel.Height - gap + offset.Y), PopupPrimaryAxis.Horizontal)
            };
        }

        private void CloseMoreOnEscape(object sender, KeyEventArgs args)
        {
            if (!IsMoreOpen || args.Key != Key.Escape) return;
            args.Handled = true;
            HideMorePanel();
            MoreButton.Focus();
        }

        private void RefreshMorePanel()
        {
            if (IsMoreOpen && morePopup.Child is NoteQuickPanel panel)
            {
                panel.ApplyTheme(themeId);
                UpdateMorePanelOpacity(panel);
            }
        }

        private void UpdateMorePanelOpacity(NoteQuickPanel panel)
        {
            int fallback = InitConfig.NoteBackgroundOpacity;
            // The global setting may have caught up with a still-independent note.
            panel.UpdateOpacity(independentOpacity ?? fallback, fallback, HasIndependentOpacity);
        }

        private void HideMorePanel()
        {
            if (!IsMoreOpen) return;
            PersistOpacityMetadata();
            morePopup.IsOpen = false;
            SetPopupButtonSelected(MoreButton, false);
        }

        private void PreviewOpacity(int value)
        {
            int clamped = InitConfig.ClampNoteBackgroundOpacity(value);
            int? next = clamped == InitConfig.NoteBackgroundOpacity ? (int?)null : clamped;
            if (next == independentOpacity) return;
            independentOpacity = next;
            opacityPendingSave = true;
            ApplyBackgroundOpacity();
        }

        private void CommitOpacity(int value)
        {
            PreviewOpacity(value);
            PersistOpacityMetadata();
        }

        private void ResetOpacity() => CommitOpacity(InitConfig.NoteBackgroundOpacity);

        private void PersistOpacityMetadata()
        {
            if (!opacityPendingSave || workspace == null || path == null || discarding || Storage.Incognito) return;
            try
            {
                SaveWindowMetadata();
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                if (!retryOpacityAfterUtc.HasValue) Program.LogError(error);
                retryOpacityAfterUtc = DateTime.UtcNow.AddSeconds(retryOpacityAfterUtc.HasValue ? 30 : 5);
                if (!dirty) SetSaveStatus("透明度未保存");
                ScheduleSave();
                return;
            }
            Storage.NotifyNotesChanged();
        }

        private void RunMoreAction(Action action)
        {
            HideMorePanel();
            ApplyCardTheme();
            action();
        }

        private void SelectTheme(int id)
        {
            int defaultId = NoteThemeBrushes.DisplayThemeId(id);
            if (NoteTheme.Current().Id != defaultId)
            {
                try { NoteTheme.Save(defaultId); }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException) { Program.LogError(error); }
            }
            if (id == themeId) return;
            independentTheme = true;
            ApplyNoteTheme(id);
            ApplyCardTheme();
            MarkEdited();
        }
    }
}
