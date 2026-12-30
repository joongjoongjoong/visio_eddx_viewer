param(
    [string]$ExePath = (Join-Path $PSScriptRoot '..\bin\Release\net48\visio_eddx_viewer.exe'),
    [string]$ProjectPath = (Join-Path $PSScriptRoot '..\EddxViewer.csproj'),
    [string]$ManifestPath = (Join-Path $PSScriptRoot '..\app.manifest')
)

$ErrorActionPreference = 'Stop'

function ConvertTo-NormalizedVersion {
    param([string]$VersionText, [string]$SourceLabel)
    if ([string]::IsNullOrWhiteSpace($VersionText)) {
        throw "Version value is missing in $SourceLabel."
    }

    $trimmed = $VersionText.Trim()
    if ($trimmed.StartsWith('v') -or $trimmed.StartsWith('V')) {
        $trimmed = $trimmed.Substring(1)
    }

    $parsed = $null
    if (-not [System.Version]::TryParse($trimmed, [ref]$parsed)) {
        throw "Invalid version '$VersionText' in $SourceLabel."
    }

    $build = [Math]::Max(0, $parsed.Build)
    $revision = [Math]::Max(0, $parsed.Revision)
    return New-Object System.Version($parsed.Major, $parsed.Minor, $build, $revision)
}

function Format-ReleaseVersion {
    param([System.Version]$Version)
    if ($Version.Revision -eq 0) {
        return "$($Version.Major).$($Version.Minor).$($Version.Build)"
    }
    return "$($Version.Major).$($Version.Minor).$($Version.Build).$($Version.Revision)"
}

$resolvedExe = [System.IO.Path]::GetFullPath($ExePath)
$resolvedProject = [System.IO.Path]::GetFullPath($ProjectPath)
$resolvedManifest = [System.IO.Path]::GetFullPath($ManifestPath)

if (-not (Test-Path -LiteralPath $resolvedExe -PathType Leaf)) {
    throw "Executable not found: $resolvedExe"
}
if (-not (Test-Path -LiteralPath $resolvedProject -PathType Leaf)) {
    throw "Project file not found: $resolvedProject"
}
if (-not (Test-Path -LiteralPath $resolvedManifest -PathType Leaf)) {
    throw "Manifest file not found: $resolvedManifest"
}

[xml]$projectXml = Get-Content -LiteralPath $resolvedProject -Raw -Encoding UTF8
$csprojVersionNode = $projectXml.SelectSingleNode('//*[local-name()="PropertyGroup"]/*[local-name()="Version"]')
if ($null -eq $csprojVersionNode) {
    throw "Could not find <Version> element in $resolvedProject."
}
$csprojVersion = ConvertTo-NormalizedVersion -VersionText $csprojVersionNode.InnerText -SourceLabel 'EddxViewer.csproj'

[xml]$manifestXml = Get-Content -LiteralPath $resolvedManifest -Raw -Encoding UTF8
$identityNode = $manifestXml.SelectSingleNode('//*[local-name()="assemblyIdentity"]')
if ($null -eq $identityNode -or $null -eq $identityNode.Attributes['version']) {
    throw "Could not find assemblyIdentity/@version in $resolvedManifest."
}
$manifestVersion = ConvertTo-NormalizedVersion -VersionText $identityNode.Attributes['version'].Value -SourceLabel 'app.manifest'

$exeFileVersionText = (Get-Item -LiteralPath $resolvedExe).VersionInfo.FileVersion
$exeVersion = ConvertTo-NormalizedVersion -VersionText $exeFileVersionText -SourceLabel 'visio_eddx_viewer.exe FileVersion'

if ($csprojVersion -ne $manifestVersion -or $csprojVersion -ne $exeVersion) {
    throw ("Version mismatch detected: csproj={0}, app.manifest={1}, exe={2}. Synchronize all three before publishing." -f $csprojVersion, $manifestVersion, $exeVersion)
}

$hash = (Get-FileHash -LiteralPath $resolvedExe -Algorithm SHA256).Hash.ToLowerInvariant()
$exeFileName = [System.IO.Path]::GetFileName($resolvedExe)
$shaPath = "$resolvedExe.sha256"
$utf8NoBom = New-Object System.Text.UTF8Encoding($false)
[System.IO.File]::WriteAllText($shaPath, "$hash  $exeFileName`n", $utf8NoBom)

$releaseTag = 'v' + (Format-ReleaseVersion -Version $csprojVersion)
Write-Host "[OK] Version aligned: $releaseTag"
Write-Host "[OK] SHA-256 generated: $shaPath"
Write-Host "     Hash: $hash"
Write-Host "     Upload both assets to GitHub Release '$releaseTag':"
Write-Host "       1. $exeFileName"
Write-Host "       2. $exeFileName.sha256"
