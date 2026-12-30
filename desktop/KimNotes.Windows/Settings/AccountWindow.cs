using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using KimNotes.utils;
using KimNotes.Windows.Presentation;
using static KimNotes.Windows.Settings.FeatureWindow;
using Forms = System.Windows.Forms;

namespace KimNotes.Windows.Settings
{
    internal sealed class AccountWindow : FeatureWindow
    {
        internal AccountPanel Panel { get; }

        internal AccountWindow(CloudSync sync) : this(sync, null) { }

        internal AccountWindow(CloudSync sync, Func<Dictionary<string, string>, string> applySettings) : base("账号", 336, 444)
        {
            MinHeight = Height;
            Panel = new AccountPanel(sync, this, embedded: false, applySettings: applySettings);
            Body.Content = Panel;
        }
    }

    internal sealed partial class AccountPanel : ContentControl
    {
        private readonly Window owner;
        private readonly bool embedded;
        private readonly CloudSync sync;
        private readonly Func<Dictionary<string, string>, string> applySettings;
        private readonly CloudApi api = new CloudApi();
        private readonly CancellationTokenSource lifetime = new CancellationTokenSource();
        private readonly TextBox email = new TextBox { MaxLength = 254 };
        private readonly PasswordBox password = new PasswordBox { MaxLength = 128 };
        private readonly TextBox visiblePassword = new TextBox { MaxLength = 128, Visibility = Visibility.Collapsed };
        private readonly StackPanel fields = new StackPanel();
        private readonly TextBlock accountName = Text("");
        private readonly TextBlock accountInfo = Text("", Muted);
        private readonly TextBlock status = Text("", Muted);
        private readonly TextBlock lastSync = Text("", Muted);
        private readonly TextBlock syncLabel = Text("同步状态：");
        private readonly TextBlock syncTimeLabel = Text("同步时间：");
        private readonly Border statusSurface = new Border();
        private readonly Image avatar = new Image { Stretch = Stretch.UniformToFill };
        private readonly TitleLogo fallback = new TitleLogo { Width = 30, Height = 30 };
        private readonly Button login, synchronize, signOut, profile, register;
        private bool working, closed, reveal, openingProfile;
        private CancellationTokenSource registrationRequest;
        private byte[] avatarBytes;
        private CancellationToken credentialScope;

        internal AccountPanel(CloudSync sync, Window owner, bool embedded, Func<Dictionary<string, string>, string> applySettings = null)
        {
            this.owner = owner ?? throw new ArgumentNullException(nameof(owner));
            this.embedded = embedded;
            this.sync = sync ?? throw new ArgumentNullException(nameof(sync));
            this.applySettings = applySettings;
            Focusable = false;
            HorizontalContentAlignment = HorizontalAlignment.Stretch;
            VerticalContentAlignment = VerticalAlignment.Stretch;
            if (embedded) VerticalAlignment = VerticalAlignment.Center;
            credentialScope = sync.AccountLifetimeToken;
            profile = IconAction("编辑资料", ProfilePencil, async () => await EditProfile());
            login = Button("登录", async () => await Login(), true);
            synchronize = Button("立即同步", async () => await Run(() => sync.SyncNow(true)), true);
            signOut = Button("退出账号", async () =>
            {
                var account = sync.AccountLifetimeToken;
                if (DesktopDialog.Confirm(owner, "退出账号", "退出后会暂停同步，已保存的内容仍留在本机。", "退出账号", destructive: true) &&
                    !closed && !account.IsCancellationRequested) await Run(sync.SignOut);
            });
            register = Button("注册账号", async () =>
            {
                if (registrationRequest != null)
                {
                    register.IsEnabled = false;
                    registrationRequest.Cancel();
                    return;
                }
                await Register(OpenWebsite);
            });
            Content = BuildCard();
            if (embedded)
            {
                fields.KeyDown += OnCredentialKeyDown;
                rememberPassword.SetResourceReference(StyleProperty, "Settings.CheckBox");
                rememberPassword.MinHeight = 24;
                rememberPassword.Padding = new Thickness(0);
                rememberPassword.HorizontalAlignment = HorizontalAlignment.Left;
            }

            sync.Changed += OnCloudChanged;
            owner.Closed += OnOwnerClosed;
            owner.Deactivated += OnOwnerDeactivated;
            IsVisibleChanged += (sender, args) => { if (!IsVisible) CloseRememberedLoginMenu(); };
            if (!embedded) Loaded += (sender, args) => { if (fields.Visibility == Visibility.Visible) email.Focus(); };
            Refresh();
        }

