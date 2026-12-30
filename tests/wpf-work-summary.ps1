param(
    [Parameter(Mandatory = $true)][string]$Executable,
    [string]$RenderDir = ''
)
$ErrorActionPreference = 'Stop'
$candidate = Get-Item -LiteralPath $Executable
$work = Join-Path ([IO.Path]::GetTempPath()) ('KimNotes-work-summary-' + [Guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $work | Out-Null
try {
    foreach ($name in @($candidate.Name, ($candidate.Name + '.config'), 'Newtonsoft.Json.dll', 'LiteNetLib.dll')) {
        Copy-Item -LiteralPath (Join-Path $candidate.DirectoryName $name) -Destination $work
    }
    # Match the client when validating the 32-bit release on a 64-bit desktop.
    $x86 = [Reflection.AssemblyName]::GetAssemblyName($candidate.FullName).ProcessorArchitecture -eq 'X86'
    $platform = if ($x86) { 'x86' } else { 'anycpu' }
    $framework = Join-Path $env:WINDIR 'Microsoft.NET/Framework/v4.0.30319'
    $newtonsoft = Join-Path $work 'Newtonsoft.Json.dll'
    $runner = Join-Path $work 'CloudRegression.exe'
    & (Join-Path $framework 'csc.exe') /nologo /target:exe "/platform:$platform" "/out:$runner" "/reference:$($candidate.FullName)" `
        "/reference:$newtonsoft" /reference:System.Drawing.dll `
        "/reference:$framework/WPF/PresentationFramework.dll" "/reference:$framework/WPF/PresentationCore.dll" `
        "/reference:$framework/WPF/WindowsBase.dll" /reference:System.Xaml.dll /reference:System.Net.Http.dll `
        (Join-Path $PSScriptRoot 'WorkSummaryRegression.cs')
    if ($LASTEXITCODE -ne 0) { throw 'WorkSummary regression compilation failed.' }
    Copy-Item -LiteralPath ($candidate.FullName + '.config') -Destination ($runner + '.config')
    if ($RenderDir) {
        & $runner $work $RenderDir
    } else {
        & $runner $work
    }
    if ($LASTEXITCODE -ne 0) { throw "WorkSummary regression failed. Artifacts: $work" }
} finally {
    Remove-Item -LiteralPath $work -Recurse -Force -ErrorAction SilentlyContinue
}
