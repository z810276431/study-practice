#Requires -Version 5.1
<#
本地打包与自动更新清单生成。不会读取 GitHub 凭据、提交、推送或发布。
SourceRoot 可指向隔离测试目录；输出始终限制在该目录内部。
#>
[CmdletBinding()]
param(
    [string]$SourceRoot = $PSScriptRoot,
    [string]$Version,
    [string]$OutputRoot
)
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version 2.0
$SourceRoot = [IO.Path]::GetFullPath($SourceRoot).TrimEnd('\', '/')
if (-not $Version) { $Version = [IO.File]::ReadAllText((Join-Path $SourceRoot 'version.txt')).Trim() }
if ($Version -notmatch '^\d+\.\d+\.\d+$') { throw '版本号应为三段数字。' }
$parsed = [version]$Version
if ($parsed.Major -gt 65534 -or $parsed.Minor -gt 65534 -or $parsed.Build -gt 65534) { throw '版本号超出支持范围。' }
if (-not $OutputRoot) { $OutputRoot = Join-Path $SourceRoot 'dist' }
$OutputRoot = [IO.Path]::GetFullPath($OutputRoot).TrimEnd('\', '/')
if (-not $OutputRoot.StartsWith($SourceRoot + [IO.Path]::DirectorySeparatorChar, [StringComparison]::OrdinalIgnoreCase)) {
    throw '打包输出目录必须位于源目录内。'
}

# 只操作经过版本名和绝对路径检查的暂存目录，保留其他版本和用户文件。
$stage = Join-Path $OutputRoot "PracticeToolkit-v$Version"
if (Test-Path -LiteralPath $stage) {
    if ((Get-Item -LiteralPath $stage).Attributes -band [IO.FileAttributes]::ReparsePoint) { throw '打包暂存目录不能是链接。' }
    foreach ($entry in @(Get-ChildItem -LiteralPath $stage -Recurse -Force)) {
        if ($entry.Attributes -band [IO.FileAttributes]::ReparsePoint) { throw '打包暂存目录包含链接。' }
    }
    Remove-Item -LiteralPath $stage -Recurse -Force
}
[void](New-Item -ItemType Directory -Path $stage -Force)
$payload = @('PracticeToolkit.exe', 'PinyinPractice.exe', 'ArithmeticPractice.exe', 'ScenarioMathPractice.exe',
    'PracticeUpdater.exe', 'PracticeKokoro.exe', 'install-kokoro.cmd', 'install-kokoro.ps1', 'Kokoro-NOTICES.txt',
    'words.txt', '情景题库.txt', '题库来源.txt', 'README.txt', 'conf/README.txt')
if (Test-Path -LiteralPath (Join-Path $SourceRoot '词库模板.txt')) { $payload += '词库模板.txt' }
$files = @()
$uploads = @()
foreach ($relative in $payload) {
    $source = Join-Path $SourceRoot $relative
    if (-not (Test-Path -LiteralPath $source -PathType Leaf)) { throw "缺少发布文件：$relative" }
    if ($relative.EndsWith('.exe')) {
        $binaryVersion = [Diagnostics.FileVersionInfo]::GetVersionInfo($source).FileVersion
        if ($binaryVersion -ne "$Version.0") { throw "程序版本不一致：$relative 为 $binaryVersion，预期 $Version.0。请重新编译。" }
    }
    $destination = Join-Path $stage $relative
    [void](New-Item -ItemType Directory -Path (Split-Path -Parent $destination) -Force)
    Copy-Item -LiteralPath $source -Destination $destination
    $asset = switch ($relative) {
        '情景题库.txt' { 'scenario-bank.txt' }
        '题库来源.txt' { 'bank-sources.txt' }
        '词库模板.txt' { 'word-template.txt' }
        default { $relative.Replace('/', '-') }
    }
    $sha = [Security.Cryptography.SHA256]::Create()
    $stream = [IO.File]::OpenRead($destination)
    try { $hash = [BitConverter]::ToString($sha.ComputeHash($stream)).Replace('-', '').ToLowerInvariant() }
    finally { $stream.Dispose(); $sha.Dispose() }
    $files += [ordered]@{ path=$relative; asset=$asset; size=(Get-Item -LiteralPath $destination).Length; sha256=$hash }
    $uploads += [pscustomobject]@{ Path=$destination; Name=$asset }
}
$manifestPath = Join-Path $stage 'update.json'
$manifest = [ordered]@{ schema=1; version=$Version; files=@($files) }
[IO.File]::WriteAllText($manifestPath, ($manifest | ConvertTo-Json -Depth 6), (New-Object Text.UTF8Encoding($false)))
$zipPath = Join-Path $OutputRoot "PracticeToolkit-v$Version-win.zip"
if (Test-Path -LiteralPath $zipPath) { Remove-Item -LiteralPath $zipPath -Force }
Compress-Archive -Path (Join-Path $stage '*') -DestinationPath $zipPath -CompressionLevel Optimal
$sha = [Security.Cryptography.SHA256]::Create()
$stream = [IO.File]::OpenRead($zipPath)
try { $zipHash = [BitConverter]::ToString($sha.ComputeHash($stream)).Replace('-', '').ToLowerInvariant() }
finally { $stream.Dispose(); $sha.Dispose() }
[pscustomobject]@{ Stage=$stage; ZipPath=$zipPath; ZipName=[IO.Path]::GetFileName($zipPath); ZipHash=$zipHash;
    ManifestPath=$manifestPath; Files=@($uploads) }
