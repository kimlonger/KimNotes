param(
    [Parameter(Mandatory = $true)][string]$Executable,
    [string]$InstallTestRoot = [IO.Path]::GetTempPath()
)
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.IO.Compression, System.IO.Compression.FileSystem

$binary = Get-Item -LiteralPath $Executable
$assembly = [Reflection.Assembly]::LoadFrom($binary.FullName)
$flags = [Reflection.BindingFlags]'Static, NonPublic'
$packageType = $assembly.GetType('KimNotes.Windows.Runtime.InstalledUpdatePackage', $true)
$updateType = $assembly.GetType('KimNotes.Windows.Runtime.InstalledUpdate', $true)
$files = [string[]]$packageType.GetField('Files', $flags).GetValue($null)
$installedVersion = $assembly.GetName().Version
$version = [version]::new($installedVersion.Major, $installedVersion.Minor, $installedVersion.Build + 1)
$temp = [IO.Path]::GetFullPath([IO.Path]::GetTempPath())
$root = [IO.Path]::GetFullPath((Join-Path $temp ('KimNotes-update-test-' + [Guid]::NewGuid().ToString('N'))))
if (-not $root.StartsWith($temp, [StringComparison]::OrdinalIgnoreCase)) { throw 'Test path is outside TEMP.' }
$installBase = (Resolve-Path -LiteralPath $InstallTestRoot).ProviderPath.TrimEnd([IO.Path]::DirectorySeparatorChar) + [IO.Path]::DirectorySeparatorChar
$install = [IO.Path]::GetFullPath((Join-Path $installBase ('KimNotes New Install ' + [Guid]::NewGuid().ToString('N'))))
if (-not $install.StartsWith($installBase, [StringComparison]::OrdinalIgnoreCase)) { throw 'Install fixture is outside its test root.' }

function Assert-Update([bool]$Condition, [string]$Message) {
    if (-not $Condition) { throw $Message }
    Write-Output $Message
}

function Invoke-UpdateMethod($Method, [object[]]$Arguments) {
    $values = @($Arguments | ForEach-Object { $_.PSObject.BaseObject })
    $Method.Invoke($null, $values)
}