        private async void OnCredentialKeyDown(object sender, KeyEventArgs args)
        {
            if (args.Key != Key.Enter || !login.IsEnabled ||
                !(email.IsKeyboardFocused || password.IsKeyboardFocused || visiblePassword.IsKeyboardFocused)) return;
            args.Handled = true;
            await Login();
        }

        private void OnOwnerDeactivated(object sender, EventArgs args) => CloseRememberedLoginMenu();

        private void OnOwnerClosed(object sender, EventArgs args)
        {
            closed = true;
            CloseRememberedLoginMenu();
            DetachRememberedLoginMenu();
            avatar.Source = null;
            avatarBytes = null;
            sync.Changed -= OnCloudChanged;
            owner.Closed -= OnOwnerClosed;
            owner.Deactivated -= OnOwnerDeactivated;
            owner.PreviewMouseDown -= OnOwnerMouseDown;
            lifetime.Cancel();
            api.Dispose();
            lifetime.Dispose();
        }

        private void Refresh()
        {
            var activeScope = sync.AccountLifetimeToken;
            if (credentialScope != activeScope)
            {
                credentialScope = activeScope;
                ResetRememberedLogin();
                email.Clear();
                password.Clear();
                visiblePassword.Clear();
                if (reveal) SetPasswordVisibility(false, focus: false);
            }
            var session = sync.Session;
            bool signedIn = session != null && !sync.NeedsLogin;
            bool incognito = Storage.Incognito;
            if (incognito) ResetRememberedLogin();
            bool awaitingRegistration = registrationRequest != null;
            profile.Visibility = signedIn ? Visibility.Visible : Visibility.Collapsed;
            profile.IsEnabled = signedIn && !incognito && !working && !openingProfile;
            fields.Visibility = signedIn ? Visibility.Collapsed : Visibility.Visible;
            login.Visibility = signedIn ? Visibility.Collapsed : Visibility.Visible;
            signOut.Visibility = session == null ? Visibility.Collapsed : Visibility.Visible;
            synchronize.Visibility = signedIn ? Visibility.Visible : Visibility.Collapsed;
            syncLabel.Visibility = signedIn ? Visibility.Visible : Visibility.Collapsed;
            register.Visibility = signedIn ? Visibility.Collapsed : Visibility.Visible;
            SetAccountLayout(signedIn, session != null);
            login.IsEnabled = !working && !incognito && !awaitingRegistration;
            fields.IsEnabled = login.IsEnabled;
            if (signedIn || !fields.IsEnabled) CloseRememberedLoginMenu();
            register.Content = awaitingRegistration ? "取消自动登录" : "注册账号";
            register.IsEnabled = !working && !incognito && registrationRequest?.IsCancellationRequested != true;
            synchronize.IsEnabled = !working && !incognito && !sync.Busy;
            signOut.IsEnabled = !working;
            login.IsDefault = !embedded && !signedIn && login.IsEnabled;
            synchronize.IsDefault = !embedded && signedIn && !incognito;
            login.Content = working ? "登录中…" : "登录";
            synchronize.Content = sync.Busy ? "同步中…" : "立即同步";
            accountName.Text = signedIn ? string.IsNullOrWhiteSpace(session.Nickname) ? "小羊用户" : session.Nickname : "登录小羊便签";
            accountInfo.Text = signedIn ? session.Email : "";
            accountInfo.Visibility = signedIn ? Visibility.Visible : Visibility.Collapsed;
            if (!embedded)
            {
                var bytes = signedIn ? sync.AvatarImage : null;
                if (!ReferenceEquals(avatarBytes, bytes))
                {
                    avatarBytes = bytes;
                    avatar.Source = Avatar(bytes);
                }
                fallback.Visibility = avatar.Source == null ? Visibility.Visible : Visibility.Collapsed;
            }
            DateTime? previousSync = signedIn && !incognito ? sync.LastSyncUtc : null;
            lastSync.Text = previousSync.HasValue ? previousSync.Value.ToLocalTime().ToString("MM-dd HH:mm") : "暂无";
            lastSync.Visibility = syncTimeLabel.Visibility = signedIn && !incognito ? Visibility.Visible : Visibility.Collapsed;
            if (incognito) SetStatus("无痕模式下已暂停登录和同步。");
            else if (session == null && !sync.NeedsLogin) SetStatus(null);
            else SetStatus(signedIn && string.IsNullOrWhiteSpace(sync.Status) ? "等待同步" : sync.Status, sync.NeedsLogin);
        }

