param([Parameter(Mandatory = $true)][string]$Executable)

$ErrorActionPreference = 'Stop'
if ([Threading.Thread]::CurrentThread.ApartmentState -ne 'STA') { throw 'Run with Windows PowerShell -STA.' }
Add-Type -AssemblyName PresentationCore, PresentationFramework, WindowsBase
Add-Type -ReferencedAssemblies System.Net.Http -TypeDefinition @'
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
public sealed class TodoScopeOfflineHandler : HttpMessageHandler
{
    public readonly TaskCompletionSource<HttpResponseMessage> Login = new TaskCompletionSource<HttpResponseMessage>();
    public bool LoginRequested;
    public CancellationToken LoginToken;
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancel)
    {
        if (request.RequestUri.AbsolutePath.EndsWith("/auth/desktop/login")) {
            LoginRequested = true;
            LoginToken = cancel;
            return Login.Task;
        }
        return Task.FromResult(new HttpResponseMessage(HttpStatusCode.ServiceUnavailable) {
            Content = new StringContent("{}")
        });
    }
}
'@
$original = $env:KIMNOTES_DATA_DIR
$profilePath = Join-Path ([IO.Path]::GetTempPath()) ('KimNotes-todo-scope-' + [Guid]::NewGuid().ToString('N'))
$env:KIMNOTES_DATA_DIR = $profilePath
$assembly = [Reflection.Assembly]::LoadFrom((Resolve-Path -LiteralPath $Executable).Path)
$instance = [Reflection.BindingFlags]'Instance, Public, NonPublic'
$static = [Reflection.BindingFlags]'Static, Public, NonPublic'
$config = $assembly.GetType('KimNotes.utils.InitConfig', $true)
$store = $assembly.GetType('KimNotes.utils.TodoStore', $true)
$todoType = $assembly.GetType('KimNotes.utils.TodoItem', $true)
$owner = $assembly.GetType('KimNotes.utils.CloudStore', $true).GetField('UserId', $static)
$editor = $assembly.GetType('KimNotes.Windows.Todos.TodoEditor', $true)
$repeat = [enum]::Parse($assembly.GetType('KimNotes.utils.RepeatRule'), 'None')
$failures = [Collections.Generic.List[string]]::new()

function Check([bool]$Condition, [string]$Message) {
    if ($Condition) { Write-Output "PASS $Message" }
    else { $failures.Add($Message); Write-Output "FAIL $Message" }
}
function Set-Owner($Id) {
    $owner.SetValue($null, $Id)
    $store.GetMethod('AccountChanged', $static).Invoke($null, @())
}
function Set-Privacy([bool]$Enabled) {
    $config.GetMethod('SetConfigValue', $static).Invoke($null, @('checkBox3', $Enabled.ToString()))
    $store.GetMethod('ResetForPrivacyChange', $static).Invoke($null, @())
}
function Create-Editor($Text) {
    $ctor = $editor.GetConstructors($instance) | Where-Object { $_.GetParameters().Count -eq 5 }
    $window = $ctor.Invoke(@($Text, $null, $repeat, $false, $false))
    $window.WindowStartupLocation = 'Manual'
    $window.Left = $window.Top = -32000
    $window.ShowActivated = $window.ShowInTaskbar = $false
    $window.Show()
    return $window
}
function Drain {
    [Windows.Threading.Dispatcher]::CurrentDispatcher.Invoke([Windows.Threading.DispatcherPriority]::ApplicationIdle, [Action]{})
}
function Wait-ForTask($Task) {
    $deadline = [DateTime]::UtcNow.AddSeconds(5)
    while (!$Task.IsCompleted -and [DateTime]::UtcNow -lt $deadline) { Drain; Start-Sleep -Milliseconds 10 }
    if (!$Task.IsCompleted) { throw 'The mock account request did not complete.' }
}

