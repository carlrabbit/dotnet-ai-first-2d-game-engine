<#
.SYNOPSIS
  Regenerates the committed baked particle effect fixture and its opaque companion sprite.
.DESCRIPTION
  Needs git, Bun and Blockbench. Clones the pinned producer into its own new temporary directory,
  produces there and removes only that directory. -Checkout names a local repository to clone from
  instead of the pinned URL; it is only read. Committed packages are replaced only after both were
  produced. The physical fixtures of ../packages and their provenance are not touched.
#>
param(
    [string] $Checkout,
    [string] $Output = (Join-Path $PSScriptRoot '../effects')
)
$ErrorActionPreference = 'Stop'
$engine = (Resolve-Path (Join-Path $PSScriptRoot '../../..')).Path
$pin = Get-Content (Join-Path $engine 'dependencies/sprite-bench.json') -Raw | ConvertFrom-Json
$source = if ($Checkout) { (Resolve-Path $Checkout).Path } else { $pin.url }

$local = '.tmp/m057'
$fixtures = [ordered]@{
    smoke_baked = @('--source', 'productions/particle_reference/smoke.ts', '--effect', 'smoke', '--profile', 'review', '--animate')
    smoke_stage = @('--source', 'productions/motion_reference/humanoid.ts', '--asset', 'visitor', '--profile-source', "$local/effect-profiles.ts", '--profile', 'm057_particle_stage')
}

New-Item -ItemType Directory -Force $Output | Out-Null
$Output = (Resolve-Path $Output).Path

$owned = Join-Path ([IO.Path]::GetTempPath()) "m057-regenerate-$([guid]::NewGuid().ToString('N'))"
New-Item -ItemType Directory $owned | Out-Null
try {
    $producer = Join-Path $owned 'producer'
    git clone --quiet --no-checkout $source $producer
    if ($LASTEXITCODE) { throw "producer clone from $source failed" }
    git -C $producer checkout --quiet --detach $pin.revision
    if ($LASTEXITCODE) { throw "pinned revision $($pin.revision) is not available from $source" }

    $work = Join-Path $producer $local
    New-Item -ItemType Directory $work | Out-Null
    Copy-Item (Join-Path $PSScriptRoot 'effect-profiles.ts') (Join-Path $work 'effect-profiles.ts')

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
    foreach ($invocation in $invocations) {
        $destination = Join-Path $Output $invocation.package
        if (Test-Path $destination) { Remove-Item -Recurse -Force $destination }
        Copy-Item -Recurse (Join-Path $work $invocation.package) $destination

        # Content identity: the manifest, and a digest over "path:sha256" of every file in ordinal order.
        $files = Get-ChildItem -Recurse -File $destination
        [string[]] $lines = $files | ForEach-Object {
            "$([IO.Path]::GetRelativePath($destination, $_.FullName).Replace('\', '/')):$((Get-FileHash $_.FullName -Algorithm SHA256).Hash.ToLowerInvariant())"
        }
        [Array]::Sort($lines, [StringComparer]::Ordinal)
        $digest = [Security.Cryptography.SHA256]::HashData([Text.Encoding]::UTF8.GetBytes(($lines -join "`n")))
        $invocation.files = $files.Count
        $invocation.bytes = ($files | Measure-Object Length -Sum).Sum
        $invocation.manifestSha256 = (Get-FileHash (Join-Path $destination 'manifest.json') -Algorithm SHA256).Hash.ToLowerInvariant()
        $invocation.contentSha256 = [Convert]::ToHexString($digest).ToLowerInvariant()
    }
    $blockbench = $env:BLOCKBENCH_EXE ?? "$env:LOCALAPPDATA/Programs/Blockbench/Blockbench.exe"
    [ordered]@{
        producer                 = $pin.url
        revision                 = $pin.revision
        packageSchemaVersion     = $pin.packageSchemaVersion
        bakedEffectSchemaVersion = $pin.bakedEffectSchemaVersion
        bun                      = (bun --version)
        blockbench               = (Get-Item $blockbench).VersionInfo.ProductVersion
        host                     = [System.Runtime.InteropServices.RuntimeInformation]::OSDescription
        selectedProfiles         = [ordered]@{ smoke_baked = 'review'; smoke_stage = 'm057_particle_stage' }
        invocations              = $invocations
    } | ConvertTo-Json -Depth 4 | Set-Content (Join-Path $Output 'provenance.json')
}
finally { Remove-Item -Recurse -Force $owned }
