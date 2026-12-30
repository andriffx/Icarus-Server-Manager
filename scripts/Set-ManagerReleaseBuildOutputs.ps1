# Resolve the version once for both GitHub Actions jobs. Branch names never act as tags.
param(
    [string] $RefName = $env:GITHUB_REF_NAME,
    [ValidateSet('branch', 'tag')]
    [string] $RefType = $env:GITHUB_REF_TYPE,
    [string] $OutputFile = $env:GITHUB_OUTPUT
)

$ErrorActionPreference = 'Stop'
if ([string]::IsNullOrWhiteSpace($OutputFile)) { throw 'GITHUB_OUTPUT is not set.' }

if ($RefType -eq 'tag') {
    if ($RefName -cnotmatch '^(?:manager-)?v([0-9]+\.[0-9]+\.[0-9]+)$') {
        throw "Expected manager-vX.Y.Z or vX.Y.Z, got '$RefName'."
    }
    $version = $Matches[1]
    $tag = $RefName
}
else {
    $props = [xml](Get-Content -Raw (Join-Path $PSScriptRoot '../Directory.Build.props'))
    $version = $props.SelectSingleNode('/Project/PropertyGroup/ManagerVersion').InnerText
    $tag = "manager-v$version"
}

if ($version -notmatch '^[0-9]+\.[0-9]+\.[0-9]+$' -or ([version]$version).ToString() -ne $version) {
    throw "Invalid manager version '$version'."
}

"semver=$version", "package=IcarusServerManager-$tag-win-x64" |
    Add-Content -LiteralPath $OutputFile -Encoding utf8
Write-Host "Building Icarus Server Manager $version ($RefType '$RefName')."
