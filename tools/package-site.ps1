# Packages the AOT publish output as a self-contained static folder that any static host can serve
# (e.g. a sub-path like /osu/ of another site).
#
#  - copies only the _framework files the current dotnet.js references (publish dirs accumulate stale builds),
#    skipping .gz/.br and symbol files
#  - splits files larger than -ChunkMB into <name>.partN and writes split-manifest.json (main.js reassembles them)
#  - adds index.html, main.js, osu-web.js and the precompiled shader cache
#
#  - with -Page/-BaseHref, also writes a copy of index.html with <base href> so the game can be opened from a
#    clean URL outside its folder (e.g. Vercel cleanUrls: /osu -> osu.html, files under /osu/)
#
# Usage: tools/package-site.ps1 -Out <dir> [-ChunkMB 20] [-Page <file.html> -BaseHref /osu/]
param(
    [Parameter(Mandatory)] [string] $Out,
    [int] $ChunkMB = 20,
    [string] $Page,
    [string] $BaseHref
)
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$publish = Join-Path $root 'src/osu.Web/bin/publish-aot/wwwroot'
$framework = Join-Path $publish '_framework'
if (-not (Test-Path (Join-Path $framework 'dotnet.js'))) { throw "No AOT publish at $publish - run tools/build-web.ps1 -Mode Aot first." }

if (Test-Path $Out) { Remove-Item $Out -Recurse -Force }
$outFramework = Join-Path $Out '_framework'
New-Item -ItemType Directory -Force $outFramework | Out-Null

$dotnetJs = Get-Content (Join-Path $framework 'dotnet.js') -Raw
$files = Get-ChildItem $framework -File | Where-Object {
    $_.Extension -notin '.gz', '.br' -and $_.Name -notlike '*.symbols' -and
    ($_.Name -eq 'dotnet.js' -or $dotnetJs.Contains($_.Name))
}

$chunk = $ChunkMB * 1MB
$split = [ordered]@{}
foreach ($f in $files) {
    if ($f.Length -le $chunk) { Copy-Item $f.FullName $outFramework; continue }

    $parts = @()
    $buffer = New-Object byte[] $chunk
    $in = [IO.File]::OpenRead($f.FullName)
    try {
        $i = 0
        while (($read = $in.Read($buffer, 0, $chunk)) -gt 0) {
            # fill the buffer completely so every part except the last is exactly ChunkMB
            while ($read -lt $chunk) { $n = $in.Read($buffer, $read, $chunk - $read); if ($n -le 0) { break }; $read += $n }
            $name = "$($f.Name).part$i"
            $outFile = [IO.File]::Create((Join-Path $outFramework $name))
            try { $outFile.Write($buffer, 0, $read) } finally { $outFile.Dispose() }
            $parts += $name
            $i++
        }
    } finally { $in.Dispose() }
    $split[$f.Name] = $parts
}
[IO.File]::WriteAllText((Join-Path $Out 'split-manifest.json'), ($split | ConvertTo-Json -Depth 3), (New-Object Text.UTF8Encoding $false))

Copy-Item (Join-Path $root 'src/osu.Web/wwwroot/index.html') $Out
Copy-Item (Join-Path $root 'src/osu.Web/wwwroot/main.js') $Out
Copy-Item (Join-Path $root 'src/web/osu-web.js') $Out
New-Item -ItemType Directory -Force (Join-Path $Out 'shader-cache') | Out-Null
Copy-Item (Join-Path $root 'assets/shader-cache/*.b64') (Join-Path $Out 'shader-cache')

if ($Page) {
    if (-not $BaseHref) { throw '-Page needs -BaseHref' }
    $html = Get-Content (Join-Path $Out 'index.html') -Raw
    $html = $html.Replace('<meta charset="utf-8">', "<meta charset=`"utf-8`">`n  <base href=`"$BaseHref`">")
    [IO.File]::WriteAllText($Page, $html, (New-Object Text.UTF8Encoding $false))
    "Wrote $Page (base $BaseHref)"
}

$all = Get-ChildItem $Out -Recurse -File
$largest = ($all | Measure-Object Length -Maximum).Maximum
"Packaged $($files.Count) framework files ($($split.Count) split) into $Out"
"Total: $($all.Count) files, $([math]::Round(($all | Measure-Object Length -Sum).Sum / 1MB, 1)) MB, largest $([math]::Round($largest / 1MB, 1)) MB"
