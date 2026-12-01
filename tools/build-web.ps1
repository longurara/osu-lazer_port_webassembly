<#
.SYNOPSIS
  Builds the osu! WebAssembly app.

.DESCRIPTION
  -Mode Debug    : fast build, interpreted, debug asserts (slow at runtime).
  -Mode Release  : interpreted Release build (good for iterating on gameplay).
  -Mode Aot      : AOT-compiled publish into src/osu.Web/bin/publish-aot (slow build, fast runtime).

  The OsuWeb=true property switches osu.Game to the managed Realm shim (src/Realms.Web) and the OSU_WEB define,
  with separate obj-web/bin-web outputs so desktop builds of the same sources are unaffected.

.EXAMPLE
  ./tools/build-web.ps1 -Mode Release
#>
param(
    [ValidateSet('Debug', 'Release', 'Aot')]
    [string]$Mode = 'Release',
    [string]$Project = 'src/osu.Web'
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
Set-Location $root

if (-not (Get-Command dotnet -ErrorAction SilentlyContinue)) {
    $env:PATH = "C:\Program Files\dotnet;$env:PATH"
}

$sw = [Diagnostics.Stopwatch]::StartNew()

switch ($Mode) {
    'Debug'   { dotnet build $Project -c Debug -p:OsuWeb=true -nologo -v q }
    'Release' { dotnet build $Project -c Release -p:OsuWeb=true -nologo -v q }
    'Aot'     { dotnet publish $Project -c Release -p:OsuWeb=true -o "$Project/bin/publish-aot" -nologo -v q }
}

if ($LASTEXITCODE -ne 0) { throw "Build failed ($Mode)." }

if ($Mode -eq 'Aot') {
    # Place the wasm symbol map (WasmEmitSymbolMap) next to the fingerprinted wasm, where window.__profile looks for it.
    $framework = "$Project/bin/publish-aot/wwwroot/_framework"
    $symbols = "$Project/obj/Release/net10.0/wasm/for-publish/dotnet.native.js.symbols"
    $wasm = Select-String -Path "$framework/dotnet.js" -Pattern 'dotnet\.native\.[a-z0-9]+\.wasm' | Select-Object -First 1
    if ($wasm -and (Test-Path $symbols)) {
        $name = $wasm.Matches[0].Value -replace '\.wasm$', '.js.symbols'
        Copy-Item $symbols "$framework/$name" -Force
    }
}

Write-Host "Built $Project ($Mode) in $($sw.Elapsed)."
