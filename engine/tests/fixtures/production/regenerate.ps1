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

New-Item -ItemType Directory -Force $Output | Out-Null
$Output = (Resolve-Path $Output).Path

# A new directory owned by this invocation. New-Item fails rather than reuse an existing one.
$owned = Join-Path ([IO.Path]::GetTempPath()) "m054-regenerate-$([guid]::NewGuid().ToString('N'))"
New-Item -ItemType Directory $owned | Out-Null
try {
    $producer = Join-Path $owned 'producer'
    git clone --quiet --no-checkout $source $producer
    if ($LASTEXITCODE) { throw "producer clone from $source failed" }
    git -C $producer checkout --quiet --detach $pin.revision
    if ($LASTEXITCODE) { throw "pinned revision $($pin.revision) is not available from $source" }

    # The producer requires profile sources inside its workspace. It records this relative path in
    # every manifest, so the name stays fixed inside the invocation's own clone.
    $work = Join-Path $producer '.tmp/m054'
    New-Item -ItemType Directory $work | Out-Null
    Copy-Item (Join-Path $PSScriptRoot 'profiles.ts') (Join-Path $work 'profiles.ts')

    Push-Location $producer
    try {
        bun install --frozen-lockfile
        if ($LASTEXITCODE) { throw 'bun install failed' }
        $invocations = @()
        foreach ($name in $fixtures.Keys) {
            if ($Only -and $name -notin $Only) { continue }
            $module, $asset, $profile, $animation = $fixtures[$name]
            $arguments = @(
                'produce', '--workspace', '.', '--source', $module, '--asset', $asset,
                '--source', '.tmp/m054/profiles.ts', '--profile', "m054_$profile")
            if ($animation) { $arguments += @('--animation', $animation) }
            $arguments += @('--out', ".tmp/m054/$name")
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
