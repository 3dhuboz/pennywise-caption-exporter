$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'
Set-Location $PSScriptRoot
$root = Join-Path $PSScriptRoot 'artifacts'
$package = Join-Path $root 'Pennywise Caption Exporter'
New-Item -ItemType Directory -Force $package | Out-Null
$release = 'https://github.com/icloud-photos-downloader/icloud_photos_downloader/releases/download/v1.35.0/'
$engine = 'icloudpd-1.35.0-windows-amd64.exe'
Invoke-WebRequest ($release + $engine) -OutFile (Join-Path $package $engine) -TimeoutSec 120
if ((Get-FileHash (Join-Path $package $engine) -Algorithm SHA256).Hash.ToLower() -ne '52a277aa29f64aaa7116fcc1af50a45153d0476109d65d77c31d2861845c9eea') { throw 'Engine checksum mismatch' }
$wheel = Join-Path $root 'icloudpd-1.35.0-py3-none-any.whl'
Invoke-WebRequest ($release + 'icloudpd-1.35.0-py3-none-any.whl') -OutFile $wheel -TimeoutSec 120
Invoke-WebRequest 'https://raw.githubusercontent.com/icloud-photos-downloader/icloud_photos_downloader/01c5beeee5d428dca5bccab2353a7d2226b52988/LICENSE.md' -OutFile (Join-Path $package 'ICLOUDPD-LICENSE.md') -TimeoutSec 30
Copy-Item READ-ME.txt $package
$compiler = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
$refs = @('/r:System.dll','/r:System.Core.dll','/r:System.Drawing.dll','/r:System.Windows.Forms.dll','/r:System.Web.Extensions.dll','/r:System.Xml.dll','/r:System.IO.Compression.dll','/r:System.IO.Compression.FileSystem.dll')
$app = Join-Path $package 'Pennywise-Caption-Exporter.exe'
& $compiler /nologo /target:winexe /platform:x64 /optimize+ "/out:$app" @refs Exporter.cs
if ($LASTEXITCODE -ne 0) { throw 'Product compile failed' }
$zip = Join-Path $root 'Pennywise-Caption-Exporter-Windows.zip'
Compress-Archive -Path $package -DestinationPath $zip
$testroot = Join-Path $root 'extracted package with spaces'
Expand-Archive $zip $testroot
$extracted = Join-Path $testroot 'Pennywise Caption Exporter'
$testexe = Join-Path $extracted 'Acceptance.exe'
& $compiler /nologo /target:exe /platform:x64 /optimize+ "/out:$testexe" "/r:$app" @refs TestExporter.cs
if ($LASTEXITCODE -ne 0) { throw 'Acceptance compile failed' }
$fixtures = Join-Path $root 'fixtures'
python -m pip install --quiet --timeout 30 --retries 0 pytz==2026.5 tzlocal==5.4.5
if ($LASTEXITCODE -ne 0) { throw 'Fixture-only timezone dependency install failed' }
python make_fixtures.py $wheel $fixtures
if ($LASTEXITCODE -ne 0) { throw 'Pinned upstream fixture generation failed' }
$proof = Join-Path $root 'proof'
& $testexe $fixtures $proof
if ($LASTEXITCODE -ne 0) { throw 'Windows acceptance failed' }
# Launch the actual packaged executable, independently of the test assembly.
$gui = Start-Process (Join-Path $extracted 'Pennywise-Caption-Exporter.exe') -PassThru
try {
    Start-Sleep -Seconds 2
    $gui.Refresh()
    if ($gui.HasExited -or $gui.MainWindowTitle -ne 'Pennywise | Photo captions') { throw 'Packaged native launch failed' }
    'PASS actual packaged executable opened its window' | Add-Content (Join-Path $proof 'checks.txt')
} finally { if (-not $gui.HasExited) { $gui.CloseMainWindow() | Out-Null; if (-not $gui.WaitForExit(5000)) { $gui.Kill() } } }
$hash = (Get-FileHash $zip -Algorithm SHA256).Hash.ToLower()
"$hash  Pennywise-Caption-Exporter-Windows.zip" | Set-Content (Join-Path $root 'SHA256.txt')
Write-Output "PACKAGE_SHA256=$hash"
