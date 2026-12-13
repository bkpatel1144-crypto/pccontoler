# Builds both apps with the C# compiler that ships with Windows (.NET Framework 4.8). No installs needed.
$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot
$csc = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
$dist = Join-Path $root 'dist'
New-Item -ItemType Directory -Force $dist | Out-Null

$refs = '/r:System.dll', '/r:System.Core.dll', '/r:System.Drawing.dll', '/r:System.Windows.Forms.dll',
        '/r:System.ServiceProcess.dll', '/r:System.Security.dll'
$common = Get-ChildItem (Join-Path $root 'src\Common\*.cs') | ForEach-Object FullName
$icon = Join-Path $root 'assets\OfficeSight.ico'   # made by tools\make-icons.ps1
$iconArg = @(); if (Test-Path $icon) { $iconArg = @("/win32icon:$icon") }

function Build($name, $folder, $target, $outDir = $dist) {
    New-Item -ItemType Directory -Force $outDir | Out-Null
    $files = $common + (Get-ChildItem (Join-Path $root "src\$folder\*.cs") | ForEach-Object FullName)
    $out = Join-Path $outDir "$name.exe"
    & $csc /nologo /target:$target /platform:anycpu /optimize+ /warn:4 /nowarn:1591 /utf8output /codepage:65001 "/out:$out" @iconArg @refs @files
    if ($LASTEXITCODE -ne 0) { throw "Build failed: $name" }
    Write-Host "Built $out"
}

Build 'OfficeSightAgent' 'Agent' 'winexe'
Build 'OfficeSightAdmin' 'Admin' 'winexe'
if ($args -contains '-test') { Build 'OfficeSightTest' 'Test' 'exe' (Join-Path $root 'test-build') }
