param(
    [Parameter(Mandatory = $true)][string]$Executable,
    [ValidateSet('Suite', 'Foreground', 'Background', 'Hold', 'Install')][string]$Mode = 'Suite',
    [string]$DataDirectory,
    [string]$Result,
    [string]$MachineName,
    [string]$LegacyRoot,
    [string]$Target
)

$ErrorActionPreference = 'Stop'
if ($PSVersionTable.PSEdition -ne 'Desktop' -or [Threading.Thread]::CurrentThread.ApartmentState -ne 'STA') {
    throw 'Run with Windows PowerShell -STA.'
}
$Executable = (Resolve-Path -LiteralPath $Executable).Path

if ($Mode -ne 'Suite') {
    if (-not $DataDirectory -or -not $Result -or -not $LegacyRoot -or $MachineName -notmatch '^Global\\KimNotes-Handoff-Test-[0-9a-f]{32}$') {
        throw 'A worker needs an isolated machine name, legacy profile and result path.'
    }
    $env:KIMNOTES_DATA_DIR = $DataDirectory
    Add-Type -AssemblyName WindowsBase
    $dispatcher = [Windows.Threading.Dispatcher]::CurrentDispatcher
    $assembly = [Reflection.Assembly]::LoadFrom($Executable)
    $type = $assembly.GetType('KimNotes.Windows.Runtime.DesktopInstance', $true)
    $flags = [Reflection.BindingFlags]'Instance, NonPublic, Public'
    if ($Mode -eq 'Install') {
        $close = $type.GetMethod('TryCloseForInstall', [Reflection.BindingFlags]'Static, NonPublic', $null,
            [Type[]]@([string], [string], [string]), $null)
        $ok = $close.Invoke($null, @($Target, $MachineName, $LegacyRoot))
        [IO.File]::WriteAllText($Result, (@{ Closed = $ok } | ConvertTo-Json -Compress))
        return
    }
    $constructor = $type.GetConstructor($flags, $null, [Type[]]@($dispatcher.GetType(), [bool], [string], [string]), $null)
    $instance = $constructor.Invoke([object[]]@($dispatcher, ($Mode -ne 'Background'), $MachineName, $LegacyRoot))
    try {
        if ($Mode -eq 'Hold') {
            $recall = [Action]{ [IO.File]::WriteAllText((Join-Path $DataDirectory 'legacy-recalled'), 'recalled') }
            $replace = [Func[Func[bool],bool]]{ param($permission)
                [IO.File]::WriteAllText((Join-Path $DataDirectory 'owner-replace-received'), 'requested')
                return $permission.Invoke()
            }
            $type.GetEvent('ActivateRequested', $flags).GetAddMethod($true).Invoke($instance, @($recall))
            $type.GetEvent('ReplaceRequested', $flags).GetAddMethod($true).Invoke($instance, @($replace))
        }
        $outcome = @{
            Primary = [bool]$type.GetProperty('IsPrimary', $flags).GetValue($instance)
            Message = $type.GetProperty('StartupMessage', $flags).GetValue($instance)
            PreviousSaved = [IO.File]::Exists((Join-Path $DataDirectory 'saved-before-exit'))
        }
        [IO.File]::WriteAllText($Result, ($outcome | ConvertTo-Json -Compress))
        if ($Mode -eq 'Hold' -and $outcome.Primary) {
            $deadline = [Diagnostics.Stopwatch]::StartNew()
            while (-not [IO.File]::Exists((Join-Path $DataDirectory 'stop-owner')) -and $deadline.Elapsed.TotalSeconds -lt 30) {
                $dispatcher.Invoke([Windows.Threading.DispatcherPriority]::ApplicationIdle, [Action]{})
                Start-Sleep -Milliseconds 25
            }
        }
    }
    finally { ([IDisposable]$instance).Dispose() }
    return
}

$temporaryBase = [IO.Path]::GetFullPath([IO.Path]::GetTempPath())
$root = [IO.Path]::GetFullPath((Join-Path $temporaryBase ('KimNotes-wpf-handoff-' + [Guid]::NewGuid().ToString('N'))))
if (-not $root.StartsWith($temporaryBase, [StringComparison]::OrdinalIgnoreCase)) {
    throw 'The isolated test directory must be inside the Windows temporary directory.'
}
$workers = [Collections.Generic.List[Diagnostics.Process]]::new()
[IO.Directory]::CreateDirectory($root) | Out-Null
$MachineName = 'Global\KimNotes-Handoff-Test-' + [Guid]::NewGuid().ToString('N')
$LegacyRoot = Join-Path $root 'legacy-default'
[IO.Directory]::CreateDirectory($LegacyRoot) | Out-Null

