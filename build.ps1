# Builds both apps with the C# compiler that ships with Windows (.NET Framework 4.8). No installs needed.
$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot
$csc = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
$dist = Join-Path $root 'dist'
New-Item -ItemType Directory -Force $dist | Out-Null

$refs = '/r:System.dll', '/r:System.Core.dll', '/r:System.Drawing.dll', '/r:System.Windows.Forms.dll',
        '/r:System.ServiceProcess.dll', '/r:System.Security.dll', '/r:System.Management.dll'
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

# ---------- Code signing ----------
# Windows 11 Smart App Control blocks unsigned programs outright (there is no "Run anyway"), and SmartScreen
# warns about them. The fix is an Authenticode signature from a certificate authority in Microsoft's Trusted
# Root Program (Sectigo, DigiCert, GlobalSign, SSL.com, Certum...). A self-signed certificate does not count,
# and Smart App Control needs an RSA key (not ECC).
#   OFFICESIGHT_SIGN_CERT   thumbprint of the code-signing certificate in Windows' certificate store
#                           (the CA's USB token or cloud signing tool puts it there)
#   OFFICESIGHT_TIMESTAMP   optional timestamp server (default DigiCert's), so signatures outlive the certificate
#   .\build.ps1 -release    refuses to finish unless both programs are signed and the signature checks out
$release = $args -contains '-release'
$thumb = ($env:OFFICESIGHT_SIGN_CERT -replace '[^0-9A-Fa-f]', '').ToUpper()
if ($thumb) {
    $cert = Get-ChildItem Cert:\CurrentUser\My, Cert:\LocalMachine\My -CodeSigningCert |
            Where-Object { $_.Thumbprint -eq $thumb } | Select-Object -First 1
    if (-not $cert) { throw "No code-signing certificate with thumbprint $thumb in CurrentUser\My or LocalMachine\My." }
    if ($cert.Subject -eq $cert.Issuer) { throw "The certificate is self-signed. Smart App Control only accepts certificates from a public certificate authority." }
    if ($cert.PublicKey.Oid.FriendlyName -ne 'RSA') { throw "The certificate has a $($cert.PublicKey.Oid.FriendlyName) key. Smart App Control needs RSA." }
    $ts = $env:OFFICESIGHT_TIMESTAMP; if (-not $ts) { $ts = 'http://timestamp.digicert.com' }
    foreach ($name in 'OfficeSightAgent', 'OfficeSightAdmin') {
        $exe = Join-Path $dist "$name.exe"
        $r = Set-AuthenticodeSignature -FilePath $exe -Certificate $cert -HashAlgorithm SHA256 -TimestampServer $ts -IncludeChain NotRoot
        if ($r.Status -ne 'Valid') { throw "Signing $name failed: $($r.Status) $($r.StatusMessage)" }
        if (-not $r.TimeStamperCertificate) { throw "Signing $name worked but has no timestamp ($ts). Try again or set OFFICESIGHT_TIMESTAMP." }
        Write-Host "Signed $exe ($($cert.GetNameInfo('SimpleName', $false)), timestamped)"
    }
} elseif ($release) {
    throw "A release build must be signed: set OFFICESIGHT_SIGN_CERT. Unsigned programs are blocked by Smart App Control on Windows 11."
} else {
    Write-Host "Not signed (set OFFICESIGHT_SIGN_CERT to sign). Fine for testing; do not publish this build."
}