$oldProfile = $env:KIMNOTES_DATA_DIR
$env:KIMNOTES_DATA_DIR = Join-Path $root 'profile'
try {
    $compile = Join-Path $root 'fixture'
    $releaseFolder = Join-Path $root ('KimNotes-v' + $version)
    $stage = Join-Path $root 'staging'
    foreach ($directory in @($install, $compile, $releaseFolder, $stage)) {
        [IO.Directory]::CreateDirectory($directory) | Out-Null
    }
    $product = [Diagnostics.FileVersionInfo]::GetVersionInfo($binary.FullName).ProductName
    $source = Join-Path $compile 'Fixture.cs'
    $appName = $assembly.GetName().Name
    $newExecutable = Join-Path $compile ($appName + '.exe')
    [IO.File]::WriteAllLines($source, [string[]]@(
        ('[assembly: System.Reflection.AssemblyProduct("{0}")]' -f $product),
        ('[assembly: System.Reflection.AssemblyVersion("{0}.0")]' -f $version),
        'internal static class Fixture {'
        '  private static int Main(string[] args) {'
        '    if (!System.IO.File.Exists("ready")) {'
        '      if (System.IO.File.Exists("hang")) System.Threading.Thread.Sleep(30000);'
        '      return 42;'
        '    }'
        '    if (args.Length != 2 || args[0] != "--confirm-installed-update") return 1;'
        '    string prefix = @"Local\KimNotes-InstalledUpdate-" + args[1];'
        '    using (var initialized = System.Threading.EventWaitHandle.OpenExisting(prefix + "-initialized"))'
        '    using (var accepted = System.Threading.EventWaitHandle.OpenExisting(prefix + "-accepted")) {'
        '      initialized.Set(); return accepted.WaitOne(6000) ? 0 : 2;'
        '    }'
        '  }'
        '}'
    ), [Text.UTF8Encoding]::new($true))
    $csc = Join-Path ([Runtime.InteropServices.RuntimeEnvironment]::GetRuntimeDirectory()) 'csc.exe'
    & $csc /nologo /target:exe "/out:$newExecutable" $source
    if ($LASTEXITCODE -ne 0) { throw 'Could not compile an isolated version fixture.' }
    foreach ($file in $files) {
        if ($file -eq 'KimNotes.exe') {
            [IO.File]::Copy($binary.FullName, (Join-Path $install $file))
            [IO.File]::Copy($newExecutable, (Join-Path $releaseFolder $file))
        } elseif ($file -eq 'KimNotes.exe.config') {
            [IO.File]::WriteAllText((Join-Path $install $file), '<configuration><!-- previous --></configuration>')
            [IO.File]::WriteAllText((Join-Path $releaseFolder $file), '<configuration><!-- updated --></configuration>')
        } else {
            [IO.File]::WriteAllText((Join-Path $install $file), 'previous ' + $file)
            [IO.File]::WriteAllText((Join-Path $releaseFolder $file), 'updated ' + $file)
        }
    }
    $unrelated = Join-Path $install 'keep.txt'
    [IO.File]::WriteAllText($unrelated, 'fixture data')
    [IO.File]::WriteAllText((Join-Path $install 'uninstall.exe'), 'fixture uninstaller')
    $resolve = $updateType.GetMethod('ResolveInstalledExecutable', $flags)
    $actual = Invoke-UpdateMethod $resolve @($install)
    Assert-Update ($actual -eq (Join-Path $install 'KimNotes.exe')) 'A custom installation directory is recognized by the updater.'
    $volumeRoot = [IO.Path]::GetPathRoot($install)
    Assert-Update ($null -eq (Invoke-UpdateMethod $resolve @($volumeRoot))) 'The root of a volume cannot be an installation directory.'
    $before = @{}
    foreach ($file in $files) { $before[$file] = (Get-FileHash -LiteralPath (Join-Path $install $file)).Hash }

    $zip = Join-Path $root ('KimNotes-v' + $version + '.zip')
    [IO.Compression.ZipFile]::CreateFromDirectory($releaseFolder, $zip,
        [IO.Compression.CompressionLevel]::Optimal, $true, [Text.Encoding]::UTF8)
    $digest = (Get-FileHash -LiteralPath $zip).Hash
    $manifest = @{ version = $version.ToString(); file = [IO.Path]::GetFileName($zip);
                   bytes = (Get-Item -LiteralPath $zip).Length; sha256 = $digest } | ConvertTo-Json -Compress
    $parsed = Invoke-UpdateMethod ($packageType.GetMethod('ParseRelease', $flags)) @($manifest, $version)
    Assert-Update ($parsed.Item1 -eq [IO.Path]::GetFileName($zip) -and $parsed.Item3 -eq $digest) 'The current website manifest format identifies the exact ZIP and checksum.'

    $stream = [IO.File]::OpenRead($zip)
    try {
        $verify = $packageType.GetMethod('VerifyArchive', $flags)
        $rejected = $false
        try { $null = Invoke-UpdateMethod $verify @($stream, ('0' * 64)) }
        catch { $rejected = $_.Exception.InnerException -is [IO.InvalidDataException] }
        Assert-Update $rejected 'A bad checksum is rejected before extraction.'
        $null = Invoke-UpdateMethod $verify @($stream, $digest)
        $stream.Position = 0
        $task = Invoke-UpdateMethod ($packageType.GetMethod('ExtractAsync', $flags)) @($stream, $stage, $version, [Threading.CancellationToken]::None)
        $null = $task.GetAwaiter().GetResult()
    }
    finally { $stream.Dispose() }

    $apply = $updateType.GetMethod('ReplacePayload', $flags)
    $confirm = $updateType.GetMethod('ConfirmOrRestore', $flags)
    $guard = [IO.File]::Open((Join-Path $install 'LICENSE'), 'Open', 'Read', 'None')
    try {
        $failed = $false
        try { $null = Invoke-UpdateMethod $apply @($stage, $install) }
        catch { $failed = $_.Exception.InnerException -is [IO.IOException] }
        Assert-Update $failed 'A locked destination file stops the upgrade.'
    }
    finally { $guard.Dispose() }
    foreach ($file in $files) {
        Assert-Update ((Get-FileHash -LiteralPath (Join-Path $install $file)).Hash -eq $before[$file]) "Failed upgrade restores $file."
    }
    foreach ($mode in @('early-exit','hang','ready')) {
        $stage = Join-Path $root $mode
        [IO.Directory]::CreateDirectory($stage) | Out-Null
        $stream = [IO.File]::OpenRead($zip)
        try {
            $task = Invoke-UpdateMethod ($packageType.GetMethod('ExtractAsync', $flags)) @($stream, $stage, $version, [Threading.CancellationToken]::None)
            $null = $task.GetAwaiter().GetResult()
        }
        finally { $stream.Dispose() }
        $added = $apply.Invoke($null, @($stage.PSObject.BaseObject, $install.PSObject.BaseObject))
        $marker = Join-Path $install $mode
        [IO.File]::WriteAllText($marker, '')
        try {
            $failed = $false
            $timeout = if ($mode -eq 'hang') { [TimeSpan]::FromMilliseconds(500) } else { [TimeSpan]::FromSeconds(6) }
            $arguments = [object[]]::new(6)
            $arguments[0] = $stage.PSObject.BaseObject
            $arguments[1] = $install.PSObject.BaseObject
            $arguments[2] = $added.PSObject.BaseObject
            $arguments[3] = $timeout.PSObject.BaseObject
            $arguments[4] = 'Local\KimNotes-TestUpgrade-' + [IO.Path]::GetFileName($root)
            $arguments[5] = $env:KIMNOTES_DATA_DIR
            try { $null = $confirm.Invoke($null, $arguments) }
            catch {
                $failed = $_.Exception.InnerException -is [IO.IOException]
                if (-not $failed) { throw }
            }
            Assert-Update ($failed -eq ($mode -ne 'ready')) "Startup confirmation handles $mode."
            if ($failed) {
                foreach ($file in $files) {
                    Assert-Update ((Get-FileHash -LiteralPath (Join-Path $install $file)).Hash -eq $before[$file]) "Startup $mode restores $file."
                }
            }
        }
        finally { [IO.File]::Delete($marker) }
    }
    foreach ($file in $files) {
        Assert-Update ((Get-FileHash -LiteralPath (Join-Path $install $file)).Hash -eq
            (Get-FileHash -LiteralPath (Join-Path $releaseFolder $file)).Hash) "Successful upgrade replaces $file."
    }
    Assert-Update ([IO.File]::ReadAllText($unrelated) -eq 'fixture data') 'Upgrade preserves files outside the package.'
    Assert-Update (@(Get-ChildItem -LiteralPath $install -Directory -Filter '.kimnotes-update-*').Count -eq 0) 'The upgrade transaction cleans up its staging files.'
}
finally {
    $env:KIMNOTES_DATA_DIR = $oldProfile
    if ([IO.Directory]::Exists($root)) { [IO.Directory]::Delete($root, $true) }
    if ([IO.Directory]::Exists($install)) { [IO.Directory]::Delete($install, $true) }
}
