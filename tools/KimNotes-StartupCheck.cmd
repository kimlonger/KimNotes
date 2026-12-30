@echo off
setlocal DisableDelayedExpansion
set "KIMNOTES_DIAGNOSTIC_FILE=%~f0"
set "KIMNOTES_DIAGNOSTIC_TARGET=%~f1"
set "KIMNOTES_DIAGNOSTIC_MODE=%~2"
echo KimNotes startup check. The report opens when the check finishes.
"%SystemRoot%\System32\WindowsPowerShell\v1.0\powershell.exe" -NoLogo -NoProfile -Command "try { $source=[IO.File]::ReadAllText($env:KIMNOTES_DIAGNOSTIC_FILE,[Text.Encoding]::UTF8); & ([scriptblock]::Create(($source -split '(?m)^:KIMNOTES_POWERSHELL\r?\n',2)[1])) } catch { $details=$_.ToString() + [Environment]::NewLine + $_.ScriptStackTrace; [Console]::Error.WriteLine($details); $trace=Join-Path ([IO.Path]::GetTempPath()) ('KimNotes-launcher-' + [Guid]::NewGuid().ToString('N') + '.txt'); [IO.File]::WriteAllText($trace,$details,[Text.UTF8Encoding]::new($true)); Write-Host ('Launcher report: ' + $trace); exit 1 }"
if errorlevel 1 (
    echo Startup checker did not finish. Please take a screenshot of this window.
    pause
    exit /b 1
)
exit /b 0
:KIMNOTES_POWERSHELL
$ErrorActionPreference = 'Stop'
$scriptFolder = Split-Path -LiteralPath $env:KIMNOTES_DIAGNOSTIC_FILE
$exe = $env:KIMNOTES_DIAGNOSTIC_TARGET
if (!$exe) {
    $exe = Join-Path $scriptFolder 'KimNotes.exe'
    $preview = Join-Path $scriptFolder 'KimNotes.WpfPreview.exe'
    if (!(Test-Path -LiteralPath $exe -PathType Leaf) -and (Test-Path -LiteralPath $preview -PathType Leaf)) { $exe = $preview }
}
$folder = Split-Path -LiteralPath $exe
$exeName = [IO.Path]::GetFileName($exe)
$reportName = "KimNotes-启动检测-{0}.txt" -f (Get-Date -Format 'yyyyMMdd-HHmmssfff')
$appFilter = '(?i)\bKimNotes(?:\.WpfPreview)?\.exe\b|\bKimNotes-v[\d.]+\.zip\b'
$dataRoot = $env:KIMNOTES_DATA_DIR
if (!$dataRoot) { $dataRoot = Join-Path ([Environment]::GetFolderPath('ApplicationData')) 'KimNotes' }
$lines = [Collections.Generic.List[string]]::new()
$issues = [Collections.Generic.List[string]]::new()
function Add-Line([string] $line) { $lines.Add($line) }
function Add-Issue([string] $line) { $issues.Add($line); Add-Line $line }

function Get-Sha256([string] $path) {
    $stream = [IO.File]::OpenRead($path)
    try {
        $sha256 = [Security.Cryptography.SHA256]::Create()
        try { [BitConverter]::ToString($sha256.ComputeHash($stream)).Replace('-', '') }
        finally { $sha256.Dispose() }
    } finally { $stream.Dispose() }
}

function Get-FrameworkRelease {
    $registry = [Microsoft.Win32.RegistryKey]::OpenBaseKey('LocalMachine', 'Registry32')
    try {
        $key = $registry.OpenSubKey('SOFTWARE\Microsoft\NET Framework Setup\NDP\v4\Full')
        if ($key) {
            try { $key.GetValue('Release') }
            finally { $key.Dispose() }
        }
    } finally { $registry.Dispose() }
}

function Get-AppLogSnapshot {
    try {
        $file = Get-Item -LiteralPath (Join-Path $dataRoot 'error.log') -ErrorAction Stop
        return @{ State = '存在'; Path = $file.FullName; Length = $file.Length; Updated = $file.LastWriteTimeUtc }
    } catch {
        $state = if ($_.CategoryInfo.Category -eq 'ObjectNotFound') { '未找到' } else { '读取受限' }
        return @{ State = $state; Length = 0 }
    }
}

