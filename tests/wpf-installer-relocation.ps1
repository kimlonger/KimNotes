param(
    [Parameter(Mandatory=$true)][string]$Payload,
    [Parameter(Mandatory=$true)][string]$MakeNsis,
    [string]$PreviousPayload
)
$ErrorActionPreference = 'Stop'
$payload = (Resolve-Path -LiteralPath $Payload).Path
$compiler = (Resolve-Path -LiteralPath $MakeNsis).Path
$repo = Split-Path -Parent $PSScriptRoot
$tag = [guid]::NewGuid().ToString('N')
$temp = [IO.Path]::GetFullPath([IO.Path]::GetTempPath()).TrimEnd('\')
$root = Join-Path $temp "KimNotes-Relocation-$tag"
$entry = "Software\Microsoft\Windows\CurrentVersion\Uninstall\KimNotes-Integration-$tag"
$profileBefore = $env:KIMNOTES_DATA_DIR
$setup = Join-Path $root 'KimNotes-Relocation.exe'
$source = Join-Path $root 'Integration.nsi'
$startup = 'KimNotes.WpfPreview'
if ((Test-Path -LiteralPath $root) -or (Test-Path -LiteralPath "HKCU:\$entry")) { throw 'Fixture already exists' }

function Assert-Relocation([bool]$Condition, [string]$Message) {
    if (!$Condition) { throw $Message }
    Write-Output "PASS $Message"
}

function Install-Fixture([string]$Directory) {
    $process = Start-Process -FilePath $setup -ArgumentList "/S /D=$Directory" -Wait -PassThru -WindowStyle Hidden
    try { if ($process.ExitCode -ne 0) { throw "Silent install failed, exit $($process.ExitCode)" } }
    finally { $process.Dispose() }
    if ([Microsoft.Win32.Registry]::GetValue("HKEY_CURRENT_USER\$entry", 'InstallLocation', '') -ne $Directory) {
        throw 'Registration does not point to the new location.'
    }
}

function Confirm-Launch([string]$Directory) {
    $installed = [Microsoft.Win32.Registry]::CurrentUser.OpenSubKey($entry)
    try { $confirm.Invoke($null, @($installed, [IO.Path]::Combine($Directory, 'KimNotes.exe'))) }
    finally { $installed.Dispose() }
}

try {
    $env:KIMNOTES_DATA_DIR = Join-Path $root 'profile'
    $null = [IO.Directory]::CreateDirectory((Join-Path $root 'shell'))
    # Redirect shell folders in the test copy only. The integration build has its own startup key.
    $script = [IO.File]::ReadAllText((Join-Path $repo 'tools\KimNotes-Setup.nsi'))
    $shell = '$TEMP\KimNotes-Relocation-' + $tag + '\shell'
    $hasBom = [BitConverter]::ToString([IO.File]::ReadAllBytes((Join-Path $repo 'tools\KimNotes-Setup.nsi')), 0, 3) -eq 'EF-BB-BF'
    [IO.File]::WriteAllText($source, $script.Replace('$DESKTOP',$shell).Replace('$SMPROGRAMS',$shell), [Text.UTF8Encoding]::new($hasBom))
    $options = @("/DKIMNOTES_TEST_INTEGRATION=$tag", '/DAPP_VERSION=1.4.26', "/DAPP_ICON=$repo\小羊.ico", "/DOUTPUT_FILE=$setup", "/DPAYLOAD_DIR=$payload", $source)
    $expanded = & $compiler /PPO @options
    # MUI emits BM_SETCHECK with BST_CHECKED for the finish-page launch checkbox.
    Assert-Relocation ($LASTEXITCODE -eq 0 -and ($expanded -match '^SendMessage \$mui\.FinishPage\.Run (0x00F1|241) 1 0$').Count -gt 0) 'Launch is checked by default.'
    & $compiler /V2 @options
    if ($LASTEXITCODE) { throw 'NSIS integration build failed' }
    $assembly = [Reflection.Assembly]::LoadFrom((Join-Path $payload 'KimNotes.exe'))
    $confirm = $assembly.GetType('KimNotes.Windows.Runtime.InstalledUpdate', $true).GetMethod('CompleteRelocation',[Reflection.BindingFlags]'Static,NonPublic')
    $a = Join-Path $root 'A old'
    $b = Join-Path $root 'B moved'
    $c = Join-Path $root 'C 新目录'
    $d = Join-Path $root 'D'
    Install-Fixture $a
    $package = $assembly.GetType('KimNotes.Windows.Runtime.InstalledUpdatePackage', $true)
    $worker = $package.GetField('WorkerFiles', [Reflection.BindingFlags]'Static,NonPublic').GetValue($null)
    $handoff = [regex]::Match(($expanded -join "`n"), '(?ms)^Function RequestInstalledAppExit$.*?^FunctionEnd$').Value
    $runtimeFiles = @($handoff -split "`n" | ForEach-Object {
        if ($_ -match '^File "(.+)"$') { [IO.Path]::GetFileName($Matches[1]) }
    })
    Assert-Relocation (!(Compare-Object $worker $runtimeFiles -CaseSensitive)) 'Setup handoff and online updates use the same worker files.'
    $expected = $package.GetField('Files', [Reflection.BindingFlags]'Static,NonPublic').GetValue($null)
    $installed = (Get-ChildItem -LiteralPath $a -File -Force).Name
    Assert-Relocation (!(Compare-Object (@($expected) + 'uninstall.exe') $installed -CaseSensitive)) 'Setup and online updates install the same application files.'
    $registration = [Microsoft.Win32.Registry]::CurrentUser.OpenSubKey($entry,$true)
    $run = $registration.CreateSubKey('TestRun')
    Install-Fixture $a
    Assert-Relocation ($null -eq $registration.OpenSubKey('PreviousInstallations')) 'Same-directory install queues nothing.'
    if ($PreviousPayload) {
        foreach ($file in (Get-ChildItem -LiteralPath $payload -File)) {
            Copy-Item -LiteralPath (Join-Path $PreviousPayload $file.Name) -Destination $a -Force
        }
        Assert-Relocation ((Get-FileHash "$a\KimNotes.exe").Hash -eq (Get-FileHash "$PreviousPayload\KimNotes.exe").Hash) 'Old program files are in place before relocation.'
    }
    $run.SetValue($startup, ('"' + $a + '\KimNotes.exe" --startup'))
    $null = [IO.Directory]::CreateDirectory("$a\notes")
    $userFiles = @('notes\one.rtf','todos.json','todos.json.bak','custom.png','LICENSE')
    foreach ($file in $userFiles) { [IO.File]::WriteAllText("$a\$file", 'user content') }
    Install-Fixture $b
    $pending = $registration.OpenSubKey('PreviousInstallations')
    Assert-Relocation ($pending.ValueCount -eq 1 -and (Test-Path "$a\KimNotes.exe")) 'Deferring first launch retains the previous app.'
    Assert-Relocation ((Get-FileHash "$b\KimNotes.exe").Hash -eq (Get-FileHash "$payload\KimNotes.exe").Hash) 'New location contains this build.'
    Assert-Relocation ($run.GetValue($startup) -eq ('"' + $b + '\KimNotes.exe" --startup')) 'Startup follows the new install.'
    Confirm-Launch $payload
    Assert-Relocation ($pending.ValueCount -eq 1 -and (Test-Path "$a\KimNotes.exe")) 'A portable launch cannot trigger cleanup.'
    $run.DeleteValue($startup)
    Install-Fixture $c
    Assert-Relocation ($pending.ValueCount -eq 2 -and $null -eq $run.GetValue($startup)) 'Two unlaunched moves are tracked and startup stays disabled.'
    $lock = [IO.File]::Open("$a\LiteNetLib.dll", 'Open', 'Read', 'None')
    try { Confirm-Launch $c } finally { $lock.Dispose() }
    Assert-Relocation ((Test-Path "$a\KimNotes.exe") -and (Test-Path "$a\uninstall.exe") -and $pending.ValueCount -eq 1) 'A locked file postpones cleanup without breaking the old app.'
    Assert-Relocation (!(Test-Path $b)) 'An empty previous program directory is removed.'
    Confirm-Launch $c
    Assert-Relocation ($pending.ValueCount -eq 0 -and !(Test-Path "$a\KimNotes.exe") -and !(Test-Path "$a\uninstall.exe")) 'Next confirmed launch cleans the registered old program.'
    foreach ($file in $userFiles) {
        Assert-Relocation ([IO.File]::ReadAllText("$a\$file") -eq 'user content') "Preserved $file"
    }
    $run.SetValue($startup, '"C:\other\KimNotes.exe" --startup')
    Install-Fixture $d
    Install-Fixture $c
    Assert-Relocation ($pending.ValueCount -eq 1 -and $null -eq $pending.GetValue($c)) 'Moving back never queues the active directory.'
    Assert-Relocation ($run.GetValue($startup) -eq '"C:\other\KimNotes.exe" --startup') 'An unrelated startup entry is unchanged.'
    [IO.File]::SetLastWriteTimeUtc("$d\KimNotes.exe", [DateTime]::UtcNow.AddDays(-21))
    Confirm-Launch $c
    Assert-Relocation ((Test-Path "$d\KimNotes.exe") -and $pending.ValueCount -eq 0) 'Reusing an old path invalidates the pending cleanup.'
    $registration.SetValue('UninstallString', '"C:\other\uninstall.exe"')
    Install-Fixture $b
    Confirm-Launch $b
    Assert-Relocation ((Test-Path "$c\KimNotes.exe") -and (Test-Path "$b\KimNotes.exe")) 'Mismatched installer ownership preserves both locations.'
}
finally {
    foreach ($key in @($pending, $run, $registration)) { if ($null -ne $key) { $key.Dispose() } }
    $env:KIMNOTES_DATA_DIR = $profileBefore
    if ($entry -match '^Software\\Microsoft\\Windows\\CurrentVersion\\Uninstall\\KimNotes-Integration-[0-9a-f]{32}$') {
        [Microsoft.Win32.Registry]::CurrentUser.DeleteSubKeyTree($entry, $false)
    }
    if ((Test-Path -LiteralPath $root) -and (Resolve-Path -LiteralPath $root).Path -eq "$temp\KimNotes-Relocation-$tag") {
        Remove-Item -LiteralPath $root -Force -Recurse
    }
}
