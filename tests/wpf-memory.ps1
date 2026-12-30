param(
    [Parameter(Mandatory = $true)][string]$Executable,
    [ValidateRange(1,1000)][int]$Rounds = 30,
    [ValidateRange(0,3600)][int]$IdleSeconds = 10,
    [switch]$Software,
    [switch]$DefaultRendering
)
$ErrorActionPreference = 'Stop'
$work = Join-Path ([IO.Path]::GetTempPath()) ('KimNotes-memory-' + [guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $work | Out-Null
try {
    $client = Get-Item -LiteralPath $Executable
    $fx = Join-Path $env:WINDIR 'Microsoft.NET\Framework\v4.0.30319'
    $runner = Join-Path $work 'CloudRegression.exe'
    foreach ($name in @($client.Name, 'Newtonsoft.Json.dll', 'LiteNetLib.dll')) {
        Copy-Item -LiteralPath (Join-Path $client.DirectoryName $name) -Destination $work
    }
    Copy-Item -LiteralPath ($client.FullName + '.config') -Destination ($runner + '.config')
    & "$fx\csc.exe" /nologo /optimize+ /platform:x86 "/out:$runner" "/reference:$($client.FullName)" /reference:System.Xaml.dll /reference:System.Drawing.dll "/reference:$fx\WPF\WindowsBase.dll" "/reference:$fx\WPF\PresentationFramework.dll" "/reference:$fx\WPF\PresentationCore.dll" (Join-Path $PSScriptRoot 'WpfMemoryRegression.cs')
    if ($LASTEXITCODE -ne 0) { throw 'Memory test compilation failed.' }
    $options = @((Join-Path $work 'profile'), $Rounds, $IdleSeconds)
    if ($Software) { $options += '--software-rendering' }
    if ($DefaultRendering) { $options += '--default-rendering' }
    & $runner @options
    if ($LASTEXITCODE -ne 0) { throw "Window lifetime regression failed ($LASTEXITCODE)." }
} finally {
    Remove-Item -LiteralPath $work -Recurse -Force -ErrorAction SilentlyContinue
}
