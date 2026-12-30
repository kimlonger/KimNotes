param(
    [Parameter(Mandatory = $true)][string]$Executable,
    [ValidateRange(150, 10000)][int]$Count = 1000
)

$ErrorActionPreference = 'Stop'
if ([Threading.Thread]::CurrentThread.ApartmentState -ne 'STA') { throw 'Run with Windows PowerShell -STA.' }
Add-Type -AssemblyName PresentationCore, PresentationFramework, WindowsBase
Add-Type -TypeDefinition @'
using System;
using System.IO;
using System.Text;

public static class CatalogBatchFixture
{
    public static void Write(string directory, int count)
    {
        var png = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAABAAAAAQCAYAAAAf8/9hAAAAGUlEQVR4nGNodbz0nxLMMGrAqAGjBgwXAwALbpcf901MSgAAAABJRU5ErkJggg==");
        var picture = @"{\pict\pngblip\picw16\pich16\picwgoal240\pichgoal240 " + BitConverter.ToString(png).Replace("-", "") + "}";
        var longParagraph = new string('x', 32000);
        for (int i = 1; i <= count; i++)
        {
            string name = "Catalog fixture " + i.ToString("D5");
            string text = @"{\rtf1\ansi " + name + @"\par Standard note text.";
            if (i % 10 == 0) text += @"\par " + longParagraph;
            if (i % 10 == 1) text += @"\par " + picture;
            if (i == 1) text += @"\par oldest-unique-needle";
            var path = Path.Combine(directory, name + ".rtf");
            File.WriteAllText(path, text + "}", Encoding.ASCII);
            File.SetLastWriteTimeUtc(path, new DateTime(2025, 6, 1, 0, 0, 0, DateTimeKind.Utc).AddSeconds(i));
        }
    }
}
'@

function Wait-Until([scriptblock]$Condition, [string]$Description, [int]$Timeout = 45) {
    $limit = [Diagnostics.Stopwatch]::StartNew()
    while (!(& $Condition)) {
        if ($limit.Elapsed.TotalSeconds -ge $Timeout) { throw "Timed out: $Description" }
        $dispatcher.Invoke([Windows.Threading.DispatcherPriority]::ApplicationIdle, [Action]{})
        Start-Sleep -Milliseconds 4
    }
}

function Check([bool]$Passed, [string]$Description) {
    if (!$Passed) { throw $Description }
    "PASS $Description"
}

function Start-Measurement {
    $pulse.Last = 0
    $pulse.Max = 0
    $clock.Restart()
}

function Get-Measurement([string]$Label) {
    $dispatcher.Invoke([Windows.Threading.DispatcherPriority]::ApplicationIdle, [Action]{})
    $maxGap = [Math]::Max($pulse.Max, $clock.ElapsedMilliseconds - $pulse.Last)
    "$Label elapsed_ms=$($clock.ElapsedMilliseconds) max_dispatcher_gap_ms=$maxGap"
}