function New-Fixture([string]$Name, [version]$Version, [string]$Product, [switch]$Packaged, [version]$FileVersion = $Version) {
    $folder = Join-Path $root $Name
    [IO.Directory]::CreateDirectory($folder) | Out-Null
    $image = Join-Path $folder 'KimNotes.WpfPreview.exe'
    $attributes = Join-Path $folder 'AssemblyInfo.cs'
    [IO.File]::WriteAllLines($attributes, [string[]]@(
        ('[assembly: System.Reflection.AssemblyProduct("{0}")]' -f $Product),
        ('[assembly: System.Reflection.AssemblyTitle("{0}")]' -f $Product),
        ('[assembly: System.Reflection.AssemblyVersion("{0}")]' -f $Version),
        ('[assembly: System.Reflection.AssemblyFileVersion("{0}")]' -f $FileVersion)
    ), [Text.UTF8Encoding]::new($true))
    $compiler = Join-Path ([Runtime.InteropServices.RuntimeEnvironment]::GetRuntimeDirectory()) 'csc.exe'
    $compilation = & $compiler /nologo /target:exe "/out:$image" $attributes (Join-Path $PSScriptRoot 'StartupHandoffOwner.cs')
    if ($LASTEXITCODE -ne 0) { throw "Fixture compilation failed. $compilation" }
    if ($Packaged) {
        $packagedImage = Join-Path $folder 'KimNotes.exe'
        Move-Item -LiteralPath $image -Destination $packagedImage
        return $packagedImage
    }
    return $image
}

function Copy-Candidate([string]$Path) {
    $folder = Split-Path -Parent $Path
    [IO.Directory]::CreateDirectory($folder) | Out-Null
    Copy-Item -LiteralPath $Executable -Destination $Path
    Copy-Item -LiteralPath ($Executable + '.config') -Destination ($Path + '.config')
    foreach ($dependency in @('Newtonsoft.Json.dll', 'LiteNetLib.dll')) {
        Copy-Item -LiteralPath (Join-Path (Split-Path -Parent $Executable) $dependency) -Destination $folder
    }
}

function Start-Worker([string]$Mode, [string]$ProfileName, [string]$Fixture, [string]$CandidatePath = $Executable,
    [switch]$LegacyProtocol, [string]$TargetPath) {
    $profile = Join-Path $root $ProfileName
    [IO.Directory]::CreateDirectory($profile) | Out-Null
    $output = Join-Path $profile ($Mode + '.result')
    $errors = Join-Path $profile ($Mode + '.stderr')
    if ($Fixture) {
        $program = $Fixture
        $channel = if ($LegacyProtocol) { 'profile' } else { $MachineName }
        $arguments = '{0} "{1}" "{2}" "{3}"' -f $Mode, $profile, $output, $channel
    }
    else {
        $program = Join-Path $PSHOME 'powershell.exe'
        $arguments = '-NoProfile -NonInteractive -Sta -File "{0}" -Executable "{1}" -Mode {2} -DataDirectory "{3}" -Result "{4}" -MachineName "{5}" -LegacyRoot "{6}"' -f
            $PSCommandPath, $CandidatePath, $Mode, $profile, $output, $MachineName, $LegacyRoot
        if ($TargetPath) { $arguments += ' -Target "{0}"' -f $TargetPath }
    }
    $process = Start-Process -FilePath $program -ArgumentList $arguments -WindowStyle Hidden -RedirectStandardError $errors -PassThru
    $null = $process.Handle
    $workers.Add($process)
    return @{ Mode = $Mode; Process = $process; Profile = $profile; Output = $output; Errors = $errors }
}

function Wait-Marker($Worker, [string]$Marker = $Worker.Output) {
    $deadline = [Diagnostics.Stopwatch]::StartNew()
    while (-not [IO.File]::Exists($Marker) -and -not $Worker.Process.HasExited -and $deadline.Elapsed.TotalSeconds -lt 12) {
        Start-Sleep -Milliseconds 20
    }
    if (-not [IO.File]::Exists($Marker)) { throw "$($Worker.Mode) failed to create $Marker. $(Get-Content -LiteralPath $Worker.Errors -Raw)" }
}

