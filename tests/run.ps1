param(
    [string]$Executable,
    [string[]]$Suite
)
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
if (!$Executable) {
    $vswhere = Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio\Installer\vswhere.exe'
    $msbuild = & $vswhere -latest -products '*' -requires Microsoft.Component.MSBuild -find 'MSBuild\**\Bin\MSBuild.exe' | Select-Object -First 1
    if (!$msbuild) { throw 'MSBuild was not found.' }
    & $msbuild (Join-Path $root 'KimNotes.sln') /t:Build /p:Configuration=Release /v:minimal /nologo
    if ($LASTEXITCODE -ne 0) { throw 'WPF build failed.' }
    $Executable = Join-Path $root 'desktop\KimNotes.Windows\bin\Release\KimNotes.WpfPreview.exe'
}
$Executable = (Resolve-Path -LiteralPath $Executable).Path
$testShell = 'powershell.exe'
if ([Environment]::Is64BitProcess -and [Reflection.AssemblyName]::GetAssemblyName($Executable).ProcessorArchitecture -eq 'X86') {
    $testShell = Join-Path $env:WINDIR 'SysWOW64\WindowsPowerShell\v1.0\powershell.exe'
}

# Directory-upgrade and installer tests need separate historical binaries or NSIS.
$available = @(
    'run-release-network', 'wpf-account-switch', 'wpf-autosave', 'wpf-capture', 'wpf-catalog-batches',
    'wpf-checklist', 'wpf-history', 'wpf-hotkeys', 'wpf-image-actions', 'wpf-inline-format', 'wpf-installed-update',
    'wpf-legacy-instance', 'wpf-local-history', 'wpf-memory', 'wpf-migration', 'wpf-opacity', 'wpf-placement', 'wpf-preview',
    'wpf-productivity', 'wpf-session-recovery', 'wpf-startup-handoff', 'wpf-todo-scope', 'wpf-transfer', 'wpf-work-summary'
)
if (!$Suite) { $Suite = $available }
$previous = $env:KIMNOTES_DATA_DIR
try {
    foreach ($name in $Suite) {
        if ($name -notin $available) { throw "Unknown suite: $name" }
        $env:KIMNOTES_DATA_DIR = Join-Path ([IO.Path]::GetTempPath()) ('KimNotes-regression-' + [guid]::NewGuid().ToString('N'))
        # A separate STA process keeps WPF singletons and loaded assemblies local to each suite.
        & $testShell -NoProfile -STA -ExecutionPolicy Bypass -File (Join-Path $PSScriptRoot "$name.ps1") -Executable $Executable
        if ($LASTEXITCODE -ne 0) { throw "Regression failed: $name" }
        Write-Output "PASS $name"
    }
} finally {
    $env:KIMNOTES_DATA_DIR = $previous
}
