[CmdletBinding()]
param([switch]$ManagedOnly, [switch]$SkipRestore)
$ErrorActionPreference = 'Stop'
Push-Location -LiteralPath $PSScriptRoot
try {
    if (-not $ManagedOnly) {
        & rustc --edition 2021 --crate-type cdylib -C opt-level=3 -C panic=abort -C strip=symbols native/search.rs -o native/LocalDeskText.dll
        if ($LASTEXITCODE -ne 0) { throw 'Native text build failed' }
    }
    if (-not $SkipRestore) {
        & dotnet restore LocalDesk.csproj --locked-mode
        if ($LASTEXITCODE -ne 0) { throw 'NuGet restore failed' }
    }
    $variant = if ($ManagedOnly) { 'managed' } else { 'native' }
    $dest = Join-Path $PSScriptRoot "artifacts/$variant"
    & dotnet publish LocalDesk.csproj -c Release --no-restore -o $dest -p:UseLocalDeskNative=$(-not $ManagedOnly)
    if ($LASTEXITCODE -ne 0) { throw 'LocalDesk publish failed' }
    Write-Output "Built $dest"
} finally {
    Pop-Location
}
