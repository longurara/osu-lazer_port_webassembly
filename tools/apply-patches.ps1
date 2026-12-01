# Puts the web patches (patches/*.patch) onto the osu / osu-framework submodules.
#   ./tools/apply-patches.ps1           apply onto a clean submodule checkout
#   ./tools/apply-patches.ps1 -Export   regenerate the patch files from the current submodule changes
param([switch]$Export)
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent

foreach ($name in 'osu', 'osu-framework') {
    $dir = Join-Path $root "external/$name"
    $patch = Join-Path $root "patches/$name.patch"

    if ($Export) {
        git -C $dir add -A -- . ':(exclude)**/obj-web/**'
        # cmd redirection keeps the diff bytes as-is (PowerShell 5.1 pipes would re-encode them)
        cmd /c "git -C `"$dir`" diff --cached --binary > `"$patch`""
        git -C $dir reset -q
        Write-Host "exported ${name} -> patches/$name.patch"
        continue
    }

    git -C $dir apply --check --whitespace=nowarn $patch 2>$null
    if ($LASTEXITCODE -ne 0) {
        git -C $dir apply --check --reverse --whitespace=nowarn $patch 2>$null
        if ($LASTEXITCODE -eq 0) { Write-Host "${name}: already patched"; continue }
        throw "${name}: patch does not apply. Run 'git submodule update --init' on a clean checkout first."
    }
    git -C $dir apply --whitespace=nowarn $patch
    if ($LASTEXITCODE -ne 0) { throw "${name}: git apply failed" }
    Write-Host "${name}: patched"
}
