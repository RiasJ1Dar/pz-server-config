<#
.SYNOPSIS
  Tests and builds the two single-file executables, then signs them.

.DESCRIPTION
  dist\PzServerConfig.exe               needs the .NET 10 Desktop Runtime (small)
  dist\PzServerConfig-selfcontained.exe carries .NET inside (large, runs anywhere on Windows 10/11 x64)

  Signing uses a code-signing certificate from Cert:\CurrentUser\My:
  -Thumbprint picks one; without it the first valid code-signing certificate is used.
  -NoSign skips signing. No certificate means the files stay unsigned (with a warning).

.EXAMPLE
  pwsh build\build.ps1
  pwsh build\build.ps1 -Thumbprint 94F8... -SkipTests
#>
param(
    [string]$Thumbprint,
    [switch]$NoSign,
    [switch]$SkipTests,
    [string]$TimestampServer = 'http://timestamp.digicert.com',
    # PzWorldEditor.exe built from the editor's tag named in build\worlded.json (build_exe\build.cmd in that checkout)
    [string]$WorldEditorExe
)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$dist = Join-Path $root 'dist'
$app = Join-Path $root 'src\PzCfg.App\PzCfg.App.csproj'

# The world editor that goes inside the app: the exe pinned in build\worlded.json, checked by its SHA-256.
# From 0.5.2 the editor has no release of its own: build it from the pinned tag and pass -WorldEditorExe once
# (it is kept in artifacts\worlded). Older pins name a release download in "url".
$pin = Get-Content (Join-Path $PSScriptRoot 'worlded.json') -Raw | ConvertFrom-Json
$wed = Join-Path $root 'artifacts\worlded\PzWorldEditor.exe'
$hash = { param($f) (Get-FileHash $f -Algorithm SHA256).Hash.ToLowerInvariant() }
if (-not (Test-Path $wed) -or (& $hash $wed) -ne $pin.sha256) {
    New-Item -ItemType Directory (Split-Path $wed) -Force | Out-Null
    if ($WorldEditorExe) { Copy-Item $WorldEditorExe $wed -Force }
    elseif ($pin.url) { Invoke-WebRequest $pin.url -OutFile $wed }
    else { throw "Build PzWorldEditor.exe $($pin.version) from $($pin.repo) tag $($pin.tag) (build_exe\build.cmd) and pass -WorldEditorExe <path>" }
    if ((& $hash $wed) -ne $pin.sha256) {
        Remove-Item $wed
        throw "PzWorldEditor.exe $($pin.version) does not match the SHA-256 in build\worlded.json"
    }
}

if (-not $SkipTests) {
    dotnet test --project (Join-Path $root 'tests\PzCfg.Tests') -c Release
    if ($LASTEXITCODE -ne 0) { throw 'Tests failed' }
}

if (Test-Path $dist) { Remove-Item $dist -Recurse -Force }
New-Item -ItemType Directory $dist | Out-Null
$obj = Join-Path $root 'artifacts'

$common = @('-c', 'Release', '-r', 'win-x64', '-p:PublishSingleFile=true', '-p:IncludeNativeLibrariesForSelfExtract=true',
            '-p:DebugType=none', '-p:GenerateDocumentationFile=false')

dotnet publish $app @common '-p:SelfContained=false' -o (Join-Path $obj 'fx')
if ($LASTEXITCODE -ne 0) { throw 'publish (framework-dependent) failed' }
dotnet publish $app @common '-p:SelfContained=true' '-p:EnableCompressionInSingleFile=true' -o (Join-Path $obj 'sc')
if ($LASTEXITCODE -ne 0) { throw 'publish (self-contained) failed' }

Copy-Item (Join-Path $obj 'fx\PzServerConfig.exe') (Join-Path $dist 'PzServerConfig.exe')
Copy-Item (Join-Path $obj 'sc\PzServerConfig.exe') (Join-Path $dist 'PzServerConfig-selfcontained.exe')

$exes = Get-ChildItem $dist -Filter *.exe
if (-not $NoSign) {
    $cert = if ($Thumbprint) { Get-Item "Cert:\CurrentUser\My\$Thumbprint" }
            else { Get-ChildItem Cert:\CurrentUser\My -CodeSigningCert | Where-Object { $_.NotAfter -gt (Get-Date) } | Select-Object -First 1 }
    if (-not $cert) {
        Write-Warning 'No code-signing certificate found: the executables are NOT signed.'
    } else {
        foreach ($f in $exes) {
            $r = Set-AuthenticodeSignature -FilePath $f.FullName -Certificate $cert -HashAlgorithm SHA256 -TimestampServer $TimestampServer
            if ($r.Status -ne 'Valid') { throw "Signing $($f.Name) failed: $($r.StatusMessage)" }
        }
    }
}

$sums = foreach ($f in $exes) {
    $h = (Get-FileHash $f.FullName -Algorithm SHA256).Hash.ToLowerInvariant()
    "$h  $($f.Name)"
}
$sums | Set-Content (Join-Path $dist 'SHA256SUMS.txt') -Encoding ascii
foreach ($f in $exes) {
    $s = Get-AuthenticodeSignature $f.FullName
    '{0,-36} {1,8:N1} MB  {2}  {3}' -f $f.Name, ($f.Length / 1MB), $s.Status, $s.SignerCertificate.Subject
}
