<#
.SYNOPSIS
  Builds the files of a release: the setup, the portable program and their checksums.
.DESCRIPTION
  The version comes from Directory.Build.props. The result is in artifacts\release.
  Needs the .NET 10 SDK and Inno Setup 6 (winget install JRSoftware.InnoSetup).
.PARAMETER InnoSetup
  Path of ISCC.exe when Inno Setup is not in its usual folder.
#>
param([string]$InnoSetup)

$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot
$project = Join-Path $root 'src\LogDetective.Desktop'
$work = Join-Path $root 'artifacts\publish'
$output = Join-Path $root 'artifacts\release'
$version = ([xml](Get-Content (Join-Path $root 'Directory.Build.props'))).Project.PropertyGroup.Version

if (-not $InnoSetup) {
    $InnoSetup = "${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe", "$env:ProgramFiles\Inno Setup 6\ISCC.exe", "$env:LOCALAPPDATA\Programs\Inno Setup 6\ISCC.exe" |
        Where-Object { Test-Path $_ } | Select-Object -First 1
}

if (-not $InnoSetup -or -not (Test-Path $InnoSetup)) {
    throw 'Inno Setup 6 was not found. Install it with: winget install JRSoftware.InnoSetup'
}

function Invoke-Tool([string]$Program, [string[]]$Arguments) {
    & $Program $Arguments
    if ($LASTEXITCODE -ne 0) { throw "$Program failed with exit code $LASTEXITCODE." }
}

foreach ($folder in $work, $output) {
    if (Test-Path $folder) { Remove-Item $folder -Recurse -Force }
    New-Item -ItemType Directory $folder | Out-Null
}

$common = 'publish', $project, '-c', 'Release', '-r', 'win-x64', '--self-contained', '-nologo', '-v', 'quiet',
    '-p:DebugType=none', '-p:SatelliteResourceLanguages=en'

# The setup contains separate files, which start faster than a single one.
Invoke-Tool dotnet ($common + '-o', "$work\setup")
Invoke-Tool dotnet ($common + '-o', "$work\portable", '-p:PublishSingleFile=true', '-p:IncludeNativeLibrariesForSelfExtract=true', '-p:EnableCompressionInSingleFile=true')
Copy-Item "$work\portable\LogDetective.exe" "$output\LogDetective-Portable.exe"
Invoke-Tool $InnoSetup ('/Qp', "/DVersion=$version", "/DSource=$work\setup", "/DOutput=$output", "$PSScriptRoot\LogDetective.iss")

$sums = Get-ChildItem $output -Filter *.exe | ForEach-Object { "$((Get-FileHash $_.FullName -Algorithm SHA256).Hash.ToLowerInvariant())  $($_.Name)`n" }
[IO.File]::WriteAllText("$output\SHA256SUMS.txt", -join $sums)
Write-Host "Log Detective ${version}:"
Get-ChildItem $output | ForEach-Object { Write-Host ("  {0}  {1:N1} MB" -f $_.FullName, ($_.Length / 1MB)) }
