<#
 Signs the Windows installers of a GitHub release with the Certum "Open Source Code Signing in the cloud"
 certificate (SimplySign) and puts the signed files back into the release.

 Run on a Windows PC where SimplySign Desktop is installed and logged in (the one-time code from the phone is
 asked by SimplySign, never by this script). Needs: Windows SDK (signtool.exe) and GitHub CLI (gh, logged in).

   powershell -ExecutionPolicy Bypass -File sign-release.ps1 -Version 1.7.8
   powershell -ExecutionPolicy Bypass -File sign-release.ps1 -Version 1.7.8 -NoUpload   # only sign, keep the files

 The certificate is found by its subject, so no thumbprint or password is stored anywhere.
#>
param(
  [Parameter(Mandatory = $true)][string]$Version,
  [string]$Repo = "peregond/SuperCelik",
  [string]$Subject = "Open Source Developer, Dmitrii Peregon",
  [string]$Timestamp = "http://time.certum.pl",
  [switch]$NoUpload
)
$ErrorActionPreference = "Stop"

$signtool = Get-ChildItem "${env:ProgramFiles(x86)}\Windows Kits\10\bin\*\x64\signtool.exe" -ErrorAction SilentlyContinue |
  Sort-Object FullName -Descending | Select-Object -First 1
if (-not $signtool) { throw "signtool.exe not found: install the Windows SDK (Signing Tools)." }
if (-not (Get-Command gh -ErrorAction SilentlyContinue)) { throw "GitHub CLI (gh) not found." }

# the certificate that SimplySign puts into the user's store
$cert = Get-ChildItem Cert:\CurrentUser\My | Where-Object { $_.Subject -like "*$Subject*" -and $_.NotAfter -gt (Get-Date) } |
  Sort-Object NotAfter -Descending | Select-Object -First 1
if (-not $cert) { throw "Certificate '$Subject' not found. Open SimplySign Desktop, log in (code from the phone) and run again." }
Write-Host "Certificate: $($cert.Subject), valid until $($cert.NotAfter:yyyy-MM-dd), thumbprint $($cert.Thumbprint)"

$dir = Join-Path $env:TEMP "supercelik-sign-$Version"
Remove-Item $dir -Recurse -Force -ErrorAction SilentlyContinue
New-Item $dir -ItemType Directory | Out-Null
gh release download "v$Version" --repo $Repo --pattern "SuperCelik-$Version-windows-*-setup.exe" --dir $dir
$files = Get-ChildItem $dir -Filter *.exe
if (-not $files) { throw "No Windows installers in release v$Version." }

foreach ($f in $files) {
  Write-Host "Signing $($f.Name)"
  & $signtool.FullName sign /sha1 $cert.Thumbprint /fd sha256 /tr $Timestamp /td sha256 /d "Super Celik" /du "https://celik.peregon.cc" $f.FullName
  if ($LASTEXITCODE -ne 0) { throw "signtool failed on $($f.Name)" }
  & $signtool.FullName verify /pa $f.FullName
  if ($LASTEXITCODE -ne 0) { throw "signature of $($f.Name) did not verify" }
}

if ($NoUpload) { Write-Host "Signed files are in $dir (not uploaded)."; return }
gh release upload "v$Version" --repo $Repo --clobber ($files | ForEach-Object FullName)
Write-Host "Done: signed installers replaced in release v$Version."