function Add-AppLog($before, $after) {
    if ($after.State -ne '存在') {
        Add-Line ("{0}应用 error.log。" -f $after.State)
        return
    }
    if ($after.Updated -eq $before.Updated -and $after.Length -eq $before.Length) {
        Add-Line '应用 error.log 存在，本次检测期间没有更新。'
        return
    }
    Add-Line '应用 error.log 在检测期间有变化，下面是新增内容（较长时保留前 40 行，最多 16 KiB）。'
    $offset = if ($after.Length -ge $before.Length) { $before.Length } else { 0 }
    try {
        $stream = [IO.File]::Open($after.Path, 'Open', 'Read', 'ReadWrite')
        try {
            [void]$stream.Seek($offset, 'Begin')
            $amount = [Math]::Min(16384, [Math]::Max(0, $after.Length - $offset))
            if ($amount -eq 0) {
                Add-Line '本次没有可读取的新内容。'
                return
            }
            $bytes = New-Object byte[] $amount
            $read = $stream.Read($bytes, 0, $bytes.Length)
            $newText = [Text.Encoding]::UTF8.GetString($bytes, 0, $read).TrimStart([char]0xFEFF)
            $newText -split '\r?\n' | Select-Object -First 40 | ForEach-Object { Add-Line $_ }
        } finally { $stream.Dispose() }
    } catch {
        Add-Line ("新增日志读取失败。{0}" -f $_.Exception.Message)
    }
}

function Get-AppProcesses {
    Get-Process -Name 'KimNotes','KimNotes.WpfPreview' -ErrorAction SilentlyContinue |
        Where-Object { $_.SessionId -eq $sessionId }
}

function Test-AppProcessRunning($process) {
    try { if ($process.HasExited) { return $false } } catch { }
    # Windows may still list a process entry after all its threads have ended.
    try {
        $threads = $process.Threads
        return $null -eq $threads -or $threads.Count -gt 0
    } catch { return $true }
}

