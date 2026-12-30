param(
    [switch]$LocalOcr,
    [switch]$ChineseOcr,
    [switch]$Memory,
    [switch]$SkipBuild,
    [string]$CompilerPath,
    [switch]$MemoryOnly,
    [switch]$PrivateHistory,
    [ValidateRange(1,50)][int]$Rounds = 3
)
$ErrorActionPreference = 'Stop'
$projectRoot = Split-Path $PSScriptRoot -Parent
if (!$SkipBuild -or !$CompilerPath) {
    $msbuild = (Get-Command msbuild.exe -ErrorAction SilentlyContinue | Select-Object -First 1).Source
    if (!$msbuild) {
        $vswhere = Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio\Installer\vswhere.exe'
        if (Test-Path -LiteralPath $vswhere) {
            $msbuild = & $vswhere -latest -products '*' -requires Microsoft.Component.MSBuild -find 'MSBuild\**\Bin\MSBuild.exe' | Select-Object -First 1
        }
    }
    if (!$msbuild) { throw 'Use Visual Studio Build Tools or pass -SkipBuild -CompilerPath <Roslyn\csc.exe> with a Release build.' }
}
if (!$SkipBuild) {
    & $msbuild (Join-Path $projectRoot 'KimNotes.csproj') /t:Build /p:Configuration=Release /v:minimal /nologo
    if ($LASTEXITCODE -ne 0) { throw 'Application build failed.' }
}
if (!$CompilerPath) { $CompilerPath = Join-Path (Split-Path $msbuild -Parent) 'Roslyn\csc.exe' }
$csc = (Resolve-Path -LiteralPath $CompilerPath).Path
$runRoot = Join-Path ([System.IO.Path]::GetTempPath()) ('KimNotes-regression-' + [guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $runRoot | Out-Null
Copy-Item -LiteralPath (Join-Path $projectRoot 'bin\Release\KimNotes.exe') -Destination $runRoot
Copy-Item -LiteralPath (Join-Path $projectRoot 'bin\Release\Newtonsoft.Json.dll') -Destination $runRoot
Copy-Item -LiteralPath (Join-Path $projectRoot 'bin\Release\KimNotes.exe.config') -Destination (Join-Path $runRoot 'Regression.exe.config')
if (!$MemoryOnly) {
    & $csc /nologo /target:exe "/win32manifest:$projectRoot\app.manifest" "/out:$runRoot\Regression.exe" "/reference:$runRoot\KimNotes.exe" /reference:System.Windows.Forms.dll /reference:System.Drawing.dll (Join-Path $PSScriptRoot 'Regression.cs') (Join-Path $PSScriptRoot 'ScreenshotRegression.cs') (Join-Path $PSScriptRoot 'UiRegression.cs') (Join-Path $PSScriptRoot 'ExperienceRegression.cs') (Join-Path $PSScriptRoot 'WindowDragRegression.cs') (Join-Path $PSScriptRoot 'NoteMenuRegression.cs') (Join-Path $PSScriptRoot 'ImeRegression.cs') (Join-Path $PSScriptRoot 'OfflineRegression.cs')
    if ($LASTEXITCODE -ne 0) { throw 'Regression runner build failed.' }
    $oldLocal = $env:KIMNOTES_TEST_LOCAL_OCR
    $oldChinese = $env:KIMNOTES_TEST_ZH_OCR
    try {
        if ($LocalOcr -or $ChineseOcr) { $env:KIMNOTES_TEST_LOCAL_OCR = '1' }
        if ($ChineseOcr) { $env:KIMNOTES_TEST_ZH_OCR = '1' }
        & (Join-Path $runRoot 'Regression.exe') (Join-Path $runRoot 'data')
    } finally {
        $env:KIMNOTES_TEST_LOCAL_OCR = $oldLocal
        $env:KIMNOTES_TEST_ZH_OCR = $oldChinese
    }
    if ($LASTEXITCODE -ne 0) { throw "Regression failed. Artifacts retained at $runRoot" }
}
if ($Memory -or $MemoryOnly -or $PrivateHistory) {
    Copy-Item -LiteralPath (Join-Path $runRoot 'Regression.exe.config') -Destination (Join-Path $runRoot 'MemoryRegression.exe.config')
    & $csc /nologo /target:exe /platform:x86 "/win32manifest:$projectRoot\app.manifest" "/out:$runRoot\MemoryRegression.exe" "/reference:$runRoot\KimNotes.exe" /reference:System.Windows.Forms.dll /reference:System.Drawing.dll (Join-Path $PSScriptRoot 'MemoryRegression.cs')
    if ($LASTEXITCODE -ne 0) { throw 'Memory runner build failed.' }
    $memoryArgs = @((Join-Path $runRoot 'memory-data'), $Rounds)
    if ($PrivateHistory) { $memoryArgs += '--private-history' }
    & (Join-Path $runRoot 'MemoryRegression.exe') @memoryArgs | Tee-Object -FilePath (Join-Path $runRoot 'memory.csv')
    if ($LASTEXITCODE -ne 0) { throw "Memory regression failed. See $runRoot" }
}
Write-Output "Regression artifacts retained at $runRoot"