function Check-TodoHover {
    $cardType = $assembly.GetType('KimNotes.Windows.Todos.TodoCard', $true)
    $cardConstructor = $cardType.GetConstructors($instance)[0]
    $themeType = $assembly.GetType('KimNotes.NoteTheme', $true)
    $cardTheme = $assembly.GetType('KimNotes.Windows.Presentation.DesktopCardTheme', $true)
    $themeApply = $cardTheme.GetMethod('Apply', $static)
    $previousTheme = $cardTheme.GetProperty('Current', $static).GetValue($null).Id
    $sample = [Activator]::CreateInstance($todoType)
    $sample.Text = 'Complete the release checklist'
    $year = [DateTime]::Today.Year
    $sample.Created = [DateTime]::new($year, 12, 2, 14, 35, 0)
    $sample.Due = [DateTime]::new($year, 12, 2, 18, 0, 0)
    $active = $cardConstructor.Invoke(@($sample, $false, $null, $null, $null))
    $tip = $active.ToolTip
    $tip.ApplyTemplate() | Out-Null
    $surface = $tip.Template.FindName('TipSurface', $tip)
    $rows = $tip.Content
    Check ($rows -is [Windows.Controls.Grid] -and $rows.Children.Count -eq 4 -and
        ($rows.Children.Text -join '|') -ceq '创建时间|12月2日 14:35|提醒时间|12月2日 18:00') `
        'An active todo hover shows only the real creation and reminder times.'

    $sample.Done = $true
    $sample.DoneAt = [DateTime]::new($year, 12, 3, 9, 5, 0)
    $finished = $cardConstructor.Invoke(@($sample, $false, $null, $null, $null))
    Check (($finished.ToolTip.Content.Children.Text -join '|') -ceq '创建时间|12月2日 14:35|完成时间|12月3日 09:05') `
        'A completed todo hover distinguishes its creation time from its recorded completion time.'
    $sample.DoneAt = $null
    $legacy = $cardConstructor.Invoke(@($sample, $false, $null, $null, $null))
    Check (($legacy.ToolTip.Content.Children.Text -join '|') -ceq '创建时间|12月2日 14:35|完成时间|未记录' -and
        !$cardType.GetField('timestamp', $instance).GetValue($legacy).Text) `
        'A completed legacy todo never shows its creation time as proof of completion.'

    $sample.Done = $false
    $sample.Due = $null
    $untimed = $cardConstructor.Invoke(@($sample, $false, $null, $null, $null))
    Check (($untimed.ToolTip.Content.Children.Text -join '|') -ceq '创建时间|12月2日 14:35') `
        'A todo with no reminder still exposes its creation time.'

    try {
        foreach ($theme in $themeType.GetField('All', $static).GetValue($null)) {
            $themeApply.Invoke($null, @($theme.Id))
            $resources = [Windows.Application]::Current.Resources
            $tip.Measure([Windows.Size]::new([double]::PositiveInfinity, [double]::PositiveInfinity))
            $tip.Arrange([Windows.Rect]::new($tip.DesiredSize))
            Check ($surface.CornerRadius.TopLeft -gt 0 -and $surface.Background -eq $resources['CardTheme.Surface'] -and
                $surface.BorderBrush -eq $resources['CardTheme.Line'] -and
                $rows.Children[0].Foreground -eq $resources['CardTheme.Icon'] -and
                $rows.Children[1].Foreground -eq $resources['CardTheme.Ink'] -and $rows.Children[1].ActualHeight -gt 0) `
                "Todo hover uses the rounded surface and live text colors for theme $($theme.Id)."
        }
    }
    finally { $themeApply.Invoke($null, @($previousTheme)) }
}

try {
    $app = [Windows.Application]::new()
    $app.ShutdownMode = 'OnExplicitShutdown'
    $previousContext = [Threading.SynchronizationContext]::Current
    [Threading.SynchronizationContext]::SetSynchronizationContext([Windows.Threading.DispatcherSynchronizationContext]::new())
    $config.GetMethod('InitSettings', $static).Invoke($null, @())
    Check-TodoHover
    $A = [Guid]::NewGuid().ToString()
    $B = [Guid]::NewGuid().ToString()
    $add = $store.GetMethod('Add', $static)
    $find = $store.GetMethod('Find', $static)
    $prepare = $store.GetMethod('PrepareCloudChanges', $static)
    $guest = $add.Invoke($null, @('Guest before sign-in', $null, $null, $null))
    Set-Owner $A
    $entryType = $assembly.GetType('KimNotes.utils.TodoCloudEntry', $true)
    $task = [Activator]::CreateInstance($todoType, $true)
    $echo = [Activator]::CreateInstance($entryType, $true)
    $precise = [datetime]::Today.AddHours(12).AddTicks(1234567)
    $task.Text = $echo.Text = 'precision'
    $task.Created = $precise
    $task.Due = $precise.AddDays(1)
    $echo.CreatedAt = $precise.AddTicks(-7).ToUniversalTime()
    $echo.DueAt = $echo.CreatedAt.AddDays(1)
    $apply = $store.GetMethod('ApplyDownloaded', $static)
    $changed = $apply.Invoke($null, @($task, $echo))
    Check (!$changed -and $task.Created -eq $precise -and $task.Due -eq $precise.AddDays(1)) 'An echoed microsecond value preserves local editor and reminder identities.'
    $echo.DueAt = $echo.DueAt.AddMinutes(1)
    Check ($apply.Invoke($null, @($task, $echo)) -and $task.Due -eq $echo.DueAt.ToLocalTime()) 'A real remote schedule change still applies.'
    $remote = [Activator]::CreateInstance($entryType, $true)
    $remote.Id = [Guid]::NewGuid().ToString()
    $remote.Text = 'A from a second device'
    $remote.CreatedAt = [DateTime]::UtcNow
    $remote.Revision = 1
    $remote.Priority = [enum]::Parse($assembly.GetType('KimNotes.utils.TodoPriority'), 'Important')
    $remote.Pinned = $true
    $page = [Array]::CreateInstance($entryType, 1)
    $page.SetValue($remote, 0)
    $merge = $store.GetMethod('MergeDownloaded', $static)
    $merge.Invoke($null, @($A, $page))
    $all = $store.GetProperty('All', $static)
    $download = $all.GetValue($null) | Where-Object Text -eq $remote.Text
    Check ($download.Pinned -and $download.Priority -eq $remote.Priority) 'Desktop imports priority and pin from a versioned cloud task.'
    $synced = $add.Invoke($null, @('A acknowledged', $null, $null, $null))
    $batch = $prepare.Invoke($null, @($A, $true))
    $store.GetMethod('AcknowledgeCloudChanges', $static).Invoke($null, @($A, $batch, $true))
    $pending = $add.Invoke($null, @('A pending', $null, $null, $null))
    $reminderType = $assembly.GetType('KimNotes.Windows.Todos.TodoReminderService+ReminderWindow', $true)
    $reminder = $reminderType.GetConstructors($instance)[0].Invoke(@($pending, [Action[int]]{}))
    $reminderBody = $reminderType.BaseType.GetField('Body', $instance)
    Check ($reminderBody.GetValue($reminder).Content.Children[1].Content.Text -ceq $pending.Text) 'A single reminder shows the original task without a prefix.'
    $oldEditor = Create-Editor 'A draft'
    $listType = $assembly.GetType('KimNotes.Windows.Todos.TodoWindow', $true)
    $list = $listType.GetConstructors($instance)[0].Invoke(@($null))
    $search = $listType.GetField('search', $instance).GetValue($list)
    $search.Text = 'A confidential search'
    Set-Owner $A
    Drain
    Check ($oldEditor.IsVisible) 'A notification for the same account keeps the open draft.'
    Set-Owner $B
    Drain
    Check (!$oldEditor.IsVisible) 'Switching to B dismisses the open A draft.'
    Check (!$search.Text.Length) 'Switching to B clears the query from the A todo list.'
    Check ($null -eq $find.Invoke($null, @($download.Id))) 'The A download is hidden while B is signed in.'
    $newTask = $add.Invoke($null, @('B task', $null, $null, $null))
    Check (($prepare.Invoke($null, @($B, $true)).Text -join ',') -eq 'B task') 'B can upload only its own task after A claimed the guest task.'
    Check (($null -eq $find.Invoke($null, @( $synced.Id ))) -and ($null -eq $find.Invoke($null, @( $pending.Id ))) -and
        ($null -eq $find.Invoke($null, @( $guest.Id )))) 'B sees none of A acknowledged, pending, or claimed guest records.'
    Set-Owner $null
    Check ($null -ne $find.Invoke($null, @( $synced.Id ))) 'The signed-out device retains access to locally authored records.'
    Check ($null -eq $find.Invoke($null, @($download.Id))) 'The signed-out device hides A cloud downloads.'
    Set-Owner $A
    Check (($prepare.Invoke($null, @($A, $true)).Text -join ',') -eq 'A pending') 'Back on A, only A pending work is queued.'
    Check (!$editor.GetProperty('AppliesToCurrentScope', $instance).GetValue($oldEditor)) 'An editor from an earlier A session stays invalid after B then A.'
    Check (!$reminderType.GetProperty('AppliesToCurrentScope', $instance).GetValue($reminder)) 'A stale reminder action stays invalid on switching back to A.'
    $remote.Done = $true
    $remote.DoneAt = [DateTime]::UtcNow
    $remote.Revision = 2
    $merge.Invoke($null, @($A, $page))
    Check ($find.Invoke($null, @($download.Id)).Done) 'Desktop receives the newer completion state.'
    $remote.DeletedAt = [DateTime]::UtcNow
    $remote.Revision = 3
    $merge.Invoke($null, @($A, $page))
    Check ($null -eq $find.Invoke($null, @($download.Id))) 'A remote tombstone removes the downloaded task from the desktop list.'
    Set-Privacy $true
    $privateEditor = Create-Editor 'Discarded private draft'
    Set-Privacy $false
    Set-Privacy $true
    Drain
    Check (!$privateEditor.IsVisible -and !$editor.GetProperty('AppliesToCurrentScope', $instance).GetValue($privateEditor)) 'A private draft cannot reappear in a subsequent private session.'
    Set-Privacy $false
    Set-Owner $null
    $syncType = $assembly.GetType('KimNotes.utils.CloudSync', $true)
    $api = $assembly.GetType('KimNotes.utils.CloudApi', $true).GetConstructors($instance)[0].Invoke(@([TodoScopeOfflineHandler]::new()))
    $sync = $syncType.GetConstructors($instance)[0].Invoke(@($api, $false, $null))
    $accountType = $assembly.GetType('KimNotes.Windows.Settings.AccountWindow', $true)
    $account = $accountType.GetConstructors($instance)[0].Invoke(@($sync))
    $accountPanel = $accountType.GetProperty('Panel', $instance).GetValue($account)
    $panelType = $accountPanel.GetType()
    $handler = [TodoScopeOfflineHandler]::new()
    $accountApi = $panelType.GetField('api', $instance)
    $accountApi.GetValue($accountPanel).Dispose()
    $accountApi.SetValue($accountPanel, $api.GetType().GetConstructors($instance)[0].Invoke(@($handler)))
    $secret = $panelType.GetField('password', $instance).GetValue($accountPanel)
    $visible = $panelType.GetField('visiblePassword', $instance).GetValue($accountPanel)
    $inputs = $visible.Parent.Parent
    $toggle = $inputs.Children | Where-Object { $_ -is [Windows.Controls.Button] }
    $secret.Password = 'synthetic test credential'
    $toggle.RaiseEvent([Windows.RoutedEventArgs]::new([Windows.Controls.Button]::ClickEvent))
    Set-Privacy $true
    $syncType.GetMethod('ApplyPrivacyMode', $instance).Invoke($sync, @())
    Drain
    Check (!$secret.Password.Length -and !$visible.Text.Length -and $visible.Visibility -eq 'Collapsed' -and
        !$secret.IsEnabled) 'Entering private mode clears revealed credentials and disables login input.'
    Set-Privacy $false
    $syncType.GetMethod('ApplyPrivacyMode', $instance).Invoke($sync, @())
    Drain
    Check ($secret.IsEnabled -and $visible.Visibility -eq 'Collapsed') 'Leaving private mode starts with a masked login form.'
    $panelType.GetField('email', $instance).GetValue($accountPanel).Text = 'pending@example.test'
    $secret.Password = $visible.Text = 'synthetic'
    $login = $panelType.GetMethod('Login', $instance).Invoke($accountPanel, @())
    if (!$handler.LoginRequested) { throw 'The login did not reach the isolated handler.' }
    foreach ($private in @($true,$false)) {
        Set-Privacy $private
        $syncType.GetMethod('ApplyPrivacyMode', $instance).Invoke($sync, @())
    }
    Check ($handler.LoginToken.IsCancellationRequested) 'Switching to private mode cancels the pending HTTP login request.'
    $payload = @{user = @{ id = $A; email = 'pending@example.test' }; token = 'x' * 43; refreshToken = 'y' * 43
        sessionId = [Guid]::NewGuid().ToString(); protocolVersion = 2; expiresIn = 600; refreshExpiresIn = 86400 } | ConvertTo-Json
    $response = [Net.Http.HttpResponseMessage]::new([Net.HttpStatusCode]::OK)
    $response.Content = [Net.Http.StringContent]::new($payload)
    $handler.Login.SetResult($response)
    Wait-ForTask $login
    Check (!$owner.GetValue($null) -and !$login.IsFaulted) 'A late HTTP login response cannot sign in across a privacy round trip.'
    if ($owner.GetValue($null)) { Wait-ForTask ($syncType.GetMethod('SignOut', $instance).Invoke($sync, @())) }
    $sessionType = $assembly.GetType('KimNotes.utils.CloudSession', $true)
    $queued = [Activator]::CreateInstance($sessionType, $true)
    $queued.UserId = $A
    $queued.Email = 'queued@example.test'
    $queued.Token = 'x' * 43
    $queued.ExpiresUtc = [DateTime]::UtcNow.AddHours(1)
    $gate = $syncType.GetField('gate', $instance).GetValue($sync)
    if (!$gate.Wait(0)) { throw 'The isolated sync instance unexpectedly held its gate.' }
    try {
        $signIn = $syncType.GetMethod('SignIn', $instance).Invoke($sync, @($queued, [Threading.CancellationToken]::None, $true, $null))
        Set-Privacy $true
        $syncType.GetMethod('ApplyPrivacyMode', $instance).Invoke($sync, @())
        Set-Privacy $false
        $syncType.GetMethod('ApplyPrivacyMode', $instance).Invoke($sync, @())
    } finally { $null = $gate.Release() }
    Wait-ForTask $signIn
    $session = $syncType.GetProperty('Session', $instance)
    Check ($signIn.IsCanceled -and !$owner.GetValue($null) -and !$session.GetValue($sync)) 'A login waiting behind sync cannot install an obsolete session after a privacy round trip.'
    $signIn = $syncType.GetMethod('SignIn', $instance).Invoke($sync, @($queued, [Threading.CancellationToken]::None, $true, $null))
    Wait-ForTask $signIn
    if ($signIn.IsFaulted) { throw $signIn.Exception }
    if ($owner.GetValue($null) -ne $A -or !$gate.Wait(0)) { throw 'Could not establish the test account for sign-out.' }
    try {
        $signOut = $syncType.GetMethod('SignOut', $instance).Invoke($sync, @())
        Set-Privacy $true
        $syncType.GetMethod('ApplyPrivacyMode', $instance).Invoke($sync, @())
        Set-Privacy $false
        $syncType.GetMethod('ApplyPrivacyMode', $instance).Invoke($sync, @())
    } finally { $null = $gate.Release() }
    Wait-ForTask $signOut
    Check ($signOut.IsCanceled -and $owner.GetValue($null) -eq $A -and $session.GetValue($sync).UserId -eq $A) 'A queued logout cannot clear the session after its scope changed.'
    $reopened = $add.Invoke($null, @('Completion timestamp round trip', $null, $null, $null))
    $initialCreation = $reopened.Created
    $setDone = $store.GetMethod('SetDone', $static)
    $setDone.Invoke($null, @($reopened, $true))
    $reopened.DoneAt = [DateTime]::Now.AddDays(-1)
    $setDone.Invoke($null, @($reopened, $false))
    Check (!$reopened.Done -and $null -eq $reopened.DoneAt -and $reopened.Created -eq $initialCreation) `
        'Reopening a completed todo clears its completion time and preserves its creation time.'
    $completionStart = [DateTime]::Now
    $setDone.Invoke($null, @($reopened, $true))
    Check ($reopened.Done -and $reopened.DoneAt -ge $completionStart -and $reopened.Created -eq $initialCreation) `
        'Completing it again records the new completion time without changing the creation time.'

    Set-Owner $A
    $safePlain = $add.Invoke($null, @('Damaged ledger without a reminder', $null, $null, $null))
    $safeTimed = $add.Invoke($null, @('Damaged ledger with a reminder', [DateTime]::Now.AddHours(1), $null, $null))
    $ledger = Join-Path ($store.GetProperty('DirectoryPath', $static).GetValue($null)) 'reminders-fired.json'
    [IO.File]::WriteAllText($ledger, '{bad-primary')
    [IO.File]::WriteAllText(($ledger + '.bak'), '{bad-backup')
    $reload = $store.GetMethod('ReloadStorage', $static)
    $reload.Invoke($null, @())
    foreach ($id in $safePlain.Id, $safeTimed.Id) {
        $setDone.Invoke($null, @(($find.Invoke($null, @($id))), $true))
    }
    $reload.Invoke($null, @())
    $queued = @($prepare.Invoke($null, @($A, $true)))
    foreach ($id in $safePlain.Id, $safeTimed.Id) {
        $actual = $find.Invoke($null, @($id))
        Check ($actual.Done -and $null -ne $actual.DoneAt -and @($queued | Where-Object { $_.Id -eq $id -and $_.Done }).Count -eq 1) `
            'Completion survives reloading and remains queued for sync when both delivery ledgers were damaged.'
    }
    $copies = @(Get-ChildItem -LiteralPath ([IO.Path]::GetDirectoryName($ledger)) -Filter 'reminders-fired.json*.damaged-*' |
        ForEach-Object { [IO.File]::ReadAllText($_.FullName) })
    Check ($copies -contains '{bad-primary' -and $copies -contains '{bad-backup') 'Both damaged reminder ledgers are preserved for recovery.'

    $activeTask = $add.Invoke($null, @('Main file failure', [DateTime]::Now.AddMinutes(-2), $null, $null))
    $repeatTask = $add.Invoke($null, @('Recurring failure', [DateTime]::Now.AddHours(1), $null, $null))
    $daily = [enum]::Parse($assembly.GetType('KimNotes.utils.RepeatRule'), 'Daily')
    $store.GetMethod('SetSchedule', $static).Invoke($null, @($repeatTask, $repeatTask.Due, $daily))
    $other = $add.Invoke($null, @('Independent edit', $null, $null, $null))
    $completedTask = $find.Invoke($null, @($safeTimed.Id))
    $dateCompleted = $completedTask.DoneAt
    $scheduled = $repeatTask.Due
    $revision = $activeTask.GetType().GetProperty('CloudRevision', $instance)
    $priorRevisions = @($activeTask,$repeatTask,$completedTask | ForEach-Object { $revision.GetValue($_) })
    $script:warningCount = 0
    function Dismiss-SaveWarning {
        $null = $app.Dispatcher.BeginInvoke([Windows.Threading.DispatcherPriority]::Background, [Action]{
            foreach ($window in @($app.Windows)) {
                if ($window.GetType().Name -eq 'DesktopDialog' -and $window.Title -eq '待办保存失败') {
                    $script:warningCount++
                    $window.Close()
                }
            }
        })
    }
    $popup = $reminderType.GetConstructors($instance)[0].Invoke(@($activeTask, [Action[int]]{}))
    $popup.Opacity = 0
    $popup.Show()
    $complete = $reminderType.BaseType.GetField('Body', $instance).GetValue($popup).Content.Children[0].Children[0]
    $todosPath = [IO.Path]::Combine([IO.Path]::GetDirectoryName($ledger), 'todos.json')
    $lockedFile = [IO.File]::Open($todosPath, 'Open', 'Read', 'Read')
    try {
        Dismiss-SaveWarning
        $store.GetMethod('SetText', $static).Invoke($null, @($other, 'Independent pending edit'))
        Dismiss-SaveWarning
        $complete.RaiseEvent([Windows.RoutedEventArgs]::new([Windows.Controls.Button]::ClickEvent))
        Check ($popup.IsVisible -and !$activeTask.Done -and $null -eq $activeTask.DoneAt) 'A primary write failure keeps the reminder open and the active task incomplete.'
        Dismiss-SaveWarning
        $saved = $setDone.Invoke($null, @($completedTask, $false))
        Check (!$saved -and $completedTask.Done -and $completedTask.DoneAt -eq $dateCompleted) 'An unsuccessful reopen retains the original completion time.'
        Dismiss-SaveWarning
        $saved = $setDone.Invoke($null, @($repeatTask, $true))
        Check (!$saved -and !$repeatTask.Done -and $null -eq $repeatTask.DoneAt -and $repeatTask.Due -eq $scheduled) 'An unsuccessful recurring completion keeps its current occurrence.'
        $currentRevisions = @($activeTask,$repeatTask,$completedTask | ForEach-Object { $revision.GetValue($_) })
        Check (($priorRevisions -join ',') -eq ($currentRevisions -join ',') -and $script:warningCount -eq 4) 'Failed changes show a save warning and keep the original cloud revisions.'
    }
    finally { $lockedFile.Dispose() }
    $flush = $store.GetMethod('TryFlush', $static)
    Check ($flush.Invoke($null, @()) -and ([IO.File]::ReadAllText($todosPath) -match 'Independent pending edit')) 'A previous unsaved edit on another item still retries after a completion rollback.'
    $lockedLedger = [IO.File]::Open($ledger, 'Open', 'Read', 'Read')
    try {
        $complete.RaiseEvent([Windows.RoutedEventArgs]::new([Windows.Controls.Button]::ClickEvent))
        Check (!$popup.IsVisible -and $activeTask.Done -and $revision.GetValue($activeTask) -eq $priorRevisions[0] + 1) 'A committed completion closes the reminder even if only the delivery ledger is locked.'
    }
    finally { $lockedLedger.Dispose() }
    $null = $flush.Invoke($null, @())
    $reload.Invoke($null, @())
    Check (($find.Invoke($null, @($activeTask.Id))).Done -and ($find.Invoke($null, @($completedTask.Id))).DoneAt -eq $dateCompleted -and
        ($find.Invoke($null, @($repeatTask.Id))).Due -eq $scheduled) 'Reloading preserves only successful changes and their timestamps.'

    $results = $listType.GetConstructors($instance)[0].Invoke(@($null))
    $resultsSearch = $listType.GetField('search', $instance).GetValue($results)
    $rows = $listType.GetField('cards', $instance).GetValue($results)
    # Header rows are virtualized data. Exercise the rendered button rather than constructing another header.
    $results.WindowStartupLocation = 'Manual'
    $results.Top = $results.Left = -32000
    $results.ShowInTaskbar = $results.ShowActivated = $false
    $results.Show()
    function GroupHeaders {
        Drain
        $results.UpdateLayout()
        for ($index = 0; $index -lt $rows.Items.Count; $index++) {
            $container = $rows.ItemContainerGenerator.ContainerFromIndex($index)
            if ($container.Content -is [Windows.Controls.DockPanel]) { $container.Content }
        }
    }
    function CompletedHeading {
        (GroupHeaders |
            ForEach-Object { $_.Children } | Where-Object { $_ -is [Windows.Controls.TextBlock] -and $_.Text.StartsWith('已完成 ') }).Text
    }
    $resultsSearch.Text = 'Damaged ledger'
    $collapse = GroupHeaders |
        ForEach-Object { $_.Children } | Where-Object { $_ -is [Windows.Controls.Button] } | Select-Object -Last 1
    $collapse.RaiseEvent([Windows.RoutedEventArgs]::new([Windows.Controls.Primitives.ButtonBase]::ClickEvent, $collapse))
    Check ((CompletedHeading) -eq '已完成 2') 'A collapsed completed group counts only matches.'
    $resultsSearch.Text = 'Unmatched fixture search'
    Check ((CompletedHeading) -eq '已完成 0') 'A search without matches shows zero also while the group is collapsed.'
    $results.Close()

    # A second device edited a different field while this computer was offline.
    # Restart before merging so the test covers the JSON baseline, too.
    Set-Owner $A
    $setText = $store.GetMethod('SetText', $static)
    $ack = $store.GetMethod('AcknowledgeCloudChanges', $static)
    $remote.Id = [Guid]::NewGuid().ToString()
    $remote.DeletedAt = $null
    $remote.Revision = 1
    $remote.Done = $false
    $remote.DoneAt = $null
    $remote.Text = 'Meeting 9'
    $merge.Invoke($null, @($A, $page))
    $first = $all.GetValue($null) | Where-Object Text -eq 'Meeting 9'
    $setText.Invoke($null, @(($find.Invoke($null, @($first.Id))), 'Meeting 10'))
    $reload.Invoke($null, @())
    $remote.Revision = 2
    $remote.Done = $true
    $remote.DoneAt = [DateTime]::UtcNow
    $merge.Invoke($null, @($A, $page))
    $merged = $find.Invoke($null, @($first.Id))
    Check ($merged.Done -and $merged.Text -eq 'Meeting 10' -and $revision.GetValue($merged) -eq 3) 'Local text and the remote completion merge after a restart.'
    $sent = $prepare.Invoke($null, @($A, $true))
    $setText.Invoke($null, @($merged, 'Meeting locally edited during upload'))
    $ack.Invoke($null, @($A, $sent, $true))
    $remote.Revision = 4
    $remote.Text = 'Meeting remotely edited'
    $merge.Invoke($null, @($A, $page))
    $merge.Invoke($null, @($A, $page))
    $reload.Invoke($null, @())
    $copies = @($all.GetValue($null) | Where-Object Text -eq 'Meeting locally edited during upload')
    Check ($copies.Count -eq 1 -and ($find.Invoke($null, @($first.Id))).Text -eq $remote.Text -and
        !$prepare.Invoke($null, @($A, $true)).Count) 'Same-field edits leave one local copy without re-uploading it on retry.'
    $setText.Invoke($null, @(($find.Invoke($null, @($copies[0].Id))), 'Promoted recovery copy'))
    $retry = $prepare.Invoke($null, @($A, $true))
    Check ($retry.Count -eq 1 -and $retry[0].Text -eq 'Promoted recovery copy' -and
        $retry[0].GetType().GetProperty('CloudId', $instance).GetValue($retry[0]) -ne $remote.Id) 'Editing the recovery copy uploads a new ID without replacing the original.'

    $remote.Done = $false
    $remote.DoneAt = $null
    $remote.Pinned = $false
    $remote.Revision = 1
    $group = [Array]::CreateInstance($entryType, 65)
    for ($i = 0; $i -lt $group.Length; $i++) {
        $row = [Activator]::CreateInstance($entryType, $true)
        $row.Id = [Guid]::NewGuid().ToString()
        $row.Text = "Active page fixture $i"
        $row.CreatedAt = [DateTime]::UtcNow
        $row.Revision = 1
        $group.SetValue($row, $i)
    }
    $merge.Invoke($null, @($A, $group))
    Drain
    $paged = $listType.GetConstructors($instance)[0].Invoke(@($null))
    $paged.WindowStartupLocation = 'Manual'
    $paged.Top = $paged.Left = -32000
    $paged.ShowInTaskbar = $paged.ShowActivated = $false
    $paged.Show()
    $filter = $listType.GetField('search', $instance).GetValue($paged)
    $filter.Text = 'Active page fixture'
    $viewport = $listType.GetField('viewport', $instance).GetValue($paged)
    $shown = $listType.GetField('visibleCards', $instance).GetValue($paged)
    Drain
    $rows = $listType.GetField('cards', $instance).GetValue($paged)
    $matches = @($rows.Items | Where-Object { $_ -is $todoType })
    Check ($matches.Count -eq 65 -and $shown.Count -gt 0 -and $shown.Count -lt 65) 'All matching tasks are present, with only nearby cards constructed.'
    $seen = [Collections.Generic.HashSet[int]]::new()
    $largest = 0
    for ($i = 0; $i -lt 65; $i++) {
        $largest = [Math]::Max($largest, $shown.Count)
        foreach ($id in $shown.Keys) {
            $card = $shown[$id]
            $top = $card.TranslatePoint([Windows.Point]::new(0, 0), $viewport).Y
            if ($top -lt $viewport.ViewportHeight -and $top + $card.ActualHeight -gt 0) { [void]$seen.Add($id) }
        }
        if ($viewport.VerticalOffset -ge $viewport.ScrollableHeight - 0.1) { break }
        $viewport.ScrollToVerticalOffset($viewport.VerticalOffset + $viewport.ViewportHeight * 0.7)
        $viewport.UpdateLayout()
        Drain
    }
    Check ($largest -lt 40 -and $seen.SetEquals([int[]]$matches.Id)) 'Scrolling visits every matching active task with bounded live cards.'
    $rows.GetType().GetMethod('Reveal', $instance).Invoke($rows, @($matches[1].Id))
    $viewport.UpdateLayout()
    Drain
    Check ($shown.ContainsKey($matches[1].Id)) 'A reminder can reveal a recycled task outside the current viewport.'
    $filter.Text = 'Active page fixture 1'
    Drain
    $paged.Height += $viewport.ScrollableHeight - 28
    Drain
    $bar = $viewport.Template.FindName('PART_VerticalScrollBar', $viewport)
    $track = $bar.Template.FindName('PART_Track', $bar)
    Check ($viewport.ScrollableHeight -gt 0 -and $viewport.ScrollableHeight -lt $viewport.ViewportHeight / 2 -and
        $track.Thumb.ActualHeight -ge 35 -and $track.Thumb.ActualHeight -le 61) 'A short overflow keeps a compact, usable todo grip.'
    $travel = $track.ActualHeight - $track.Thumb.ActualHeight
    Check ([Math]::Abs($track.ValueFromDistance(0, $travel) - $viewport.ScrollableHeight) -lt 1) 'Thumb travel covers the whole scroll range.'
    $viewport.ScrollToBottom()
    Drain
    Check ([Math]::Abs($track.Thumb.TranslatePoint([Windows.Point]::new(0,0), $track).Y - $travel) -lt 1) 'The grip reaches the bottom with the last todo.'
    $filter.Text = 'Active page fixture 34'
    Drain
    Check ($shown.Count -eq 1) 'A new search scans past the first active page.'
    $paged.Close()
    $serviceType = $reminderType.DeclaringType
    $script:viewedTask = 0
    $service = $serviceType.GetConstructors($instance)[0].Invoke(@([Action[int]]{param($taskId) $script:viewedTask = $taskId}, $null))
    try {
        $sameTime = [DateTime]::Now.AddMinutes(5)
        $due = [Array]::CreateInstance($todoType, 2)
        $due[0] = $add.Invoke($null, @('First reminder', $sameTime, $null, $null))
        $due[1] = $add.Invoke($null, @("Second reminder`nSecond line", $sameTime, $null, $null))
        $deliver = $serviceType.GetMethod('ShowReminders', $instance)
        $deliver.Invoke($service, @($due, $false))
        Drain
        $stack = $serviceType.GetField('popups', $instance).GetValue($service)
        Check ($stack.Count -eq 2 -and $stack[1].Top + $stack[1].ActualHeight -lt $stack[0].Top -and
            $stack[1].Top -ge [Windows.SystemParameters]::WorkArea.Top) 'Two simultaneous reminders appear separately without overlap.'
        $firstBody = $reminderBody.GetValue($stack[0]).Content.Children
        $nextBody = $reminderBody.GetValue($stack[1]).Content.Children
        Check ($firstBody[1].Content.Text -ceq $due[0].Text -and $nextBody[1].Content.Text -ceq $due[1].Text) 'Every popup contains only its original text.'
        $bottom = $stack[0].Top + $stack[0].ActualHeight
        $firstBody[0].Children[0].RaiseEvent([Windows.RoutedEventArgs]::new([Windows.Controls.Primitives.ButtonBase]::ClickEvent))
        Drain
        Check ($stack.Count -eq 1 -and $due[0].Done -and !$due[1].Done -and
            [Math]::Abs($stack[0].Top + $stack[0].ActualHeight - $bottom) -lt 1) 'Completing one reminder leaves the other active and moves it down.'
        $nextBody[0].Children[1].RaiseEvent([Windows.RoutedEventArgs]::new([Windows.Controls.Primitives.ButtonBase]::ClickEvent))
        Check ($script:viewedTask -eq $due[1].Id -and !$due[1].Done -and !$stack.Count) 'View opens only the corresponding todo.'
        $many = [Array]::CreateInstance($todoType, 5)
        for ($i = 0; $i -lt $many.Length; $i++) {
            $many[$i] = $add.Invoke($null, @("Backlog $i", $sameTime, $null, $null))
        }
        $deliver.Invoke($service, @($many, $false))
        Drain
        $left = @($store.GetMethod('TakeDueAt', $static).Invoke($null, @($sameTime)) | Where-Object Text -like 'Backlog *')
        Check ($stack.Count -gt 0 -and $stack.Count -le 3 -and $left.Count + $stack.Count -eq $many.Length) 'Only visible reminders are acknowledged, overflow remains due.'
        $stack[0].Close()
        $deliver.Invoke($service, @(([array]$left -as $many.GetType()), $false))
        Drain
        Check ($reminderBody.GetValue($stack[$stack.Count - 1]).Content.Children[1].Content.Text -eq $left[0].Text) 'The next pending reminder gets the free slot.'
    } finally { $service.Dispose() }

    # Run the real subscription and dispatch path. Downloading already-due tasks
    # avoids sleeps and the intentional suppression of past times on local Add.
    $ownerId = [Guid]::NewGuid().ToString()
    Set-Owner $ownerId
    $config.GetMethod('SetConfigValue', $static).Invoke($null, @('remindMode', '0'))
    $config.GetMethod('SetConfigValue', $static).Invoke($null, @('reminderPopup', 'True'))
    $group = [Array]::CreateInstance($entryType, 4)
    $dueAt = [DateTime]::UtcNow.AddMinutes(-2)
    for ($i = 0; $i -lt $group.Length; $i++) {
        $row = [Activator]::CreateInstance($entryType, $true)
        $row.Id = [Guid]::NewGuid().ToString()
        $row.Text = "Stack fixture $i"
        $row.CreatedAt = $dueAt.AddMinutes(-1)
        $row.DueAt = $dueAt
        $row.Revision = 1
        $group.SetValue($row, $i)
    }
    $service = $serviceType.GetConstructors($instance)[0].Invoke(@([Action[int]]{}, $null))
    try {
        $serviceType.GetMethod('Start', $instance).Invoke($service, @())
        $merge.Invoke($null, @($ownerId, $group))
        Drain
        $tasks = $all.GetValue($null).FindAll({ param($task) $task.Text -like 'Stack fixture *' })
        $stack = $serviceType.GetField('popups', $instance).GetValue($service)
        $takeDue = $store.GetMethod('TakeDue', $static)
        $capacity = $stack.Count
        $pending = $takeDue.Invoke($null, @())
        Check ($capacity -in 2,3 -and $pending.Count -eq 4 - $capacity -and $pending[0] -eq $tasks[$capacity]) 'Four simultaneous tasks fill the available slots and keep overflow pending.'
        $first = $stack[0]
        $second = $stack[1]
        [void]$setDone.Invoke($null, @($tasks[0], $true))
        Drain
        Check (!$first.IsVisible -and $stack.Count -eq $capacity -and $stack[0] -eq $second -and
            $reminderBody.GetValue($stack[$capacity - 1]).Content.Children[1].Content.Text -ceq $tasks[$capacity].Text) 'Completing a task from the list immediately fills the free slot without reopening the other reminders.'

        $group[1].Done = $true
        $group[1].DoneAt = [DateTime]::UtcNow
        $group[1].Revision = 2
        $merge.Invoke($null, @($ownerId, $group))
        Drain
        Check (!$second.IsVisible -and $stack.Count -eq 2 -and !$takeDue.Invoke($null, @()).Count) 'A cloud completion closes only its reminder and drains the remaining queue.'
        $third = $stack[0]
        $fourth = $stack[1]
        $schedule = $store.GetMethod('SetSchedule', $static)
        $schedule.Invoke($null, @($tasks[2], $tasks[2].Due, $daily))
        Drain
        Check ($stack.Count -eq 2 -and $stack[0] -eq $third -and !$takeDue.Invoke($null, @()).Count) 'A repeat rule edit at the same time does not redeliver the displayed occurrence.'
        [void]$setDone.Invoke($null, @($tasks[2], $true))
        Drain
        Check (!$third.IsVisible -and !$tasks[2].Done -and $tasks[2].Due -gt [DateTime]::Now -and $stack[0] -eq $fourth) 'Advancing a repeating task closes its previous occurrence even though the task remains active.'
        $setDue = $store.GetMethod('SetDue', $static)
        $setDue.Invoke($null, @($tasks[3], [DateTime]::Now.AddHours(1)))
        Drain
        Check (!$fourth.IsVisible -and !$stack.Count) 'Postponing the last reminder clears the stack without any new due item.'
        $setDue.Invoke($null, @($tasks[3], [DateTime]::Now.AddMinutes(-1)))
        Drain
        $stack[0].Close()
        Drain
        Check (!$stack.Count -and !$tasks[3].Done) 'Dismissing a reminder does not reopen it or complete the task.'
        $setDue.Invoke($null, @($tasks[3], [DateTime]::Now.AddSeconds(-10)))
        Drain
        $last = $stack[0]
        $store.GetMethod('Delete', $static).Invoke($null, @($tasks[3]))
        Drain
        Check ($null -ne $last -and !$last.IsVisible -and !$stack.Count) 'Deleting an active task withdraws its reminder.'
    } finally { $service.Dispose() }
    if ($failures.Count) { throw ($failures -join [Environment]::NewLine) }
}
finally {
    if ($account) { $account.Close() }
    if ($sync) { $sync.Dispose() }
    if ($app) { foreach ($window in @($app.Windows)) { $window.Close() } }
    [Threading.SynchronizationContext]::SetSynchronizationContext($previousContext)
    $env:KIMNOTES_DATA_DIR = $original
    $resolved = [IO.Path]::GetFullPath($profilePath)
    if ((Test-Path -LiteralPath $resolved) -and [IO.Path]::GetDirectoryName($resolved) -eq [IO.Path]::GetTempPath().TrimEnd('\') -and
        [IO.Path]::GetFileName($resolved) -like 'KimNotes-todo-scope-*') { Remove-Item -LiteralPath $resolved -Recurse -Force }
}