function Request-AppExit($process, [string] $assembly) {
    $signal = $permission = $refused = $null
    try {
        if ($assembly -eq 'KimNotes') {
            if (![Threading.EventWaitHandle]::TryOpenExisting('KimNotes_RestartSignal', [ref]$signal)) { return $false }
        } else {
            # Use the WPF shutdown handshake for the data directory this launcher will open.
            $profile = [IO.Path]::GetFullPath($dataRoot).TrimEnd('\').ToUpperInvariant()
            $sha256 = [Security.Cryptography.SHA256]::Create()
            try { $hash = [BitConverter]::ToString($sha256.ComputeHash([Text.Encoding]::UTF8.GetBytes($profile))).Replace('-', '') }
            finally { $sha256.Dispose() }
            $prefix = 'Local\KimNotesWpf-' + $hash
            if (![Threading.EventWaitHandle]::TryOpenExisting($prefix + '-replace', [ref]$signal)) { return $false }
            $created = $false
            $permission = [Threading.EventWaitHandle]::new($true, 'AutoReset', $prefix + '-replace-permission', [ref]$created)
            if (!$created) { return $process.WaitForExit(4000) }
            $refused = [Threading.EventWaitHandle]::new($false, 'AutoReset', $prefix + '-replace-refused')
        }
        Add-Line ("已请求 PID {0} 保存并退出。" -f $process.Id)
        [void]$signal.Set()
        if ($process.WaitForExit(2000)) { return $true }
        if ($permission -and !$permission.WaitOne(0)) { return $process.WaitForExit(2000) }
        return $false
    } catch {
        Add-Line ("PID {0} 的正常退出请求未完成。{1}" -f $process.Id, $_.Exception.Message)
        return $false
    } finally {
        foreach ($handle in @($refused, $permission, $signal)) { if ($handle) { $handle.Dispose() } }
    }
}

function Stop-AppProcesses($processes) {
    $sid = [Security.Principal.WindowsIdentity]::GetCurrent().User.Value
    $allExited = $true
    foreach ($process in $processes) {
        $verified = $false
        $image = $null
        try {
            if (!(Test-AppProcessRunning $process)) { continue }
            $image = [wmi] ('Win32_Process.Handle="{0}"' -f $process.Id)
            $owner = $image.InvokeMethod('GetOwnerSid', $null, $null)
            $path = $image.ExecutablePath
            if ($owner.ReturnValue -ne 0 -or !$path) {
                Add-Line ("PID {0} 无法核实 Windows 用户或程序路径，未结束该进程。" -f $process.Id)
                continue
            }
            if ($owner.Sid -ne $sid -or [Diagnostics.FileVersionInfo]::GetVersionInfo($path).ProductName -ne '小羊便签') {
                Add-Line ("PID {0} 的用户或产品标识不属于本次替换范围。" -f $process.Id)
                continue
            }
            $assembly = [Reflection.AssemblyName]::GetAssemblyName($path).Name
            if ($assembly -notin @('KimNotes','KimNotes.WpfPreview')) {
                Add-Line ("PID {0} 的程序集标识不属于小羊便签。" -f $process.Id)
                continue
            }
            $verified = $true
            if (Request-AppExit $process $assembly) {
                Add-Line ("PID {0} 已正常退出。" -f $process.Id)
                continue
            }
            if ($process.HasExited) { continue }
            $allExited = $false
            Add-Line ("PID {0} 尚未确认保存并退出，已保留运行实例。" -f $process.Id)
        } catch {
            $failure = $_.Exception.Message
            $exited = $false
            try { $exited = $process.HasExited } catch { }
            if ($exited) { continue }
            if ($verified) { $allExited = $false }
            Add-Line ("处理已有进程 PID {0} 时失败。{1}" -f $process.Id, $failure)
        } finally {
            if ($image) { $image.Dispose() }
            $process.Dispose()
        }
    }
    return $allExited
}

function Describe-Window($process) {
    $process.Refresh()
    if ($process.HasExited) { return '已退出' }
    if ($process.MainWindowHandle -eq [IntPtr]::Zero) { return '未检测到主窗口' }
    if ($process.MainWindowTitle -eq '无法启动小羊便签') { return '显示「无法启动小羊便签」错误提示' }
    return '检测到窗口'
}

function Add-ExistingProcess($process) {
    $identity = '程序路径不可读取'
    try {
        $path = $process.Path
        if ($path) {
            $version = [Diagnostics.FileVersionInfo]::GetVersionInfo($path).FileVersion
            $location = if ([string]::Equals($path, $exe, [StringComparison]::OrdinalIgnoreCase)) { '与待检测 EXE 相同' } else { '另一处 EXE' }
            $identity = "$location，版本 $version"
        }
        $window = Describe-Window $process
    } catch { $window = '窗口状态不可读取' }
    Add-Line ("已有进程 {0}，PID {1}，{2}，{3}。" -f $process.ProcessName, $process.Id, $identity, $window)
}

function Add-DownloadMark([string] $path) {
    try {
        $streams = @(Get-Item -LiteralPath $path -Stream * -ErrorAction Stop)
        if (!($streams | Where-Object Stream -eq 'Zone.Identifier')) {
            Add-Line '下载区域标记 未发现。'
            return
        }
        $zone = Get-Content -LiteralPath $path -Stream 'Zone.Identifier' -ErrorAction Stop |
            Select-String -Pattern '^ZoneId=(\d+)$' | Select-Object -First 1
        if ($zone) { Add-Line ('下载区域标记 ZoneId={0}。该标记本身不代表程序已被拦截。' -f $zone.Matches[0].Groups[1].Value) }
        else { Add-Line '下载区域标记 存在，未读取到 ZoneId。' }
    } catch { Add-Line '下载区域标记 无法读取。' }
}

$sessionId = [Diagnostics.Process]::GetCurrentProcess().SessionId
$exitMeanings = @{
    'C0000005' = '访问冲突'
    'C000007B' = 'EXE 或 DLL 格式不兼容或文件损坏'
    'C0000135' = 'Windows 加载器找不到所需 DLL'
    'C0000142' = 'DLL 初始化失败'
    'C0000428' = 'Windows 无法验证所需文件的数字签名'
    'E0434352' = '.NET 异常，具体类型见后面的 .NET Runtime 事件或应用日志'
}

Add-Line '环境和文件'
Add-Line ('检测时间 {0:yyyy-MM-dd HH:mm:ss zzz}' -f (Get-Date))
try {
    $windows = Get-ItemProperty -LiteralPath 'HKLM:\SOFTWARE\Microsoft\Windows NT\CurrentVersion'
    $systemVersion = if ($windows.DisplayVersion) { $windows.DisplayVersion } else { $windows.ReleaseId }
    $bits = if ([Environment]::Is64BitOperatingSystem) { '64 位' } else { '32 位' }
    Add-Line ("系统版本 {0}，内部版本 {1}.{2}，{3}" -f $systemVersion, $windows.CurrentBuildNumber, $windows.UBR, $bits)
} catch {
    Add-Line ("系统版本读取失败。{0}" -f $_.Exception.Message)
}
try {
    $release = Get-FrameworkRelease
    $status = if ($release -ge 528040) { '满足 4.8 要求' } else { '未检测到 4.8 或更新版本' }
    Add-Line (".NET Framework {0}（Release={1}）" -f $status, $release)
    if ($release -lt 528040) { Add-Issue '请安装或启用 .NET Framework 4.8 或更新版本，再复测。' }
} catch {
    Add-Line (".NET Framework 的注册表项读取失败。{0}" -f $_.Exception.Message)
}

$hasExe = $exeName -in @('KimNotes.exe', 'KimNotes.WpfPreview.exe') -and (Test-Path -LiteralPath $exe -PathType Leaf)
if ($hasExe) {
    try {
        $version = [Diagnostics.FileVersionInfo]::GetVersionInfo($exe)
        Add-Line ("{0} 版本 {1}，大小 {2} B" -f $exeName, $version.FileVersion, (Get-Item -LiteralPath $exe).Length)
        Add-Line ("EXE SHA-256 {0}" -f (Get-Sha256 $exe))
        $assembly = [Reflection.AssemblyName]::GetAssemblyName($exe)
        if ($version.ProductName -ne '小羊便签' -or $assembly.Name -notin @('KimNotes','KimNotes.WpfPreview')) {
            Add-Issue 'EXE 产品或程序集标识与小羊便签不符。'
        }
    } catch {
        Add-Issue ("EXE 无法读取或格式异常。{0}" -f $_.Exception.Message)
    }
    try {
        $securityModule = Join-Path $PSHOME 'Modules\Microsoft.PowerShell.Security\Microsoft.PowerShell.Security.psd1'
        Import-Module (Resolve-Path -LiteralPath $securityModule) -ErrorAction Stop
        $signature = Microsoft.PowerShell.Security\Get-AuthenticodeSignature -LiteralPath $exe -ErrorAction Stop
        Add-Line ("EXE 数字签名 {0}。未签名也可能正常运行。" -f $signature.Status)
    } catch { Add-Line ("EXE 数字签名 无法读取。{0}" -f $_.Exception.Message) }
    Add-DownloadMark $exe
    foreach ($name in ($exeName + '.config'), 'Newtonsoft.Json.dll', 'LiteNetLib.dll') {
        $path = Join-Path $folder $name
        if (!(Test-Path -LiteralPath $path -PathType Leaf)) {
            Add-Issue ("{0}  缺失" -f $name)
            continue
        }
        try {
            if ($name.EndsWith('.dll')) {
                $assembly = [Reflection.AssemblyName]::GetAssemblyName($path)
                Add-Line ("{0}  存在，程序集版本 {1}" -f $name, $assembly.Version)
                Add-Line ("{0} SHA-256 {1}" -f $name, (Get-Sha256 $path))
                if ($assembly.Name -ne [IO.Path]::GetFileNameWithoutExtension($name)) { Add-Issue ("{0} 程序集标识不符。" -f $name) }
            } else {
                $config = [Xml.XmlDocument]::new()
                $config.XmlResolver = $null
                $config.Load($path)
                $runtime = $config.SelectSingleNode('/configuration/startup/supportedRuntime')
                Add-Line ("{0}  存在，可解析，运行时 {1}" -f $name, $runtime.sku)
                if ($runtime.version -ne 'v4.0' -or $runtime.sku -ne '.NETFramework,Version=v4.8') {
                    Add-Issue ("{0} 未声明预期的 .NET Framework 4.8 运行时。" -f $name)
                }
            }
        } catch {
            Add-Issue ("{0}  存在但读取或解析失败。{1}" -f $name, $_.Exception.Message)
        }
    }
}

Add-Line ''
Add-Line '启动过程'
$beforeProcesses = @(foreach ($process in Get-AppProcesses) {
    if (Test-AppProcessRunning $process) { $process }
    else {
        Add-Line ("Windows 仍列出 PID {0}，但该进程已退出或没有活动线程，不计入运行实例。" -f $process.Id)
        $process.Dispose()
    }
})
Add-Line ("试启动前正在运行的小羊便签实例数 {0}" -f $beforeProcesses.Count)
foreach ($process in $beforeProcesses) { Add-ExistingProcess $process }

$startingAt = Get-Date
$beforeLog = Get-AppLogSnapshot
$summary = '没有找到 KimNotes.exe。'
if (!$hasExe) {
    Add-Line '没有 KimNotes.exe。请完整解压 ZIP，把 KimNotes.exe 拖到检测脚本图标上，或将脚本放到 EXE 同一目录后双击。'
} elseif ($issues.Count -gt 0) {
    $summary = '启动前检查发现文件或运行环境问题，未试启动。'
    Add-Line '请根据上面的缺项处理。如果文件缺失或格式异常，请重新完整解压到新目录。'
} elseif ($env:KIMNOTES_DIAGNOSTIC_MODE -eq '--check-only') {
    $summary = '已检查文件和运行环境，未试启动。'
} elseif ($beforeProcesses.Count -gt 0 -and !(Stop-AppProcesses $beforeProcesses)) {
    $summary = '旧版小羊便签仍在运行，未试启动。'
    Add-Line '请在旧版完成输入、处理保存提示，从托盘退出后再运行脚本。'
} else {
    $timer = [Diagnostics.Stopwatch]::StartNew()
    try {
        $launch = [Diagnostics.ProcessStartInfo]::new($exe)
        $launch.WorkingDirectory = $folder
        $launch.UseShellExecute = $true
        $newProcess = [Diagnostics.Process]::Start($launch)
        if ($newProcess) {
            Add-Line ("Windows 返回新进程 PID {0}。" -f $newProcess.Id)
        } else {
            $summary = 'Windows 接收了打开请求，但没有返回新进程。'
            Add-Line $summary
        }
    } catch {
        $summary = 'Windows 未返回新进程。'
        for ($errorInfo = $_.Exception; $errorInfo; $errorInfo = $errorInfo.InnerException) {
            Add-Line ("{0}  HRESULT 0x{1:X8}  {2}" -f $errorInfo.GetType().Name,$errorInfo.HResult,$errorInfo.Message)
            if ($errorInfo -is [ComponentModel.Win32Exception]) {
                $code = $errorInfo.NativeErrorCode
                $summary = "Windows 未能创建进程，错误号 $code。"
                switch ($code) {
                    5 { Add-Line 'Windows 拒绝访问，原因需要结合权限或系统事件确认。' }
                    193 { Add-Line 'Windows 无法识别 EXE 格式，可重新完整解压后复测。' }
                    577 { Add-Line 'Windows 返回映像签名验证错误，可查看下方的 CodeIntegrity 事件。' }
                    1223 { Add-Line '启动请求被取消。若屏幕上出现了系统提示，请一并记录。' }
                    1260 { Add-Line 'Windows 返回策略阻止，可查看下方的 AppLocker 或 CodeIntegrity 事件。' }
                }
            }
        }
    }
    if ($newProcess) {
        try {
            foreach ($checkpoint in 1000,4000,10000) {
                $remaining = [Math]::Max(0, $checkpoint - $timer.ElapsedMilliseconds)
                if ($newProcess.WaitForExit([int]$remaining)) { break }
                $window = Describe-Window $newProcess
                Add-Line ("{0:F1} 秒时 PID {1}：{2}。" -f $timer.Elapsed.TotalSeconds, $newProcess.Id, $window)
            }
            if ($newProcess.HasExited) {
                $exitCode = $newProcess.ExitCode
                $hexCode = '{0:X8}' -f $exitCode
                $summary = "新进程已退出，退出码 $exitCode（0x$hexCode）。"
                Add-Line ("{0:F1} 秒内退出，退出码 {1}（0x{2}）。" -f $timer.Elapsed.TotalSeconds, $exitCode, $hexCode)
                if ($exitMeanings.ContainsKey($hexCode)) { Add-Line ("退出码含义 {0}。" -f $exitMeanings[$hexCode]) }
                if ($exitCode -eq 0) {
                    $remaining = @(Get-AppProcesses | Where-Object { $_.Id -ne $newProcess.Id -and (Test-AppProcessRunning $_) })
                    if ($remaining.Count -gt 0) {
                        Add-Line '试启动进程正常返回，但此时另有小羊便签进程，可能发生了单实例唤回。'
                        foreach ($process in $remaining) { Add-ExistingProcess $process }
                    } else {
                        Add-Line '退出码为 0，目前没有其他小羊便签进程。这种情况下只观测到进程提前退出。'
                    }
                }
                Start-Sleep -Seconds 4
            } else {
                $summary = "10 秒后进程仍在运行，$window。"
                if ($window -eq '未检测到主窗口') {
                    Add-Line '进程仍在运行，可能已驻留托盘，也可能正在等待系统提示。可以检查这两处。'
                }
            }
        } catch {
            $summary = 'Windows 已返回进程，但后续状态读取失败。'
            Add-Line ("监测进程时出错 [{0}] {1}" -f $_.Exception.GetType().Name, $_.Exception.Message)
        } finally { $newProcess.Dispose() }
    }
}

Add-Line ''
Add-Line '检测期间的应用日志'
Add-AppLog $beforeLog (Get-AppLogSnapshot)

Add-Line ''
Add-Line '最近 10 分钟内与小羊便签匹配的 Windows 事件'
$channels = @(
    @{ Name = 'Application'; Id = 33,59,1000,1001,1026 }
    @{ Name = 'Microsoft-Windows-Windows Defender/Operational'; Id = 1116,1117,1121 }
    @{ Name = 'Microsoft-Windows-AppLocker/EXE and DLL'; Id = 8004 }
    @{ Name = 'Microsoft-Windows-CodeIntegrity/Operational'; Id = 3033,3077 }
)
$eventCount = 0
$newEventCount = 0
foreach ($channel in $channels) {
    Add-Line ("--- {0} ---" -f $channel.Name)
    $filter = @{ LogName = $channel.Name; Id = $channel.Id; StartTime = $startingAt.AddMinutes(-10) }
    try {
        $events = @(Get-WinEvent -FilterHashtable $filter -ErrorAction Stop |
            Where-Object {
                $_.Message -match $appFilter -or
                    @($_.Properties | Where-Object { $_.Value -is [string] -and $_.Value -match $appFilter }).Count -gt 0
            } | Select-Object -First 6)
    } catch {
        if ($_.FullyQualifiedErrorId -notlike 'NoMatchingEventsFound,*') {
            Add-Line ("此事件日志读取失败。{0}" -f $_.Exception.Message)
            continue
        }
        $events = @()
    }
    if ($events.Count -eq 0) { Add-Line '没有匹配记录。' }
    foreach ($event in $events) {
        $eventCount++
        $period = if ($event.TimeCreated -ge $startingAt) { $newEventCount++; '检测期间' } else { '试启动前' }
        Add-Line ('{0:HH:mm:ss}  {1}  {2}  {3}' -f $event.TimeCreated,$event.ProviderName,$event.Id,$period)
        if ($event.Message) {
            $event.Message -split '\r?\n' | Select-Object -First 40 | ForEach-Object { Add-Line $_ }
        } else {
            Add-Line '系统未提供事件的可读说明，下面是原始字段值。'
            $event.Properties | Select-Object -First 20 | ForEach-Object { Add-Line ([string]$_.Value) }
        }
        Add-Line ''
    }
}

$result = @(
    '小羊便签启动检测报告 v6'
    "结果  $summary"
    "找到 $eventCount 条相关系统事件，其中 $newEventCount 条发生在本次检测期间。"
    '未见相关事件时，无法仅凭此报告确认安全软件是否拦截。'
    ''
    $lines
) -join [Environment]::NewLine
if ($folder.Length -gt 3) { $result = $result -replace [Regex]::Escape($folder),'[程序目录]' }
if ($env:USERPROFILE) { $result = $result -replace [Regex]::Escape($env:USERPROFILE),'[用户目录]' }
$result = $result -replace '(?im)^([^\r\n]*\b(?:authorization|password|access_token|refresh_token)\s*[:=])[^\r\n]*','$1 [已隐藏]'
$encoding = [Text.UTF8Encoding]::new($true)
$report = Join-Path $folder $reportName
try {
    [IO.File]::WriteAllText($report, $result, $encoding)
} catch {
    $report = Join-Path ([IO.Path]::GetTempPath()) $reportName
    [IO.File]::WriteAllText($report, $result, $encoding)
}
Write-Host "检测报告已保存到 $report"
for ($seconds = 5; $seconds -gt 0; $seconds--) {
    Write-Host -NoNewline ("`r检测完成，{0} 秒后打开报告并关闭检测窗口。" -f $seconds)
    Start-Sleep -Seconds 1
}
Write-Host
try {
    Start-Process -FilePath (Join-Path $env:SystemRoot 'System32\notepad.exe') -ArgumentList ('"' + $report + '"') -ErrorAction Stop
} catch {
    Write-Host '请复制上面的报告路径，在资源管理器中打开。检测窗口将在 10 秒后自动关闭。'
    Start-Sleep -Seconds 10
}
