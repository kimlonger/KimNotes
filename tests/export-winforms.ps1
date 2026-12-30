# Export the last mixed checkout with its matching tests. Do not touch the live checkout.
$ErrorActionPreference = 'Stop'
$baseline = '4eb3f2afa2d2aa56009a60db3ef4f30a6122065e'
$root = Split-Path $PSScriptRoot -Parent
$folder = Join-Path ([IO.Path]::GetTempPath()) ('KimNotes-winforms-' + [guid]::NewGuid().ToString('N'))
$zip = Join-Path $folder 'baseline.zip'
$source = Join-Path $folder 'source'
New-Item -ItemType Directory -Path $folder | Out-Null
& git -C $root archive --format=zip "--output=$zip" $baseline -- main utils Properties settings history Resources tests `
    Program.cs KimNotes.csproj KimNotes.sln app.manifest App.config '*.ico' desktop-endpoints.example.json packages.config
if ($LASTEXITCODE -ne 0) { throw "Git history including $baseline is required to export the WinForms baseline." }
Add-Type -AssemblyName System.IO.Compression.FileSystem
[IO.Compression.ZipFile]::ExtractToDirectory($zip, $source)
Write-Output $source
