# Builds the download packages for one version of Tired's AI Monitor:
#   <DistRoot>\<version>\TiredsAIMonitor-<version>-win-x64.zip   (unzip and run)
#   <DistRoot>\<version>\TiredsAIMonitor-<version>-Setup.exe     (Inno Setup installer)
#   <DistRoot>\<version>\SHA256SUMS.txt
# A normal Release build (no test switches), self-contained for win-x64 (the .NET runtime is included), as a plain
# folder of files: no single-file bundle, no trimming, no packer, no .pdb files.
# Needs the .NET 10 SDK and Inno Setup 6 (https://jrsoftware.org/isinfo.php).
# usage: powershell -File tools\build-release.ps1 [-DistRoot D:\somewhere\dist] [-Iscc "C:\...\ISCC.exe"]
param([string]$DistRoot = "", [string]$Iscc = "")
$ErrorActionPreference = "Stop"
$repo = Split-Path $PSScriptRoot -Parent
$proj = Join-Path $repo "src\AIMonitor"
[xml]$props = Get-Content (Join-Path $repo "src\Directory.Build.props")
$ver = ($props.Project.PropertyGroup | Where-Object { $_.Version } | Select-Object -First 1).Version
if (-not $ver) { throw "no <Version> in src\Directory.Build.props" }
$label = ($props.Project.PropertyGroup | Where-Object { $_.ReleaseLabel } | Select-Object -First 1).ReleaseLabel
$appLabel = if ($label) { " $label" } else { "" }
if (-not $DistRoot) { $DistRoot = Join-Path $repo "dist" }
$dist = Join-Path $DistRoot $ver
$pub = Join-Path $proj "bin\publish-$ver"
$stage = Join-Path $proj "bin\zipstage-$ver"
if (-not $Iscc) {
  $Iscc = @("$env:LOCALAPPDATA\Programs\Inno Setup 6\ISCC.exe", "${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe", "$env:ProgramFiles\Inno Setup 6\ISCC.exe") |
    Where-Object { Test-Path $_ } | Select-Object -First 1
}
if (-not $Iscc -or -not (Test-Path $Iscc)) { throw "Inno Setup 6 (ISCC.exe) not found: install it from https://jrsoftware.org/isdl.php" }

Write-Host "Tired's AI Monitor $ver -> $dist"
foreach ($d in $pub, $stage, $dist) { if (Test-Path $d) { Remove-Item -Recurse -Force $d } }
New-Item -ItemType Directory -Force $dist | Out-Null

# 1. publish (Release, self-contained, plain folder)
dotnet publish $proj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=false -p:PublishTrimmed=false `
  -p:DebugType=none -p:DebugSymbols=false -o $pub --nologo -v quiet
if ($LASTEXITCODE -ne 0) { throw "dotnet publish failed" }
Copy-Item (Join-Path $repo "installer\READ-ME-FIRST.txt") $pub
$pdb = Get-ChildItem $pub -Recurse -Filter *.pdb
if ($pdb) { throw "unexpected .pdb files: $($pdb.FullName -join ', ')" }
foreach ($f in "TiredsAIMonitor.exe", "LICENSE", "THIRD-PARTY-NOTICES.md", "KNOWN-ISSUES.md", "READ-ME-FIRST.txt") {
  if (-not (Test-Path (Join-Path $pub $f))) { throw "missing from the build: $f" }
}

# 2. zip, with one top folder so unzipping makes a tidy folder
$top = Join-Path $stage "TiredsAIMonitor-$ver"
New-Item -ItemType Directory -Force $top | Out-Null
Copy-Item (Join-Path $pub "*") $top -Recurse
Add-Type -AssemblyName System.IO.Compression.FileSystem
$zip = Join-Path $dist "TiredsAIMonitor-$ver-win-x64.zip"
[System.IO.Compression.ZipFile]::CreateFromDirectory($top, $zip, [System.IO.Compression.CompressionLevel]::Optimal, $true)
Remove-Item -Recurse -Force $stage

# 3. installer
& $Iscc /Q "/DAppVersion=$ver" "/DAppLabel=$appLabel" "/DSourceDir=$pub" "/DOutDir=$dist" "/DIconFile=$(Join-Path $proj 'app.ico')" (Join-Path $repo "installer\TiredsAIMonitor.iss")
if ($LASTEXITCODE -ne 0) { throw "Inno Setup failed" }

# 4. hashes (the usual "sha256  name" format)
$sums = Get-ChildItem $dist -File | Where-Object Name -ne "SHA256SUMS.txt" | Sort-Object Name |
  ForEach-Object { "{0}  {1}" -f (Get-FileHash $_.FullName -Algorithm SHA256).Hash.ToLowerInvariant(), $_.Name }
[System.IO.File]::WriteAllText((Join-Path $dist "SHA256SUMS.txt"), ($sums -join "`n") + "`n")
Get-ChildItem $dist | ForEach-Object { "{0,-42} {1,8:N1} MB" -f $_.Name, ($_.Length / 1MB) }
