[CmdletBinding()]
param(
    [string]$Output = (Join-Path $PSScriptRoot 'dist/zapreticle.exe'),
    [string]$FlowsealArchive
)

$ErrorActionPreference = 'Stop'
$compiler = Join-Path $env:WINDIR 'Microsoft.NET/Framework64/v4.0.30319/csc.exe'
if (!(Test-Path -LiteralPath $compiler)) { throw 'The Windows .NET Framework C# compiler is missing.' }
$source = Join-Path $PSScriptRoot 'src'
$outputPath = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($Output)
New-Item -ItemType Directory -Force (Split-Path -Parent $outputPath) | Out-Null
$arguments = @(
    '/nologo', '/target:winexe', '/platform:x64', '/optimize+', '/utf8output', '/codepage:65001',
    "/out:$outputPath", "/win32manifest:$source/app.manifest",
    '/r:System.Drawing.dll', '/r:System.Windows.Forms.dll', '/r:System.Web.Extensions.dll',
    '/r:System.ServiceProcess.dll', '/r:System.IO.Compression.dll', '/r:System.IO.Compression.FileSystem.dll'
)
$icon = Join-Path $source 'app.ico'
if (Test-Path -LiteralPath $icon) { $arguments += "/win32icon:$icon" }
$arguments += (Get-ChildItem -LiteralPath $source -Filter '*.cs').FullName
$arguments += 'WindowsBase', 'PresentationCore' | ForEach-Object { '/r:' + (Join-Path (Split-Path $compiler) "WPF/$_.dll") }
$arguments += Get-ChildItem -LiteralPath (Join-Path $source 'icons') -Filter '*.svg' | ForEach-Object { "/resource:$($_.FullName),Phosphor.$($_.Name)" }
$arguments += "/resource:$source/icons/LICENSE.txt,Phosphor.LICENSE.txt"
$arguments += "/resource:$source/fonts/Syncopate-Bold.ttf,Syncopate-Bold.ttf", "/resource:$source/fonts/LICENSE.txt,Syncopate.LICENSE.txt"
& $compiler @arguments
if ($LASTEXITCODE -ne 0) { throw "C# compilation failed ($LASTEXITCODE)." }
Get-Item -LiteralPath $outputPath

if ($FlowsealArchive) {
    $archive = (Resolve-Path -LiteralPath $FlowsealArchive).Path
    $expectedHash = 'D684DD566FF286A4C4FC5615E06455058859F01E98142E2853468A9509AC3D70'
    if ((Get-FileHash -LiteralPath $archive -Algorithm SHA256).Hash -ne $expectedHash) {
        throw 'Expected the official Flowseal 2.0.0 ZIP.'
    }

    $dist = Split-Path -Parent $outputPath
    $staging = Join-Path $dist ('.package-' + [guid]::NewGuid().ToString('N'))
    $managerVersion = (Get-Item -LiteralPath $outputPath).VersionInfo.ProductVersion
    $packageName = "zapreticle-$managerVersion"
    $portable = Join-Path $staging $packageName
    $packageZip = Join-Path $dist "$packageName-portable.zip"
    New-Item -ItemType Directory -Path $staging | Out-Null
    try {
        Expand-Archive -LiteralPath $archive -DestinationPath $staging
        New-Item -ItemType Directory -Path $portable | Out-Null
        Move-Item -LiteralPath (Join-Path $staging 'zapret-discord-youtube-2.0.0') -Destination (Join-Path $portable 'zapret')
        Copy-Item -LiteralPath $outputPath -Destination (Join-Path $portable 'zapreticle.exe')
        Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'README.md') -Destination $portable
        $licenses = Join-Path $portable 'zapret/.tray-manager/licenses'
        New-Item -ItemType Directory -Path $licenses | Out-Null
        Copy-Item -LiteralPath (Join-Path $source 'fonts/LICENSE.txt') -Destination (Join-Path $licenses 'Syncopate-LICENSE.txt')
        Copy-Item -LiteralPath (Join-Path $source 'icons/LICENSE.txt') -Destination (Join-Path $licenses 'Phosphor-LICENSE.txt')
        Add-Type -AssemblyName System.IO.Compression.FileSystem
        $stagedZip = Join-Path $staging "$packageName-portable.zip"
        [IO.Compression.ZipFile]::CreateFromDirectory($portable, $stagedZip, [IO.Compression.CompressionLevel]::Optimal, $true)
        if (Test-Path -LiteralPath $packageZip) {
            [IO.File]::Replace($stagedZip, $packageZip, (Join-Path $staging 'previous.zip'))
        } else {
            Move-Item -LiteralPath $stagedZip -Destination $packageZip
        }
        Get-Item -LiteralPath $packageZip
    } finally {
        $resolvedStage = (Resolve-Path -LiteralPath $staging).Path
        if ((Split-Path -Parent $resolvedStage) -eq $dist -and
            (Split-Path -Leaf $resolvedStage) -match '^\.package-[0-9a-f]{32}$') {
            Remove-Item -LiteralPath $resolvedStage -Recurse -Force
        }
    }
}
