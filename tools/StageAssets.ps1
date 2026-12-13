param(
    [ValidateSet("Debug", "Release")]
    [string]$Configuration = "Release"
)

$ErrorActionPreference = "Stop"

$repoRoot = Split-Path -Parent $PSScriptRoot
$projectPath = Join-Path $PSScriptRoot "AssetSeeder\AssetSeeder.csproj"

if (-not (Test-Path $projectPath)) {
    throw "AssetSeeder project not found at '$projectPath'."
}

Push-Location $repoRoot
try {
    & dotnet run --project $projectPath -c $Configuration
    if ($LASTEXITCODE -ne 0) {
        throw "AssetSeeder failed with exit code $LASTEXITCODE."
    }
} finally {
    Pop-Location
}