$previousRoot = $env:KIMNOTES_DATA_DIR
$profile = Join-Path ([IO.Path]::GetTempPath()) "KimNotes-catalog-batches-$([Guid]::NewGuid().ToString('N'))"
$env:KIMNOTES_DATA_DIR = $profile
$window = $null
$timer = $null
try {
    $notesDirectory = [IO.Directory]::CreateDirectory((Join-Path $profile 'notes')).FullName
    [CatalogBatchFixture]::Write($notesDirectory, $Count)
    $assembly = [Reflection.Assembly]::LoadFrom((Resolve-Path -LiteralPath $Executable).Path)
    $app = [Windows.Application]::new()
    $app.ShutdownMode = 'OnExplicitShutdown'
    $config = $assembly.GetType('KimNotes.utils.InitConfig', $true)
    $config.GetMethod('InitSettings').Invoke($null, @())
    $workspace = [Activator]::CreateInstance($assembly.GetType('KimNotes.Windows.Notes.NoteWorkspace', $true), $true)
    $catalogType = $assembly.GetType('KimNotes.Windows.Notes.NoteCatalogWindow', $true)
    $instance = [Reflection.BindingFlags]'Instance, NonPublic'
    $index = $assembly.GetType('KimNotes.utils.NoteIndex', $true)
    $current = $index.GetField('current', [Reflection.BindingFlags]'NonPublic, Static')
    $loadIndex = $index.GetMethod('Load')
    $stale = Join-Path $notesDirectory 'removed.rtf'
    $other = Join-Path $profile 'offline\removed.rtf'
    $hidden = Join-Path $notesDirectory "cloud-$([Guid]::NewGuid()).rtf"
    $catalogConstructor = $catalogType.GetConstructors($instance)[0]
    $loadTask = $catalogType.GetField('loadTask', $instance)
    $complete = $catalogType.GetField('indexComplete', $instance)
    $dispatcher = [Windows.Threading.Dispatcher]::CurrentDispatcher
    # The catalog is opened from a running desktop app, with WPF already initialized.
    $note = [Activator]::CreateInstance($assembly.GetType('KimNotes.Windows.Notes.NoteWindow', $true), $true)
    $note.ShowActivated = $note.ShowInTaskbar = $false
    $note.Show()
    $note.UpdateLayout()
    $note.Close()
    $dispatcher.Invoke([Windows.Threading.DispatcherPriority]::ApplicationIdle, [Action]{})
    $clock = [Diagnostics.Stopwatch]::StartNew()
    $pulse = @{ Last = 0L; Max = 0L }
    $timer = [Windows.Threading.DispatcherTimer]::new([Windows.Threading.DispatcherPriority]::Normal)
    $timer.Interval = [TimeSpan]::FromMilliseconds(16)
    $timer.add_Tick({
        $now = $clock.ElapsedMilliseconds
        $pulse.Max = [Math]::Max($pulse.Max, $now - $pulse.Last)
        $pulse.Last = $now
    })
    $timer.Start()
    "fixture_count=$Count"

    foreach ($mode in @('cold', 'warm')) {
        Start-Measurement
        $window = $catalogConstructor.Invoke(@(,$workspace))
        $window.ShowActivated = $window.ShowInTaskbar = $false
        $window.Show()
        $results = $catalogType.GetField('results', $instance).GetValue($window)
        $search = $catalogType.GetField('search', $instance).GetValue($window)
        $entryCount = $catalogType.GetField('entryCount', $instance).GetValue($window)
        Wait-Until { $results.Items.Count -eq $Count -and $results.Items[49].Path } 'full range with the first 50 previews'
        $window.UpdateLayout()
        Get-Measurement "$mode opening"
        Check ($results.Items[0].Name -eq ('Catalog fixture {0:D5}' -f $Count) -and
            $results.Items[49].Name -eq ('Catalog fixture {0:D5}' -f ($Count - 49))) 'The first page contains the newest 50 in order.'

        Start-Measurement
        $search.Text = 'oldest-unique-needle'
        Wait-Until { $complete.GetValue($window) -and $results.Items.Count -eq 1 } 'the oldest note outside the visible pages'
        Get-Measurement "$mode search"
        Check ($results.Items[0].Name -eq 'Catalog fixture 00001') 'Search finds a match in the oldest note before scrolling to it.'
        Check ($results.Items[0].Preview.Contains(('[{0}{1}]' -f [char]22270,[char]29255))) 'The cold preview and cached preview both retain the picture marker.'

        $search.Text = ''
        Wait-Until { $results.Items.Count -eq $Count -and $entryCount.Text -match "^$Count " } 'the initial range with the total note count'
        $scroll = $catalogType.GetMethod('ResultScroll', $instance).Invoke($window, @())
        Wait-Until { $scroll.ScrollableHeight -gt 0 } 'the initial page layout'
        Check ($scroll.ScrollableHeight -gt 0) 'The first page has a real scrollable viewport.'
        $bar = $scroll.Template.FindName('PART_VerticalScrollBar', $scroll)
        $track = $bar.Template.FindName('PART_Track', $bar)
        $grip = $track.Thumb.ActualHeight
        Check ($grip -ge 35 -and $null -eq $results.ItemContainerGenerator.ContainerFromIndex($Count - 1)) 'Long catalogs have a usable grip and virtualize distant rows.'
        $scroll.ScrollToBottom()
        Wait-Until { $scroll.VerticalOffset -gt 0 -and ($scroll.ScrollableHeight - $scroll.VerticalOffset) -lt 1 -and
            $null -ne $results.ItemContainerGenerator.ContainerFromIndex($Count - 1) } 'the last row after a single jump' 4
        Check ($results.Items[50].Name -eq ('Catalog fixture {0:D5}' -f ($Count - 50)) -and
            $results.Items[$Count - 1].Name -eq 'Catalog fixture 00001' -and
            ($results.Items | Select-Object -First 100 -ExpandProperty Name | Select-Object -Unique).Count -eq 100 -and
            [Math]::Abs($track.Thumb.ActualHeight - $grip) -le 1) 'A jump reaches the oldest note with stable grip size and ordered, distinct results.'

        $search.Text = 'needle-that-does-not-exist'
        $search.Text = 'catalog fixture'
        Wait-Until { $entryCount.Text -match "^$Count " -and $results.Items.Count -eq $Count } 'the current query with all matching notes'
        Check ($results.Items[$Count - 1].Name -eq 'Catalog fixture 00001') 'A broad search exposes all matches and supersedes the previous query.'

        Wait-Until { $loadTask.GetValue($window).IsCompleted } 'the index save'
        $loadTask.GetValue($window).GetAwaiter().GetResult() | Out-Null
        Check ([IO.File]::Exists((Join-Path $profile 'index.json'))) 'The rebuilt search index is saved.'
        $window.Close()
        $window = $null
        if ($mode -eq 'cold') {
            $cache = $loadIndex.Invoke($null, @())
            [IO.File]::WriteAllText($hidden, '{\rtf1\ansi Not visible while signed out}')
            foreach ($path in @($stale, $other, $hidden)) {
                $cache.Set($path, [DateTime]::Now, 'Preview', '', 'sensitive preview')
            }
            $cache.Save()
            $cache = $null
        }
        $current.SetValue($null, $null)
    }
    $cache = $loadIndex.Invoke($null, @())
    $map = $index.GetField('map', $instance).GetValue($cache)
    Check (!$map.ContainsKey($stale) -and $map.ContainsKey($other) -and $map.ContainsKey($hidden) -and
        $map.Count -eq $Count + 2) 'Only missing notes in the fully scanned directory are pruned from disk, preserving other directories and hidden notes.'

    $snapshot = [IO.DirectoryInfo]::new($notesDirectory).GetFiles('*.rtf')
    [IO.File]::WriteAllText($stale, '{\rtf1\ansi New note during scan}')
    $cache.Set($stale, [DateTime]::Now, 'New note', '', 'new text')
    $prune = $index.GetMethod('PruneMissing', $instance)
    $prune.Invoke($cache, @($notesDirectory, $snapshot, [Threading.CancellationToken]::None))
    Check ($map[$stale].SearchText -ceq 'new text') 'A save after directory enumeration keeps its new searchable text.'
    $prune.Invoke($cache, @([IO.Path]::GetDirectoryName($other), [IO.FileInfo[]]@(), [Threading.CancellationToken]::None))
    Check ($map.ContainsKey($other)) 'An inaccessible directory does not prove that its notes were deleted.'
    [IO.File]::Delete($stale)
    $forget = $index.GetMethod('ForgetDeleted', [Reflection.BindingFlags]'NonPublic, Static')
    $forget.Invoke($null, @([string]$stale))
    Check (!$map.ContainsKey($stale) -and $map.ContainsKey($other)) 'Deleting a synced note immediately evicts its cached text without touching a same-name note elsewhere.'
}
finally {
    if ($timer) { $timer.Stop() }
    if ($window) { $window.Close() }
    $env:KIMNOTES_DATA_DIR = $previousRoot
}
