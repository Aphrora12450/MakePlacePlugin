[CmdletBinding()]
param(
    [ValidateSet('cn', 'global', 'both')]
    [string]$Flavor = 'both',

    [ValidateSet('Debug', 'Release')]
    [string]$Configuration = 'Release'
)

$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot
$solution = Join-Path $root 'MakePlacePlugin.sln'
$artifacts = Join-Path $root 'artifacts'
New-Item -ItemType Directory -Force -Path $artifacts | Out-Null

$flavors = if ($Flavor -eq 'both') { @('cn', 'global') } else { @($Flavor) }
$separator = [IO.Path]::DirectorySeparatorChar

foreach ($target in $flavors) {
    $useCn = if ($target -eq 'cn') { 'true' } else { 'false' }
    $outDir = Join-Path $artifacts $target
    if (Test-Path -LiteralPath $outDir) {
        Remove-Item -LiteralPath $outDir -Recurse -Force
    }
    New-Item -ItemType Directory -Force -Path $outDir | Out-Null

    Write-Host "Building $target ($Configuration) with Use_Dalamud_CN=$useCn ..."
    $buildArgs = @(
        'build', $solution,
        '--configuration', $Configuration,
        '--nologo',
        "--property:Use_Dalamud_CN=$useCn",
        "--property:OutputPath=$outDir$separator"
    )
    & dotnet @buildArgs
    if ($LASTEXITCODE -ne 0) {
        throw "dotnet build failed for $target (exit code $LASTEXITCODE)"
    }

    $package = Join-Path $outDir 'MakePlacePlugin\latest.zip'
    if (-not (Test-Path -LiteralPath $package)) {
        throw "Expected Dalamud package not found: $package"
    }
    $namedPackage = Join-Path $artifacts "MakePlacePlugin-$target.zip"
    Copy-Item -LiteralPath $package -Destination $namedPackage -Force
    Write-Host "  DLL:     $(Join-Path $outDir 'MakePlacePlugin.dll')"
    Write-Host "  Package: $namedPackage"
}
