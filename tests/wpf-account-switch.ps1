param([Parameter(Mandatory = $true)][string]$Executable)
$ErrorActionPreference = 'Stop'
$candidate = Get-Item -LiteralPath $Executable
$work = Join-Path ([IO.Path]::GetTempPath()) ('KimNotes-account-switch-' + [IO.Path]::GetRandomFileName())
New-Item -ItemType Directory -Path $work | Out-Null
foreach ($name in @($candidate.Name, ($candidate.Name + '.config'), 'Newtonsoft.Json.dll', 'LiteNetLib.dll')) {
    Copy-Item -LiteralPath (Join-Path $candidate.DirectoryName $name) -Destination $work
}
$framework = Join-Path $env:WINDIR 'Microsoft.NET/Framework64/v4.0.30319'
$runner = Join-Path $work 'CloudRegression.exe'
$compiler = $env:KIMNOTES_CSC
if (-not $compiler) {
    $vswhere = Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio/Installer/vswhere.exe'
    if (Test-Path -LiteralPath $vswhere) {
        $compiler = & $vswhere -latest -products '*' -find 'MSBuild\**\Roslyn\csc.exe' | Select-Object -First 1
    }
}
if (-not $compiler) { $compiler = (Get-Command csc.exe -ErrorAction SilentlyContinue).Source }
if (-not $compiler) { throw 'Set KIMNOTES_CSC to the Roslyn csc.exe used for the WPF build.' }
$manifest = Join-Path $PSScriptRoot '..\desktop\KimNotes.Windows\app.manifest'
& $compiler /nologo /target:exe "/win32manifest:$manifest" "/out:$runner" "/reference:$($candidate.FullName)" `
    "/reference:$work/Newtonsoft.Json.dll" /reference:System.Net.Http.dll /reference:System.Windows.Forms.dll `
    /reference:System.Xaml.dll "/reference:$framework/WPF/PresentationFramework.dll" `
    "/reference:$framework/WPF/PresentationCore.dll" "/reference:$framework/WPF/WindowsBase.dll" `
    (Join-Path $PSScriptRoot 'WpfAccountSwitchRegression.cs') (Join-Path $PSScriptRoot 'WpfNoteIdentityRegression.cs')
if ($LASTEXITCODE -ne 0) { throw 'Account switch regression compilation failed.' }
Copy-Item -LiteralPath ($candidate.FullName + '.config') -Destination ($runner + '.config')
& $runner (Join-Path $work 'data')
if ($LASTEXITCODE -ne 0) { throw 'Account switch regression failed.' }
