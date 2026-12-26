<#
.SYNOPSIS
  Regenerates the committed M059 physical fixtures with the pinned producer.
.DESCRIPTION
  Needs git, Bun and, for the yard packages, Blockbench. The shell survey is the producer's own
  source and is computed without an editor. Every invocation clones the pinned revision into its own
  new temporary directory, produces there and removes only that directory. -Checkout names a local
  repository to clone from instead of the pinned URL; it is only read. -SurveyOnly skips Blockbench.
#>
param(
    [string] $Checkout,
    [string] $Output = (Join-Path $PSScriptRoot '../spatial'),
    [switch] $SurveyOnly
)
$ErrorActionPreference = 'Stop'
$engine = (Resolve-Path (Join-Path $PSScriptRoot '../../..')).Path
$pin = Get-Content (Join-Path $engine 'dependencies/sprite-bench.json') -Raw | ConvertFrom-Json
$source = if ($Checkout) { (Resolve-Path $Checkout).Path } else { $pin.url }
$local = '.tmp/m059'

$fixtures = [ordered]@{
    shell_survey = @('--source', 'productions/spatial_reference/building.ts', '--asset', 'shell', '--profile', 'shell_survey')
}
if (-not $SurveyOnly) {
    foreach ($asset in 'barricade', 'gate_closed', 'gate_open') {
        foreach ($profile in 'yard_top', 'yard_iso') {
            $fixtures["$($asset)_$($profile.Substring(5))"] = @('--source', "$local/physical.ts", '--asset', $asset, '--profile', $profile)
        }
    }
    $fixtures['barricade_mixed'] = @('--source', "$local/physical.ts", '--asset', 'barricade', '--profile', 'yard_mixed')
}

New-Item -ItemType Directory -Force $Output | Out-Null
$Output = (Resolve-Path $Output).Path
$owned = Join-Path ([IO.Path]::GetTempPath()) "m059-regenerate-$([guid]::NewGuid().ToString('N'))"
New-Item -ItemType Directory $owned | Out-Null
try {
    $producer = Join-Path $owned 'producer'
    git clone --quiet --no-checkout $source $producer
    if ($LASTEXITCODE) { throw "producer clone from $source failed" }
    git -C $producer checkout --quiet --detach $pin.revision
    if ($LASTEXITCODE) { throw "pinned revision $($pin.revision) is not available from $source" }

    $work = Join-Path $producer $local
    New-Item -ItemType Directory $work | Out-Null
    Copy-Item (Join-Path $PSScriptRoot 'physical.ts') (Join-Path $work 'physical.ts')

    Push-Location $producer
    try {
        bun install --frozen-lockfile
        if ($LASTEXITCODE) { throw 'bun install failed' }
        $invocations = @()
        foreach ($name in $fixtures.Keys) {
            $arguments = @('produce', '--workspace', '.') + $fixtures[$name] + @('--out', "$local/$name")
            Write-Host "bun run asset -- $($arguments -join ' ')"
            bun run asset -- @arguments
            if ($LASTEXITCODE) { throw "produce failed for $name" }
            $invocations += [ordered]@{ package = $name; command = "bun run asset -- $($arguments -join ' ')" }
        }
    }
    finally { Pop-Location }

    foreach ($invocation in $invocations) {
        $destination = Join-Path $Output $invocation.package
        if ((Test-Path $destination) -and -not (Test-Path (Join-Path $destination 'manifest.json'))) {
            throw "$destination exists and is not a package; it was left unchanged"
        }
    }
    $packages = @()
    foreach ($invocation in $invocations) {
        $destination = Join-Path $Output $invocation.package
        if (Test-Path $destination) { Remove-Item -Recurse -Force $destination }
        Copy-Item -Recurse (Join-Path $work $invocation.package) $destination
        $files = Get-ChildItem $destination -Recurse -File
        $packages += [ordered]@{
            package        = $invocation.package
            command        = $invocation.command
            files          = $files.Count
            bytes          = ($files | Measure-Object Length -Sum).Sum
            manifestSha256 = (Get-FileHash (Join-Path $destination 'manifest.json') -Algorithm SHA256).Hash.ToLowerInvariant()
        }
    }
    if (-not $SurveyOnly) {
        $blockbench = $env:BLOCKBENCH_EXE ?? "$env:LOCALAPPDATA/Programs/Blockbench/Blockbench.exe"
        [ordered]@{
            producer   = $pin.url
            revision   = $pin.revision
            schema     = $pin.packageSchemaVersion
            bun        = (bun --version)
            blockbench = (Get-Item $blockbench).VersionInfo.ProductVersion
            host       = [System.Runtime.InteropServices.RuntimeInformation]::OSDescription
            packages   = $packages
        } | ConvertTo-Json -Depth 4 | Set-Content (Join-Path $Output 'provenance.json')
    }
}
finally { Remove-Item -Recurse -Force $owned }
