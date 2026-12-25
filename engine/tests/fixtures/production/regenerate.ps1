<#
.SYNOPSIS
  Regenerates the committed schema-3 fixture packages with the pinned producer.
.DESCRIPTION
  Needs git, Bun and Blockbench. Uses -Checkout when it is a clean checkout at the pinned revision,
  otherwise clones into artifacts/greenfield/producer. An existing checkout is never switched.
  Packages are produced into new directories and then moved over the committed ones.
#>
param(
    [string] $Checkout,
    [string] $Output = (Join-Path $PSScriptRoot '../packages'),
    [string[]] $Only
)
$ErrorActionPreference = 'Stop'
$engine = (Resolve-Path (Join-Path $PSScriptRoot '../../..')).Path
$pin = Get-Content (Join-Path $engine 'dependencies/sprite-bench.json') -Raw | ConvertFrom-Json

if (-not $Checkout) {
    $Checkout = Join-Path $engine '../artifacts/greenfield/producer'
    if (-not (Test-Path $Checkout)) {
        git clone --quiet $pin.url $Checkout
        if ($LASTEXITCODE) { throw 'producer clone failed' }
        git -C $Checkout checkout --quiet $pin.revision
        if ($LASTEXITCODE) { throw 'producer checkout failed' }
    }
}
$Checkout = (Resolve-Path $Checkout).Path
$head = git -C $Checkout rev-parse HEAD
if ($head -ne $pin.revision) { throw "producer checkout is at $head, pinned $($pin.revision)" }
if (git -C $Checkout status --porcelain --untracked-files=no) { throw 'producer checkout has local changes' }

$terrain = 'productions/terrain_reference'
$humanoid = 'productions/motion_reference/humanoid.ts'
$fixtures = [ordered]@{
    humanoid_overhead   = @($humanoid, 'worker', 'overhead', 'humanoid_reach')
    humanoid_oblique    = @($humanoid, 'visitor', 'oblique', '')
    escarpment_modules  = @("$terrain/rock/escarpment.ts", 'escarpment_modules', 'oblique', '')
    escarpment_combined = @("$terrain/rock/escarpment.ts", 'escarpment_combined', 'oblique', '')
    meadow_columns_top  = @("$terrain/grid/meadow.ts", 'meadow_columns', 'terrain_overhead', '')
    meadow_combined_top = @("$terrain/grid/meadow.ts", 'meadow_combined', 'terrain_overhead', '')
}

# The producer requires profile sources inside its workspace; .tmp/ is ignored by the producer.
$work = Join-Path $Checkout '.tmp/m054'
if (Test-Path $work) { Remove-Item -Recurse -Force $work }
New-Item -ItemType Directory -Force $work | Out-Null
Copy-Item (Join-Path $PSScriptRoot 'profiles.ts') (Join-Path $work 'profiles.ts')
New-Item -ItemType Directory -Force $Output | Out-Null
$Output = (Resolve-Path $Output).Path

Push-Location $Checkout
try {
    bun install --frozen-lockfile
    if ($LASTEXITCODE) { throw 'bun install failed' }
    $invocations = @()
    foreach ($name in $fixtures.Keys) {
        if ($Only -and $name -notin $Only) { continue }
        $source, $asset, $profile, $animation = $fixtures[$name]
        $arguments = @(
            'produce', '--workspace', '.', '--source', $source, '--asset', $asset,
            '--source', '.tmp/m054/profiles.ts', '--profile', "m054_$profile")
        if ($animation) { $arguments += @('--animation', $animation) }
        $arguments += @('--out', ".tmp/m054/$name")
        Write-Host "bun run asset -- $($arguments -join ' ')"
        bun run asset -- @arguments
        if ($LASTEXITCODE) { throw "produce failed for $name" }
        $destination = Join-Path $Output $name
        if (Test-Path $destination) { Remove-Item -Recurse -Force $destination }
        Move-Item (Join-Path $work $name) $destination
        $invocations += [ordered]@{ package = $name; command = "bun run asset -- $($arguments -join ' ')" }
    }
    if (-not $Only) {
        $blockbench = $env:BLOCKBENCH_EXE ?? "$env:LOCALAPPDATA/Programs/Blockbench/Blockbench.exe"
        [ordered]@{
            producer    = $pin.url
            revision    = $pin.revision
            schema      = $pin.packageSchemaVersion
            bun         = (bun --version)
            blockbench  = (Get-Item $blockbench).VersionInfo.ProductVersion
            host        = [System.Runtime.InteropServices.RuntimeInformation]::OSDescription
            invocations = $invocations
        } | ConvertTo-Json -Depth 4 | Set-Content (Join-Path $Output 'provenance.json')
    }
}
finally { Pop-Location }
