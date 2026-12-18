param(
    [string]$Version
)

$ErrorActionPreference = 'Stop'

if ([string]::IsNullOrWhiteSpace($Version)) {
    $Version = (Get-Content -LiteralPath (Join-Path $PSScriptRoot 'VERSION') -Raw).Trim()
}
if ($Version.StartsWith('v', [StringComparison]::OrdinalIgnoreCase)) {
    $Version = $Version.Substring(1)
}
if ($Version -notmatch '^\d+\.\d+\.\d+$') {
    throw 'Die Version muss im Format 1.2.3 angegeben werden.'
}

$parts = $Version.Split('.')
$assemblyVersion = "$($parts[0]).$($parts[1]).$($parts[2]).0"
$buildFolder = Join-Path $PSScriptRoot '.blockbase-build'
New-Item -ItemType Directory -Path $buildFolder -Force | Out-Null
$versionSource = Join-Path $buildFolder 'BuildVersion.cs'
$source = @"
using System.Reflection;
[assembly: AssemblyVersion("$assemblyVersion")]
[assembly: AssemblyFileVersion("$assemblyVersion")]
internal static class BuildVersion
{
    internal const string Version = "$Version";
}
"@
[System.IO.File]::WriteAllText($versionSource, $source, [System.Text.UTF8Encoding]::new($false))

$compiler = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
if (-not (Test-Path -LiteralPath $compiler)) {
    throw "Der C#-Compiler wurde nicht gefunden: $compiler"
}

$launcherArgs = @(
    '/nologo', '/target:winexe', '/platform:x64', '/optimize+',
    '/win32icon:BlockBase.ico', '/resource:BlockBase-icon.png,BlockBaseLogo',
    "/out:$(Join-Path $PSScriptRoot 'BlockBase.exe')",
    '/reference:System.dll', '/reference:System.Core.dll', '/reference:System.Drawing.dll',
    '/reference:System.Windows.Forms.dll', '/reference:System.Web.Extensions.dll', '/reference:System.Xml.dll',
    '/reference:System.IO.Compression.dll', '/reference:System.IO.Compression.FileSystem.dll',
    'BlockBase.cs', $versionSource
)
Push-Location $PSScriptRoot
try {
    & $compiler @launcherArgs
    if ($LASTEXITCODE -ne 0) { throw "BlockBase.exe konnte nicht gebaut werden (Fehlercode $LASTEXITCODE)." }

    $setupArgs = @(
        '/nologo', '/target:winexe', '/platform:x64', '/optimize+',
        '/win32icon:BlockBase.ico', '/resource:BlockBase-icon.png,BlockBaseLogo',
        '/resource:BlockBase.exe,BlockBasePayload',
        "/out:$(Join-Path $PSScriptRoot 'BlockBase-Setup.exe')",
        '/reference:System.dll', '/reference:System.Core.dll', '/reference:System.Drawing.dll',
        '/reference:System.Windows.Forms.dll', '/reference:Microsoft.CSharp.dll',
        'BlockBaseSetup.cs', $versionSource
    )
    & $compiler @setupArgs
    if ($LASTEXITCODE -ne 0) { throw "BlockBase-Setup.exe konnte nicht gebaut werden (Fehlercode $LASTEXITCODE)." }
}
finally {
    Pop-Location
}

Write-Host "BlockBase $Version wurde gebaut."