        private void OnCloudChanged()
        {
            if (!Dispatcher.HasShutdownStarted)
                Dispatcher.BeginInvoke(new Action(() => { if (!closed) Refresh(); }));
        }

        private async Task Register(Func<string, string> openWebsite)
        {
            if (closed || working || registrationRequest != null || Storage.Incognito ||
                (sync.Session != null && !sync.NeedsLogin)) return;
            var account = sync.AccountLifetimeToken;
            using (var request = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token, account))
            {
                registrationRequest = request;
                Refresh();
                string errorMessage = null;
                bool completed = false;
                bool hiddenForRegistration = false;
                try
                {
                    completed = await DesktopRegistrationHandoff.Open(DesktopEndpoints.WebsiteRoot, path =>
                    {
                        string error = openWebsite(path);
                        if (error == null && !embedded && owner.IsVisible)
                        {
                            hiddenForRegistration = true;
                            owner.Hide();
                        }
                        return error;
                    }, api, sync, request.Token, (session, locations) =>
                    {
                        if (!embedded && !closed && !owner.IsVisible) owner.Show();
                        return ConfirmStorageLocations(session, locations, request.Token);
                    });
                }
                catch (Exception) when (request.IsCancellationRequested) { }
                catch (Exception error)
                {
                    errorMessage = error is InvalidOperationException || error is TimeoutException
                        ? error.Message : "自动登录未完成。注册成功后，可在这里用新账号登录。";
                }
                finally
                {
                    registrationRequest = null;
                    if (!closed)
                    {
                        Refresh();
                        if (!embedded && completed && sync.Session != null && !sync.NeedsLogin && !Storage.Incognito)
                        {
                            if (!owner.IsVisible) owner.Show();
                            if (owner.WindowState == WindowState.Minimized) owner.WindowState = WindowState.Normal;
                            owner.Activate();
                        }
                        else if (!account.IsCancellationRequested)
                        {
                            if (errorMessage != null)
                            {
                                SetStatus(errorMessage, true);
                                // Only return from a failed handoff. Explicit cancellation stays hidden.
                                if (hiddenForRegistration && !request.IsCancellationRequested && !Storage.Incognito &&
                                    !owner.IsVisible && !Dispatcher.HasShutdownStarted) owner.Show();
                            }
                            if (!embedded && owner.IsActive) email.Focus();
                        }
                        if (hiddenForRegistration && !closed && !owner.IsVisible && !Dispatcher.HasShutdownStarted)
                            owner.Close();
                    }
                }
            }
        }

