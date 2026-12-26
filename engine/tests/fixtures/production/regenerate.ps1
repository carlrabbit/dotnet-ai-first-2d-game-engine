<#
.SYNOPSIS
  Regenerates the committed schema-3 fixture packages with the pinned producer.
.DESCRIPTION
  Needs git, Bun and Blockbench. Every invocation clones the pinned revision into its own new
  temporary directory, produces there and removes only that directory. -Checkout names a local
  repository to clone from instead of the pinned URL; it is only read, never switched or written.
  Committed packages are replaced only after every selected package was produced.
#>
param(
    [string] $Checkout,
    [string] $Output = (Join-Path $PSScriptRoot '../packages'),
    [string[]] $Only
)
$ErrorActionPreference = 'Stop'
$engine = (Resolve-Path (Join-Path $PSScriptRoot '../../..')).Path
$pin = Get-Content (Join-Path $engine 'dependencies/sprite-bench.json') -Raw | ConvertFrom-Json

$source = if ($Checkout) { (Resolve-Path $Checkout).Path } else { $pin.url }

# Sources are workspace-relative paths of the pinned producer. The two files authored here are
# copied to $local inside the isolated checkout.
$local = '.tmp/m055'
$profiles = "$local/profiles.ts"
$terrain = 'productions/terrain_reference'
$humanoid = 'productions/motion_reference/humanoid.ts'
$modular = 'productions/spatial_reference/modular.ts'
$layeredProfiles = 'productions/spatial_reference/profiles.ts'
$tinted = 'productions/appearance_reference/tinted.ts'
$cupboard = 'productions/interaction_reference/cupboard.ts'

function Fixture([string] $source, [string[]] $select, [string] $profile, [string] $profileSource) {
    $arguments = @('--source', $source) + $select
    if ($profileSource) { $arguments += @('--profile-source', $profileSource) }
    , ($arguments + @('--profile', $profile))
}
function Clip([string] $asset, [string] $animation) { @('--asset', $asset, '--animation', $animation) }

$fixtures = [ordered]@{
    humanoid_overhead   = Fixture $humanoid (Clip 'worker' 'humanoid_reach') 'm054_overhead' $profiles
    humanoid_oblique    = Fixture $humanoid @('--asset', 'visitor') 'm054_oblique' $profiles
    escarpment_modules  = Fixture "$terrain/rock/escarpment.ts" @('--asset', 'escarpment_modules') 'm054_oblique' $profiles
    escarpment_combined = Fixture "$terrain/rock/escarpment.ts" @('--asset', 'escarpment_combined') 'm054_oblique' $profiles
    meadow_columns_top  = Fixture "$terrain/grid/meadow.ts" @('--asset', 'meadow_columns') 'm054_terrain_overhead' $profiles
    meadow_combined_top = Fixture "$terrain/grid/meadow.ts" @('--asset', 'meadow_combined') 'm054_terrain_overhead' $profiles
    # Independently produced appearance layers of one clothed adult, and their combined reference.
    layer_body          = Fixture $modular (Clip 'body' 'swing') 'layered' $layeredProfiles
    layer_clothing      = Fixture $modular (Clip 'clothing' 'swing') 'layered' $layeredProfiles
    layer_clothing_dyed = Fixture $modular (Clip 'clothing_dyed' 'swing') 'layered' $layeredProfiles
    layer_equipment     = Fixture $modular (Clip 'equipment' 'swing') 'layered' $layeredProfiles
    layer_combined      = Fixture $modular (Clip 'combined' 'swing') 'layered' $layeredProfiles
    layer_body_still    = Fixture $modular @('--asset', 'body') 'layered' $layeredProfiles
    layer_march         = Fixture $modular @('--composition', 'march') 'layered' $layeredProfiles
    # Recolorable materials.
    tint_detailed       = Fixture $tinted @('--composition', 'tinted_march') 'tint_review'
    tint_plain          = Fixture $tinted @('--composition', 'plain_march') 'tint_review'
    tint_painted        = Fixture $tinted @('--composition', 'painted_march') 'tint_review'
    tint_swatch         = Fixture "$local/swatch.ts" @('--asset', 'swatch') 'tint_review' $tinted
    # Authored interaction participants and the coordinated reference.
    cupboard_actor      = Fixture $cupboard (Clip 'worker' 'pull') 'actor_side'
    cupboard_cabinet    = Fixture $cupboard (Clip 'cabinet' 'cabinet_door') 'object_side'
    cupboard_locker     = Fixture $cupboard (Clip 'locker' 'locker_door') 'object_side'
    cupboard_rattle     = Fixture $cupboard (Clip 'locker' 'locker_rattle') 'object_side'
    cupboard_wave       = Fixture $cupboard (Clip 'worker' 'wave') 'object_side'
    cupboard_together   = Fixture $cupboard @('--composition', 'cupboard_interaction_oriented') 'actor_side'
}

New-Item -ItemType Directory -Force $Output | Out-Null
$Output = (Resolve-Path $Output).Path

# A new directory owned by this invocation. New-Item fails rather than reuse an existing one.
$owned = Join-Path ([IO.Path]::GetTempPath()) "m055-regenerate-$([guid]::NewGuid().ToString('N'))"
New-Item -ItemType Directory $owned | Out-Null
try {
    $producer = Join-Path $owned 'producer'
    git clone --quiet --no-checkout $source $producer
    if ($LASTEXITCODE) { throw "producer clone from $source failed" }
    git -C $producer checkout --quiet --detach $pin.revision
    if ($LASTEXITCODE) { throw "pinned revision $($pin.revision) is not available from $source" }

    # The producer requires sources inside its workspace. It records these relative paths in the
    # manifests, so the names stay fixed inside the invocation's own clone.
    $work = Join-Path $producer $local
    New-Item -ItemType Directory $work | Out-Null
    foreach ($file in 'profiles.ts', 'swatch.ts') { Copy-Item (Join-Path $PSScriptRoot $file) (Join-Path $work $file) }

    Push-Location $producer
    try {
        bun install --frozen-lockfile
        if ($LASTEXITCODE) { throw 'bun install failed' }
        $invocations = @()
        foreach ($name in $fixtures.Keys) {
            if ($Only -and $name -notin $Only) { continue }
            $arguments = @('produce', '--workspace', '.') + $fixtures[$name] + @('--out', "$local/$name")
            Write-Host "bun run asset -- $($arguments -join ' ')"
            bun run asset -- @arguments
            if ($LASTEXITCODE) { throw "produce failed for $name" }
            $invocations += [ordered]@{ package = $name; command = "bun run asset -- $($arguments -join ' ')" }
        }
    }
    finally { Pop-Location }

    # Only an existing package (a directory with a manifest) is ever replaced.
    foreach ($invocation in $invocations) {
        $destination = Join-Path $Output $invocation.package
        if ((Test-Path $destination) -and -not (Test-Path (Join-Path $destination 'manifest.json'))) {
            throw "$destination exists and is not a package; it was left unchanged"
        }
    }
    foreach ($invocation in $invocations) {
        $destination = Join-Path $Output $invocation.package
        if (Test-Path $destination) { Remove-Item -Recurse -Force $destination }
        Copy-Item -Recurse (Join-Path $work $invocation.package) $destination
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
finally { Remove-Item -Recurse -Force $owned }
