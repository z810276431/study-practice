#Requires -Version 5.1
# 本地打包回归：在隔离源目录验证清单与 ZIP，不执行发版脚本。
param([Parameter(Mandatory=$true)][string]$SourceRoot)
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version 2.0
$SourceRoot = [IO.Path]::GetFullPath($SourceRoot)
$package = & (Join-Path $SourceRoot 'package.ps1') -SourceRoot $SourceRoot
$manifest = [IO.File]::ReadAllText($package.ManifestPath, [Text.Encoding]::UTF8) | ConvertFrom-Json
$checks = 0
foreach ($file in $manifest.files) {
    $path = Join-Path $package.Stage $file.path
    $sha = [Security.Cryptography.SHA256]::Create()
    $stream = [IO.File]::OpenRead($path)
    try { $hash = [BitConverter]::ToString($sha.ComputeHash($stream)).Replace('-', '').ToLowerInvariant() }
    finally { $stream.Dispose(); $sha.Dispose() }
    if ($hash -ne $file.sha256 -or (Get-Item -LiteralPath $path).Length -ne $file.size) { throw 'Manifest checksum mismatch' }
    if ($file.asset -notmatch '^[a-zA-Z0-9_.-]+$') { throw 'Asset name is not ASCII' }
    $checks++
}
Add-Type -AssemblyName System.IO.Compression.FileSystem
$zip = [IO.Compression.ZipFile]::OpenRead($package.ZipPath)
try {
    $entries = @($zip.Entries | ForEach-Object { $_.FullName.Replace('\', '/') })
    if ($entries -notcontains 'update.json' -or $entries -notcontains 'PracticeUpdater.exe') { throw 'ZIP missing updater or baseline' }
    if (@($entries | Where-Object { $_ -like '*.ini' -or $_ -like '*.cs' -or ($_ -like '*.ps1' -and $_ -ne 'install-kokoro.ps1') }).Count -gt 0) { throw 'ZIP contains personal settings or sources' }
    foreach ($required in @('PracticeKokoro.exe', 'install-kokoro.cmd', 'install-kokoro.ps1', 'Kokoro-NOTICES.txt')) {
        if ($entries -notcontains $required) { throw "ZIP missing offline speech component: $required" }
        $checks++
    }
    if (@($entries | Where-Object { $_ -like 'voices/*' -or $_ -like '*.onnx' -or $_ -like '*.bin' }).Count -gt 0) { throw 'ZIP must not embed downloaded speech models' }
    $checks += 4
}
finally { $zip.Dispose() }
# 修改一个隔离程序的版本后必须拒绝打包，避免 SkipBuild 发布错误版本。
$original = Join-Path $SourceRoot 'PracticeUpdater.exe'
$backup = $original + '.package-test.bak'
Copy-Item -LiteralPath $original -Destination $backup
try {
    [IO.File]::WriteAllText($original, 'not an assembly', (New-Object Text.UTF8Encoding($false)))
    $rejected = $false
    try { & (Join-Path $SourceRoot 'package.ps1') -SourceRoot $SourceRoot -OutputRoot (Join-Path $SourceRoot 'obj/bad-package') | Out-Null }
    catch { $rejected = $true }
    if (-not $rejected) { throw 'Mismatched binary version accepted' }
    $checks++
}
finally { Move-Item -LiteralPath $backup -Destination $original -Force }
Write-Output "PACKAGE TESTS: PASS ($checks checks)"
