[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$Archive,
    [Parameter(Mandatory)][string]$LegacyZapret,
    [switch]$Online
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$compiler = Join-Path $env:WINDIR 'Microsoft.NET/Framework64/v4.0.30319/csc.exe'
$testRoot = Join-Path $root ('work/smoke-' + [guid]::NewGuid().ToString('N'))
$clean = Join-Path $testRoot 'чистая установка'
$migrated = Join-Path $testRoot 'перенос настроек'
New-Item -ItemType Directory -Force $testRoot, $clean, $migrated | Out-Null
$archivePath = (Resolve-Path -LiteralPath $Archive).Path
Copy-Item -LiteralPath (Resolve-Path -LiteralPath $LegacyZapret).Path -Destination (Join-Path $migrated 'zapret') -Recurse

$smoke = Join-Path $clean 'Smoke.exe'
$stub = Join-Path $testRoot 'EngineStub.exe'
$sources = (Get-ChildItem -LiteralPath (Join-Path $root 'src') -Filter '*.cs').FullName
$references = @(
    '/r:System.Drawing.dll', '/r:System.Windows.Forms.dll', '/r:System.Web.Extensions.dll',
    '/r:System.ServiceProcess.dll', '/r:System.IO.Compression.dll', '/r:System.IO.Compression.FileSystem.dll'
)
$references += 'WindowsBase', 'PresentationCore' | ForEach-Object { '/r:' + (Join-Path (Split-Path $compiler) "WPF/$_.dll") }
$assets = Get-ChildItem -LiteralPath (Join-Path $root 'src/icons') -Filter '*.svg' | ForEach-Object { "/resource:$($_.FullName),Phosphor.$($_.Name)" }
$assets += "/resource:$root/src/fonts/Syncopate-Bold.ttf,Syncopate-Bold.ttf"
& $compiler /nologo /target:exe /platform:x64 /codepage:65001 /main:ZapretTrayManager.Smoke "/out:$smoke" @references @assets @sources (Join-Path $PSScriptRoot 'Smoke.cs')
if ($LASTEXITCODE -ne 0) { throw 'Smoke test compilation failed.' }
& $compiler /nologo /target:exe /platform:x64 "/out:$stub" (Join-Path $PSScriptRoot 'EngineStub.cs')
if ($LASTEXITCODE -ne 0) { throw 'Stub compilation failed.' }

& $smoke offline $clean $migrated $archivePath $stub
if ($LASTEXITCODE -ne 0) { throw 'Offline smoke test failed.' }
& $smoke layout $testRoot
if ($LASTEXITCODE -ne 0) { throw 'Layout smoke test failed.' }
& $smoke layout-editors $testRoot
if ($LASTEXITCODE -ne 0) { throw 'Editor smoke test failed.' }
if ($Online) {
    & $smoke online $clean $migrated $archivePath
    if ($LASTEXITCODE -ne 0) { throw 'Online smoke test failed.' }
    & $smoke layout-states $testRoot online
} else {
    & $smoke layout-states $testRoot
}
if ($LASTEXITCODE -ne 0) { throw 'Layout states test failed.' }
$empty = Join-Path $testRoot 'интерфейс без пакета'
New-Item -ItemType Directory -Path $empty | Out-Null
Copy-Item -LiteralPath $smoke -Destination $empty
& (Join-Path $empty 'Smoke.exe') layout-empty $testRoot
if ($LASTEXITCODE -ne 0) { throw 'Empty layout test failed.' }
$other = Join-Path $testRoot 'winws2.exe'
Copy-Item -LiteralPath $stub -Destination $other
$shutdownTest = Join-Path $migrated 'Smoke.exe'
Copy-Item -LiteralPath $smoke -Destination $shutdownTest
& $shutdownTest shutdown $other $testRoot
if ($LASTEXITCODE -ne 0) { throw 'Tray shutdown test failed.' }
$resolved = (Resolve-Path -LiteralPath $migrated).Path
if ((Split-Path -Parent $resolved) -ne $testRoot) { throw 'Invalid shutdown fixture path.' }
Rename-Item -LiteralPath $resolved -NewName 'папка свободна'
Write-Output 'Tray exit stopped its own engine, preserved the other copy, and released the fixture folder.'
Write-Output "Artifacts: $testRoot"
