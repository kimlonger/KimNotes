param([Parameter(Mandatory=$true)][string]$Executable)
$ErrorActionPreference = 'Stop'
$Executable = (Resolve-Path -LiteralPath $Executable).Path
$candidate = [Reflection.Assembly]::LoadFrom($Executable)
$inspect = $candidate.GetType('KimNotes.Windows.Runtime.NotesProcess', $true).GetMethod(
    'InspectRunningVersion', [Reflection.BindingFlags]'NonPublic,Static')
$product = [Diagnostics.FileVersionInfo]::GetVersionInfo($Executable).ProductName
$session = [Diagnostics.Process]::GetCurrentProcess().SessionId
$sid = [Security.Principal.WindowsIdentity]::GetCurrent().User
$temp = Join-Path ([IO.Path]::GetTempPath()) ('KimNotes-legacy-instance-' + [Guid]::NewGuid().ToString('N'))
[IO.Directory]::CreateDirectory($temp) | Out-Null
$previousProfile = $env:KIMNOTES_DATA_DIR
$previousStop = $env:KIMNOTES_FIXTURE_STOP
$compiler = Join-Path ([Runtime.InteropServices.RuntimeEnvironment]::GetRuntimeDirectory()) 'csc.exe'

function New-Fixture([string]$Directory, [string]$Assembly, [string]$Version, [string]$Product) {
    $path = Join-Path $temp $Directory
    [IO.Directory]::CreateDirectory($path) | Out-Null
    $source = Join-Path $path 'Fixture.cs'
    [IO.File]::WriteAllText($source, @"
using System;
using System.IO;
using System.Threading;
using System.Reflection;
[assembly: AssemblyProduct("$Product")]
[assembly: AssemblyVersion("1.4.26.0")]
[assembly: AssemblyFileVersion("$Version")]
class Fixture {
    static void Main() {
        string stop = Environment.GetEnvironmentVariable("KIMNOTES_FIXTURE_STOP");
        for (int i = 0; i < 1000 && !File.Exists(stop); i++) Thread.Sleep(25);
    }
}
"@, [Text.UTF8Encoding]::new($true))
    $built = Join-Path $path ($Assembly + '.exe')
    & $compiler /nologo /target:winexe "/out:$built" $source
    if ($LASTEXITCODE -ne 0) { throw 'Fixture compilation failed.' }
    $image = Join-Path $path 'KimNotes.exe'
    if ($image -ne $built) { Move-Item -LiteralPath $built -Destination $image }
    return $image
}

function Check-Process([string]$Image, [string]$Arguments, [string]$Expected, [switch]$OtherSession, [switch]$OtherUser, [switch]$StartCandidate) {
    $stop = Join-Path $temp ([Guid]::NewGuid().ToString('N') + '.stop')
    $env:KIMNOTES_FIXTURE_STOP = $stop
    $p = Start-Process -FilePath $Image -ArgumentList $Arguments -WindowStyle Hidden -PassThru
    try {
        $testSession = if ($OtherSession) { $session + 1 } else { $session }
        $testUser = if ($OtherUser) { [Security.Principal.SecurityIdentifier]::new('S-1-5-18') } else { $sid }
        $role = $inspect.Invoke($null, [object[]]@($p.PSObject.BaseObject, [int]$testSession, $testUser.PSObject.BaseObject)).ToString()
        if ($role -ne $Expected) { throw "Expected $Expected but found $role for $Image $Arguments" }
        if ($StartCandidate) {
            $env:KIMNOTES_DATA_DIR = Join-Path $temp 'different-test-profile'
            $new = Start-Process -FilePath $Executable -ArgumentList '--startup' -WindowStyle Hidden -PassThru
            try {
                if (-not $new.WaitForExit(10000) -or $new.ExitCode -ne 0 -or $p.HasExited) {
                    throw 'Background startup did not silently leave the old instance running.'
                }
            } finally { $new.Dispose() }
        }
        "PASS $Expected $Arguments"
    } finally {
        [IO.File]::WriteAllText($stop, 'stop')
        if (-not $p.WaitForExit(10000)) { throw 'Isolated fixture did not finish.' }
        $p.Dispose()
    }
}

try {
    $env:KIMNOTES_DATA_DIR = Join-Path $temp 'fixture-profile'
    $old = New-Fixture 'old WPF' 'KimNotes.WpfPreview' '1.4.26.0' $product
    Check-Process $old '--startup' OtherDesktop -StartCandidate
    Check-Process $old '--startup' OtherDesktop -OtherSession
    $current = New-Fixture 'machine WPF' 'KimNotes.WpfPreview' '1.4.26.1' $product
    Check-Process $current '--startup' Ignore
    $legacy = New-Fixture 'old forms' 'KimNotes' '1.4.23.0' $product
    Check-Process $legacy '--startup' LocalWinForms
    Check-Process $legacy '--startup' OtherDesktop -OtherUser
    Check-Process $legacy '--startup' OtherDesktop -OtherSession
    $worker = New-Fixture ('KimNotes/UpdateStaging/' + [guid]::NewGuid().ToString('N') + '/worker') 'KimNotes.WpfPreview' '1.4.26.0' $product
    Check-Process $worker '--apply-installed-update 200 1234567890' Ignore
    Check-Process $worker '--startup' OtherDesktop
    $helper = New-Fixture 'ns-temp/handoff' 'KimNotes.WpfPreview' '1.4.26.0' $product
    Check-Process $helper '--prepare-install "C:\Test install\KimNotes.exe"' Ignore
    Check-Process $helper '--startup' OtherDesktop
    $unrelated = New-Fixture 'unrelated' 'KimNotes' '1.4.26.0' 'Other product'
    Check-Process $unrelated '--startup' Ignore
} finally {
    $env:KIMNOTES_DATA_DIR = $previousProfile
    $env:KIMNOTES_FIXTURE_STOP = $previousStop
}
