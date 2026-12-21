param(
    [string]$Runtime = 'win-x64',
    [string]$Configuration = 'Release',
    [string]$Output = ''
)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
if ([string]::IsNullOrWhiteSpace($Output)) {
    $Output = Join-Path $root "artifacts\publish\$Runtime"
}
$project = Join-Path $root 'SystemControlPanel\SystemControlPanel.csproj'
Write-Host "Publishing $project -> $Output ($Runtime, self-contained)"
dotnet publish $project -c $Configuration -r $Runtime --self-contained true -p:PublishSingleFile=false -p:DebugType=None -p:DebugSymbols=false -o $Output
if ($LASTEXITCODE -ne 0) { throw "Publish failed (exit code $LASTEXITCODE)." }
Write-Host "Done: $(Join-Path $Output 'SystemControlPanel.exe')"
