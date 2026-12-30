using System;
using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using KimNotes.utils;
using KimNotes.Windows.Presentation;

namespace KimNotes.Windows.Settings
{
    internal sealed class StartupLoginNotice : CardWindow, ISoftwareSurfaceWindow
    {
        private const string PresentedKey = "startupLoginPromptPresented";
        private static bool IsAvailable => DesktopEndpoints.ApiBase != null && !Storage.Incognito;

        internal static bool ShouldShow(CloudSync cloud) =>
            cloud != null && IsAvailable &&
            (cloud.Session == null || cloud.NeedsLogin);

        internal static bool ShouldShowOnFirstLaunch(CloudSync cloud) =>
            ShouldShow(cloud) &&
            !string.Equals(InitConfig.GetConfigValue(PresentedKey), bool.TrueString, StringComparison.OrdinalIgnoreCase);

        internal StartupLoginNotice(Action signIn) : base("登录小羊便签")
        {
            MinWidth = 0;
            MinHeight = 0;
            Width = 304;
            Height = double.NaN;
            SizeToContent = SizeToContent.Height;
            ResizeMode = ResizeMode.NoResize;
            ShowInTaskbar = false;

            var layout = new StackPanel { Margin = new Thickness(13, 11, 13, 13) };
            var message = FeatureWindow.Text("登录后可同步便签、图片和待办。", FeatureWindow.Muted);
            message.FontSize = 13.5;
            message.TextWrapping = TextWrapping.Wrap;
            AutomationProperties.SetLiveSetting(message, AutomationLiveSetting.Polite);
            layout.Children.Add(message);

            var actions = new UniformGrid { Columns = 2, Margin = new Thickness(0, 11, 0, 0) };
            var later = FeatureWindow.Button("稍后", Close);
            later.Margin = new Thickness(0, 0, 4, 0);
            actions.Children.Add(later);
            var login = FeatureWindow.Button("登录", () =>
            {
                Close();
                signIn();
            }, primary: true);
            login.Margin = new Thickness(4, 0, 0, 0);
            actions.Children.Add(login);
            layout.Children.Add(actions);
            Body.Children.Add(layout);

            ContentRendered += RememberPresentation;
        }

        private void RememberPresentation(object sender, EventArgs args)
        {
            ContentRendered -= RememberPresentation;
            try { InitConfig.SetConfigValue(PresentedKey, bool.TrueString); }
            catch (Exception error) when (error is IOException || error is UnauthorizedAccessException)
            {
                Program.LogError(error);
            }
        }
    }
}