function Wait-Exit($Worker) {
    if (-not $Worker.Process.WaitForExit(25000)) { throw "$($Worker.Mode) handoff worker did not exit." }
    if ($Worker.Process.ExitCode -ne 0) {
        throw "$($Worker.Mode) worker exited with code $($Worker.Process.ExitCode). $(Get-Content -LiteralPath $Worker.Errors -Raw)"
    }
}

function Get-Outcome($Worker) {
    Wait-Exit $Worker
    return Get-Content -LiteralPath $Worker.Output -Raw -Encoding UTF8 | ConvertFrom-Json
}

function Stop-Owner($Worker) {
    [IO.File]::WriteAllText((Join-Path $Worker.Profile 'stop-owner'), 'stop')
    Wait-Exit $Worker
}

function Invoke-InstallerExit([string]$Candidate, [string]$Target, [string]$Profile) {
    $worker = Start-Worker 'Install' ([IO.Path]::GetFileName($Profile)) -CandidatePath $Candidate -TargetPath $Target
    if ((Get-Outcome $worker).Closed) { return 0 }
    return 1
}

function Assert-Handoff([bool]$Condition, [string]$Message) {
    if (-not $Condition) { throw $Message }
    Write-Output $Message
}

try {
    $version = [Reflection.AssemblyName]::GetAssemblyName($Executable).Version
    $build = [Diagnostics.FileVersionInfo]::GetVersionInfo($Executable)
    $product = $build.ProductName
    $fileVersion = [version]::new($build.FileMajorPart, $build.FileMinorPart, $build.FileBuildPart, $build.FilePrivatePart)
    if (-not $product) { throw 'The candidate executable must supply the product identity.' }
    $older = New-Fixture 'older-image' ([version]'1.4.23.0') $product
    $same = New-Fixture 'same-image' $version $product -FileVersion $fileVersion
    $samePackage = New-Fixture 'old package' $version $product -Packaged -FileVersion $fileVersion
    $newer = New-Fixture 'newer-image' ([version]::new($version.Major + 1, 0, 0, 0)) $product
    $newerFile = [version]::new($fileVersion.Major, $fileVersion.Minor, $fileVersion.Build, $fileVersion.Revision + 1)
    $newerRevision = New-Fixture 'newer-file-revision' $version $product -FileVersion $newerFile
    $olderRevision = New-Fixture 'older-file-revision' $version $product -FileVersion ([version]'0.0.0.1')
    $unrelated = New-Fixture 'unrelated-image' ([version]'1.4.23.0') 'Unrelated fixture'

    $candidate = [Reflection.Assembly]::LoadFrom($Executable)
    $settingsType = $candidate.GetType('KimNotes.Windows.Runtime.DesktopSettings', $true)
    $startupCommand = $settingsType.GetMethod('UpdatedStartupCommand', [Reflection.BindingFlags]'Static, NonPublic')
    function Get-StartupCommand([string]$Current, [string]$CandidatePath, [bool]$Manual) {
        $startupCommand.Invoke($null, @($Current.PSObject.BaseObject, $CandidatePath.PSObject.BaseObject, $Manual))
    }
    $packagePath = Join-Path $root 'new package/KimNotes.exe'
    $devPath = Join-Path $root 'dev/KimNotes.WpfPreview.exe'
    Copy-Candidate $packagePath
    Copy-Candidate $devPath
    $instanceType = $candidate.GetType('KimNotes.Windows.Runtime.DesktopInstance', $true)
    $machineConstant = $instanceType.GetField('MachineInstanceName', [Reflection.BindingFlags]'Static, NonPublic')
    function Uses-MachineName($Method) {
        $il = $Method.GetMethodBody().GetILAsByteArray()
        for ($i = 0; $i + 4 -lt $il.Length; $i++) {
            if ($il[$i] -ne [Reflection.Emit.OpCodes]::Ldstr.Value -or $il[$i + 4] -ne 0x70) { continue }
            if ($Method.Module.ResolveString([BitConverter]::ToInt32($il, $i + 1)) -ceq $machineConstant.GetRawConstantValue()) { return $true }
        }
        return $false
    }
    Add-Type -AssemblyName WindowsBase
    $productionStartup = $instanceType.GetConstructor([Reflection.BindingFlags]'Instance, NonPublic', $null,
        [Type[]]@([Windows.Threading.Dispatcher], [bool]), $null)
    $productionInstall = $instanceType.GetMethod('TryCloseForInstall', [Reflection.BindingFlags]'Static, NonPublic', $null,
        [Type[]]@([string]), $null)
    Assert-Handoff ($machineConstant.IsLiteral -and $machineConstant.GetRawConstantValue() -ceq 'Global\KimNotesWpf-Desktop' -and
        (Uses-MachineName $productionStartup) -and (Uses-MachineName $productionInstall)) `
        'Every production profile uses the fixed Windows machine-wide mutex name.'
    $replaceSameVersion = $instanceType.GetMethod('ShouldReplaceSameVersion', [Reflection.BindingFlags]'Static, NonPublic')
    function Should-ReplaceSameVersion([string]$LaunchPath, [string]$OwnerPath) {
        $replaceSameVersion.Invoke($null, @($LaunchPath.PSObject.BaseObject, $OwnerPath.PSObject.BaseObject))
    }
    $samePackagePath = Join-Path $root 'new package/../NEW PACKAGE/KIMNOTES.EXE'
    Assert-Handoff ((Should-ReplaceSameVersion $packagePath $samePackage) -and
        -not (Should-ReplaceSameVersion $packagePath $samePackagePath) -and
        -not (Should-ReplaceSameVersion $devPath $same)) `
        'A same-version replacement requires a packaged executable at a different normalized path.'
    $desired = '"' + $packagePath + '" --startup'
    $oldCommand = '"' + $older + '"'
    $oldWithFlag = $oldCommand + ' --startup'
    Assert-Handoff ((Get-StartupCommand $oldCommand $packagePath $true) -ceq $desired -and
        (Get-StartupCommand $oldWithFlag $packagePath $true) -ceq $desired -and
        (Get-StartupCommand ('"' + $samePackage + '" --startup') $packagePath $true) -ceq $desired -and
        (Get-StartupCommand $null $packagePath $true) -ceq $desired) `
        'A manual packaged launch registers the new startup path after upgrade, at the same version, or when it was missing.'
    Assert-Handoff ($null -eq (Get-StartupCommand $oldCommand $packagePath $false) -and
        $null -eq (Get-StartupCommand $oldCommand $same $true) -and
        $null -eq (Get-StartupCommand $null $packagePath $false) -and
        $null -eq (Get-StartupCommand $null $same $true) -and
        $null -eq (Get-StartupCommand ('"' + $newer + '"') $packagePath $true) -and
        $null -eq (Get-StartupCommand ('"' + $unrelated + '"') $packagePath $true)) `
        'Background and Dev launches do not add or move startup entries, and existing newer or unrelated targets are kept.'
    $missingPackage = Join-Path $root 'moved old package/KimNotes.exe'
    Assert-Handoff ((Get-StartupCommand ('"' + $missingPackage + '"') $packagePath $true) -ceq $desired -and
        (Get-StartupCommand ('"' + $packagePath + '"') $packagePath $false) -ceq $desired -and
        $null -eq (Get-StartupCommand $desired $packagePath $true)) `
        'A moved package is repaired, bare same-path commands get the startup flag, and up-to-date commands are left alone.'

    $owner = Start-Worker 'Accept' 'accept' $older
    Wait-Marker $owner
    $replacement = Get-Outcome (Start-Worker 'Foreground' 'accept-new-directory')
    Wait-Exit $owner
    Assert-Handoff ($replacement.Primary -and -not $replacement.Message -and [IO.File]::Exists((Join-Path $owner.Profile 'saved-before-exit'))) `
        'An update in another data directory takes ownership after the older build saves and exits.'

    $owner = Start-Worker 'Accept' 'same-portable' $samePackage
    Wait-Marker $owner
    $replacement = Get-Outcome (Start-Worker 'Foreground' 'same-portable' -CandidatePath $packagePath)
    Assert-Handoff ($replacement.Primary -and -not $replacement.Message -and $replacement.PreviousSaved) `
        'Opening a same-version portable package from a new directory takes ownership after the old instance saves.'
    Wait-Exit $owner

    $owner = Start-Worker 'Refuse' 'same-portable-refuse' $samePackage
    Wait-Marker $owner
    $attempted = Join-Path $owner.Profile 'replace-requested'
    $background = Get-Outcome (Start-Worker 'Background' 'same-portable-refuse' -CandidatePath $packagePath)
    Assert-Handoff (-not $background.Primary -and -not $background.Message -and -not [IO.File]::Exists($attempted)) `
        'A Windows startup launch cannot replace a running same-version package from another directory.'
    $blocked = Get-Outcome (Start-Worker 'Foreground' 'same-portable-refuse' -CandidatePath $packagePath)
    Assert-Handoff (-not $blocked.Primary -and $blocked.Message -and -not $blocked.PreviousSaved -and
        [IO.File]::Exists($attempted) -and -not $owner.Process.HasExited) `
        'A same-version portable package leaves the previous instance running when it refuses to save and exit.'
    Stop-Owner $owner

    $owner = Start-Worker 'Refuse' 'refuse' $older
    Wait-Marker $owner
    $background = Get-Outcome (Start-Worker 'Background' 'refuse')
    $attempted = Join-Path $owner.Profile 'replace-requested'
    Assert-Handoff (-not $background.Primary -and -not $background.Message -and -not [IO.File]::Exists($attempted)) `
        'A background launch leaves the running instance alone.'

    $otherProfile = Get-Outcome (Start-Worker 'Background' 'separate')
    Assert-Handoff (-not $otherProfile.Primary -and -not $otherProfile.Message -and -not [IO.File]::Exists($attempted) -and
        -not [IO.File]::Exists((Join-Path $owner.Profile 'recalled'))) 'A second data directory cannot start in parallel or interrupt the running app at logon.'

    $blocked = Get-Outcome (Start-Worker 'Foreground' 'refuse')
    Assert-Handoff (-not $blocked.Primary -and $blocked.Message -and -not $blocked.PreviousSaved -and
        [IO.File]::Exists($attempted) -and -not $owner.Process.HasExited) `
        'An older build that cannot save stays running and the update asks the user to retry.'
    Stop-Owner $owner
    $afterExit = Get-Outcome (Start-Worker 'Foreground' 'refuse')
    Assert-Handoff ($afterExit.Primary -and -not $afterExit.Message) `
        'After normal exit, retrying the update starts without the handoff warning.'

    $owner = Start-Worker 'Hold' 'actual-primary'
    Wait-Marker $owner
    Assert-Handoff ((Get-Content -LiteralPath $owner.Output -Raw | ConvertFrom-Json).Primary) 'The isolated candidate holds the machine mutex.'
    $oldClient = Start-Worker 'OldClientRequest' 'actual-primary' $older -LegacyProtocol
    Wait-Exit $oldClient
    Wait-Marker $owner (Join-Path $owner.Profile 'legacy-recalled')
    Assert-Handoff (-not [IO.File]::Exists((Join-Path $owner.Profile 'owner-replace-received')) -and -not $owner.Process.HasExited) `
        'The old directory protocol recalls a newer build but cannot ask it to exit.'
    $second = Get-Outcome (Start-Worker 'Background' 'other-candidate-profile')
    Assert-Handoff (-not $second.Primary -and -not $second.Message -and -not $owner.Process.HasExited) `
        'Two actual candidate instance managers with different data directories cannot both become primary.'
    Stop-Owner $owner

    $owner = Start-Worker 'Accept' 'upgrade-file-revision' $olderRevision
    Wait-Marker $owner
    $revisionUpgrade = Get-Outcome (Start-Worker 'Foreground' 'upgrade-file-revision' -CandidatePath $devPath)
    Wait-Exit $owner
    Assert-Handoff ($revisionUpgrade.Primary -and $revisionUpgrade.PreviousSaved -and -not $revisionUpgrade.Message) `
        'With equal assembly versions a newer file revision takes over after the older owner saves.'

    foreach ($legacyCase in @(
        @{ Owner = 'legacy-default'; Candidate = 'old-default-new-profile' },
        @{ Owner = 'old-current-profile'; Candidate = 'old-current-profile' }
    )) {
        $owner = Start-Worker 'Refuse' $legacyCase.Owner $older -LegacyProtocol
        Wait-Marker $owner
        $background = Get-Outcome (Start-Worker 'Background' $legacyCase.Candidate)
        $attempted = Join-Path $owner.Profile 'replace-requested'
        Assert-Handoff (-not $background.Primary -and -not $background.Message -and -not [IO.File]::Exists($attempted) -and
            -not [IO.File]::Exists((Join-Path $owner.Profile 'recalled'))) "Startup leaves legacy profile $($legacyCase.Owner) undisturbed."
        $blocked = Get-Outcome (Start-Worker 'Foreground' $legacyCase.Candidate)
        Assert-Handoff (-not $blocked.Primary -and $blocked.Message -and [IO.File]::Exists($attempted) -and -not $owner.Process.HasExited) `
            "A legacy owner in $($legacyCase.Owner) that refuses to save prevents a second window."
        Stop-Owner $owner
    }

    $owner = Start-Worker 'Unresponsive' 'unresponsive' $older
    Wait-Marker $owner
    $blocked = Get-Outcome (Start-Worker 'Foreground' 'unresponsive')
    Assert-Handoff (-not $blocked.Primary -and $blocked.Message -and -not $blocked.PreviousSaved -and
        [IO.File]::Exists((Join-Path $owner.Profile 'replace-requested')) -and -not $owner.Process.HasExited) `
        'An older build that ignores the request stays running after the handoff timeout.'
    Stop-Owner $owner

    $owner = Start-Worker 'Legacy' 'legacy' $samePackage
    Wait-Marker $owner
    $legacy = Get-Outcome (Start-Worker 'Foreground' 'legacy' -CandidatePath $packagePath)
    Assert-Handoff (-not $legacy.Primary -and $legacy.Message -and -not $owner.Process.HasExited) `
        'A release without handoff support stays running and the update asks for a normal exit.'
    Stop-Owner $owner

    foreach ($running in @(
        @{ Name = 'same'; Image = $same; Candidate = $devPath },
        @{ Name = 'newer'; Image = $newer; Candidate = $packagePath },
        @{ Name = 'newer-revision'; Image = $newerRevision; Candidate = $packagePath }
    )) {
        $owner = Start-Worker 'Refuse' $running.Name $running.Image
        Wait-Marker $owner
        $observed = Get-Outcome (Start-Worker 'Foreground' $running.Name -CandidatePath $running.Candidate)
        Wait-Marker $owner (Join-Path $owner.Profile 'recalled')
        Assert-Handoff (-not $observed.Primary -and -not $observed.Message -and -not $owner.Process.HasExited -and
            -not [IO.File]::Exists((Join-Path $owner.Profile 'replace-requested'))) "A $($running.Name)-version owner is recalled and stays running."
        Stop-Owner $owner
    }

    $owner = Start-Worker 'AcceptSlowExit' 'install-close' $samePackage
    Wait-Marker $owner
    $result = Invoke-InstallerExit $packagePath $samePackage $owner.Profile
    Assert-Handoff ($result -eq 0 -and $owner.Process.HasExited -and
        [IO.File]::Exists((Join-Path $owner.Profile 'saved-before-exit'))) `
        'The installer helper waits for the exact installed app to save and exit.'
    Wait-Exit $owner
    $result = Invoke-InstallerExit $packagePath $samePackage $owner.Profile
    Assert-Handoff ($result -eq 0 -and -not [IO.File]::Exists((Join-Path $owner.Profile 'config.txt'))) `
        'The installer helper succeeds for a stopped app without starting another instance.'

    $owner = Start-Worker 'Accept' 'install-other-path' $samePackage
    Wait-Marker $owner
    $result = Invoke-InstallerExit $packagePath $packagePath $owner.Profile
    Assert-Handoff ($result -eq 1 -and -not $owner.Process.HasExited -and
        -not [IO.File]::Exists((Join-Path $owner.Profile 'replace-requested'))) `
        'The installer helper leaves an app from a different path running.'
    Stop-Owner $owner

    foreach ($ownerMode in @('Refuse', 'Unresponsive')) {
        $owner = Start-Worker $ownerMode ('install-' + $ownerMode) $samePackage -LegacyProtocol:($ownerMode -eq 'Refuse')
        Wait-Marker $owner
        $result = Invoke-InstallerExit $packagePath $samePackage $owner.Profile
        Assert-Handoff ($result -eq 1 -and -not $owner.Process.HasExited -and
            [IO.File]::Exists((Join-Path $owner.Profile 'replace-requested')) -and
            -not [IO.File]::Exists((Join-Path $owner.Profile 'saved-before-exit'))) `
            "The installer helper reports failure and preserves the app when the owner is $ownerMode."
        Stop-Owner $owner
    }

    $owner = Start-Worker 'Legacy' 'unrelated' $unrelated
    Wait-Marker $owner
    $protected = Get-Outcome (Start-Worker 'Foreground' 'unrelated')
    Assert-Handoff (-not $protected.Primary -and $protected.Message -and -not $owner.Process.HasExited) `
        'A mutex owner without the app product identity stays running.'
    Stop-Owner $owner
}
finally {
    foreach ($process in $workers) {
        if (-not $process.HasExited) { $process.Kill(); $process.WaitForExit() }
        $process.Dispose()
    }
    if ([IO.Directory]::Exists($root)) { [IO.Directory]::Delete($root, $true) }
}
