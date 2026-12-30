param(
    [string]$Executable = (Join-Path $PSScriptRoot '..\desktop\KimNotes.Windows\bin\Release\KimNotes.WpfPreview.exe'),
    [switch]$Online,
    [version]$PublishedVersion
)
$ErrorActionPreference = 'Stop'
$candidate = (Resolve-Path -LiteralPath $Executable).Path
# Opt in for a production candidate. Ordinary developer builds intentionally
# omit private configuration and do not need to advance the public version.
if ($PublishedVersion) {
    $assembly = [Reflection.Assembly]::Load([IO.File]::ReadAllBytes($candidate))
    $issues = @()
    $version = [version]$assembly.GetName().Version.ToString(3)
    if ($PublishedVersion.Build -lt 0 -or $version -le [version]$PublishedVersion.ToString(3)) {
        $issues += 'The three-part desktop version must advance beyond the published version.'
    }
    function Read-EmbeddedSettings([string]$Resource) {
        $stream = $assembly.GetManifestResourceStream($Resource)
        if (!$stream) { return $null }
        $reader = [IO.StreamReader]::new($stream)
        try { return ($reader.ReadToEnd() | ConvertFrom-Json -ErrorAction Stop) }
        catch { return $null }
        finally { $reader.Dispose() }
    }
    $endpoints = Read-EmbeddedSettings 'KimNotes.desktop-endpoints.json'
    foreach ($key in 'websiteRoot','apiBase') {
        $uri = $null
        if (![Uri]::TryCreate([string]$endpoints.$key, [UriKind]::Absolute, [ref]$uri) -or
            $uri.Scheme -ne 'https' -or $uri.Authority -ne 'notes.example.com' -or $uri.UserInfo) {
            $issues += "Missing or incorrect production endpoint for $key."
        }
    }
    $credentials = Read-EmbeddedSettings 'KimNotes.baidu-credentials.json'
    foreach ($key in 'OCR_API_KEY','OCR_SECRET','TRANSLATE_APP_ID','TRANSLATE_SECRET') {
        if ([string]::IsNullOrWhiteSpace($credentials.$key)) {
            $issues += 'The candidate is missing embedded OCR or translation configuration.'
            break
        }
    }
    if ($issues.Count) { throw ($issues -join [Environment]::NewLine) }
    Write-Output "PASS: production configuration present and release version advanced to $version."
}
$runRoot = Join-Path $env:TEMP ('KimNotes-release-network-' + [guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $runRoot | Out-Null
$csc = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
$runner = Join-Path $runRoot 'ReleaseNetworkRegression.exe'
& $csc /nologo /target:exe "/out:$runner" /reference:System.Net.Http.dll /reference:System.Xml.Linq.dll (Join-Path $PSScriptRoot 'ReleaseNetworkRegression.cs')
if ($LASTEXITCODE -ne 0) { throw 'Release network test compilation failed.' }
$testArgs = @($candidate)
if ($Online) { $testArgs += '--online' }
& $runner @testArgs
if ($LASTEXITCODE -ne 0) { throw "Release network regression failed. Artifacts: $runRoot" }
Write-Output "Release network checks passed. Artifacts: $runRoot"