        private async Task EditProfile()
        {
            if (closed || !profile.IsEnabled || sync.Session == null || sync.NeedsLogin || Storage.Incognito) return;
            var account = sync.AccountLifetimeToken;
            using (var request = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token, account))
            {
                string errorMessage = null;
                openingProfile = true;
                profile.IsEnabled = false;
                try
                {
                    await ProfileBrowserHandoff.Open(DesktopEndpoints.WebsiteRoot, OpenWebsite,
                        sync.IssueBrowserProfileCode, request.Token);
                }
                catch (Exception) when (request.IsCancellationRequested) { }
                catch (CloudApiException error)
                {
                    errorMessage = error.Status == 404 ? "官网暂未支持从便签登录。" : error.Message;
                }
                catch (Exception error)
                {
                    errorMessage = error is InvalidOperationException || error is TimeoutException
                        ? error.Message : "无法打开资料页，请稍后重试。";
                }
                finally
                {
                    openingProfile = false;
                    if (!closed)
                    {
                        Refresh();
                        if (errorMessage != null && !account.IsCancellationRequested) SetStatus(errorMessage, true);
                    }
                }
            }
        }

        private async Task Login()
        {
            if (working || registrationRequest != null || Storage.Incognito) return;
            if (!api.IsConfigured) { SetStatus(DesktopEndpoints.MissingMessage, true); return; }
            string address = email.Text.Trim();
            var credential = reveal ? visiblePassword.Text : password.Password;
            if (address.Length == 0 || string.IsNullOrEmpty(credential))
            {
                SetStatus("请输入邮箱和密码。", true);
                return;
            }
            bool remember = rememberPassword.IsChecked == true;
            await Run(async () =>
            {
                string deviceId = Guid.NewGuid().ToString();
                using (var request = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token, sync.AccountLifetimeToken))
                {
                    var response = await api.Json("/auth/desktop/login",
                        new { email = address, password = credential, deviceName = Environment.MachineName, deviceId },
                        cancel: request.Token);
                    if (request.IsCancellationRequested) return;
                    password.Clear();
                    visiblePassword.Clear();
                    var signedInSession = CloudSession.FromResponse(response, deviceId);
                    bool signedIn = await sync.SignIn(signedInSession, request.Token,
                        confirmLocations: (session, locations) => ConfirmStorageLocations(session, locations, request.Token));
                    if (signedIn && remember && !closed && !Storage.Incognito && !sync.NeedsLogin &&
                        sync.Session?.SessionId == signedInSession.SessionId)
                        RememberedLogins.Save(address, credential);
                }
            });
        }

        private AccountStorageLocations ConfirmStorageLocations(CloudSession session, AccountStorageLocations configured, CancellationToken cancel)
        {
            var selected = configured;
            string selectedRoot = null;
            while (!closed && !cancel.IsCancellationRequested)
            {
                bool useOriginalDirectory = selectedRoot == null;
                string explanation = useOriginalDirectory
                    ? "沿用原目录，旧便签和未绑定的待办可能同步到新账号。\n想分开保存，请选空目录。"
                    : null;
                Func<Window, string, string, string> editDirectory = null;
                if (!useOriginalDirectory) editDirectory = PickStorageDirectory;
                var (content, readLocations) = BuildStorageConfirmation(explanation, session.Email, selected, editDirectory);
                bool? choice = useOriginalDirectory
                    ? DesktopDialog.Choose(owner, "切换账号", content, "用原目录同步", "为新账号选目录")
                    : DesktopDialog.Choose(owner, "确认新目录", content, "用所选目录同步", "重选总目录");
                if (!choice.HasValue || closed || cancel.IsCancellationRequested) return null;
                if (!useOriginalDirectory) selected = readLocations();
                if (choice.Value)
                {
                    var current = AccountStorageLocations.Current;
                    if (!current.Matches(configured))
                    {
                        configured = selected = current;
                        selectedRoot = null;
                        continue;
                    }
                    if (useOriginalDirectory) return current;
                    string error = applySettings(selected.ToSettings(requiredEmptyRoot: selectedRoot));
                    if (string.IsNullOrEmpty(error)) return selected;
                    DesktopDialog.Show("无法更换保存位置", error, owner);
                    continue;
                }
                if (applySettings == null) return null;

                string root = PickStorageDirectory(owner, selectedRoot ?? Path.GetDirectoryName(selected.Notes) ?? selected.Notes,
                    "请选择空的总目录，默认使用其中的 notes、todos 和 images");
                if (root == null) continue;
                if (closed || cancel.IsCancellationRequested) return null;
                selectedRoot = root;
                selected = AccountStorageLocations.InFolder(root);
            }
            return null;
        }

        private static string PickStorageDirectory(Window owner, string initialPath, string description)
        {
            using var picker = new Forms.FolderBrowserDialog
            {
                SelectedPath = Directory.Exists(initialPath) ? initialPath : (Path.GetDirectoryName(initialPath) ?? initialPath),
                Description = description
            };
            while (picker.ShowDialog() == Forms.DialogResult.OK)
            {
                try
                {
                    AccountStorageLocations.RequireEmptyDirectory(picker.SelectedPath);
                    return picker.SelectedPath;
                }
                catch (IOException error) { DesktopDialog.Show("请选择空目录", error.Message, owner); }
            }
            return null;
        }

        private async Task Run(Func<Task> action)
        {
            if (working) return;
            var requestScope = sync.AccountLifetimeToken;
            working = true;
            Refresh();
            string errorMessage = null;
            try { await action(); }
            catch (Exception error)
            {
                if (!closed) errorMessage = error is CloudApiException ? error.Message : "操作未完成，请检查网络后重试。";
            }
            finally
            {
                working = false;
                if (!closed)
                {
                    Refresh();
                    if (errorMessage != null && requestScope == credentialScope) SetStatus(errorMessage, true);
                }
            }
        }

        private void SetStatus(string value, bool error = false)
        {
            status.Text = value ?? "";
            status.Visibility = string.IsNullOrWhiteSpace(value) ? Visibility.Collapsed : Visibility.Visible;
            statusSurface.Visibility = status.Visibility == Visibility.Visible || syncLabel.Visibility == Visibility.Visible
                ? Visibility.Visible : Visibility.Collapsed;
            status.SetResourceReference(TextBlock.ForegroundProperty, error ? DesktopCardTheme.Danger : DesktopCardTheme.Icon);
        }
    }
}
