#Requires -Version 5.1

<#
.SYNOPSIS
    安装晓晓 Kokoro 离线中文语音（zf_xiaoxiao，sid 47），无需密钥或管理员权限。
.DESCRIPTION
    仅在手动运行本安装器时下载固定版本的共享模型和运行库；播放时无需联网。
    安装位置为本脚本旁的 voices\kokoro，不改注册表、系统 PATH 或全局设置。
    两个原始压缩包校验通过后保留在缓存中，可复制到其他电脑离线安装。
    已有且完整的同版本安装会直接复用；已有不完整目录不会覆盖或删除。
.PARAMETER CacheDirectory
    缓存目录；默认是本脚本旁的 obj\kokoro-download。相对路径按当前工作目录解析。
.EXAMPLE
    .\install-kokoro.ps1
.EXAMPLE
    .\install-kokoro.ps1 -CacheDirectory 'D:\离线资源\Kokoro'
#>
[CmdletBinding()]
param(
    [ValidateNotNullOrEmpty()]
    [string]$CacheDirectory
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version 2.0
if (-not $CacheDirectory) { $CacheDirectory = Join-Path $PSScriptRoot 'obj\kokoro-download' }

$runtime = [pscustomobject]@{
    Name = 'sherpa-onnx-v1.12.9-win-x64-shared.tar.bz2'
    Url = 'https://github.com/k2-fsa/sherpa-onnx/releases/download/v1.12.9/sherpa-onnx-v1.12.9-win-x64-shared.tar.bz2'
    Sha256 = '57a0dff63c468ed067c6ffd1a9c9b6f66f4cf73304d44b5f17518010ce2e0977'
    Length = [long]24139676
    TopDirectory = 'sherpa-onnx-v1.12.9-win-x64-shared'
}
$model = [pscustomobject]@{
    Name = 'kokoro-multi-lang-v1_0.tar.bz2'
    Url = 'https://github.com/k2-fsa/sherpa-onnx/releases/download/tts-models/kokoro-multi-lang-v1_0.tar.bz2'
    Sha256 = '60703707bc05ccd48d60e1eb723f38b07d6e474795a0b6a588d7220400e0f7a4'
    Length = [long]349886476
    TopDirectory = 'kokoro-multi-lang-v1_0'
}
$manifestName = 'install-manifest.json'
$voicesDirectory = Join-Path $PSScriptRoot 'voices'
$installDirectory = Join-Path $voicesDirectory 'kokoro'
$stagingDirectory = $null
$stagingCreated = $false
$installLock = $null
$exitCode = 0

function Assert-PlainDirectory {
    param([string]$Path)
    $item = Get-Item -LiteralPath $Path -Force
    if (-not $item.PSIsContainer -or ($item.Attributes -band [IO.FileAttributes]::ReparsePoint)) {
        throw "目录不是普通文件夹，不能安全使用：$Path"
    }
}

function Assert-PlainFile {
    param([string]$Path)
    $item = Get-Item -LiteralPath $Path -Force
    if ($item.PSIsContainer -or ($item.Attributes -band [IO.FileAttributes]::ReparsePoint) -or
        -not ($item -is [IO.FileInfo])) {
        throw "路径不是普通文件，不能安全使用：$Path"
    }
}

function Assert-PlainTree {
    param([string]$Path)
    # 先检查每一层再进入，避免递归跟随符号链接或目录联接。
    $pending = New-Object 'System.Collections.Generic.Stack[string]'
    $pending.Push($Path)
    while ($pending.Count -gt 0) {
        $current = $pending.Pop()
        Assert-PlainDirectory $current
        foreach ($item in @(Get-ChildItem -LiteralPath $current -Force)) {
            if ($item.Attributes -band [IO.FileAttributes]::ReparsePoint) {
                throw "目录包含符号链接或重解析点，已停止：$($item.FullName)"
            }
            if ($item.PSIsContainer) { $pending.Push($item.FullName) }
            elseif (-not ($item -is [IO.FileInfo])) { throw "发现不支持的文件类型：$($item.FullName)" }
        }
    }
}

function ConvertTo-SafeRelativePath {
    param([string]$Entry, [string]$ExpectedTop = '')
    $path = $Entry.Replace('\', '/')
    while ($path.StartsWith('./', [StringComparison]::Ordinal)) { $path = $path.Substring(2) }
    $path = $path.TrimEnd('/')
    if (-not $path -or $path.StartsWith('/') -or $path -match '[<>:"|?*\x00-\x1f\x7f]') {
        throw "归档或清单包含不安全的路径：$Entry"
    }
    $parts = $path.Split('/')
    foreach ($part in $parts) {
        if (-not $part -or $part -eq '.' -or $part -eq '..' -or $part.EndsWith('.') -or
            $part.EndsWith(' ') -or $part -match '^(?i:CON|PRN|AUX|NUL|COM[1-9]|LPT[1-9])(?:\..*)?$') {
            throw "归档或清单包含不安全的路径段：$Entry"
        }
    }
    if ($ExpectedTop -and $parts[0] -cne $ExpectedTop) {
        throw "归档顶层目录不符合预期（应为 $ExpectedTop）：$Entry"
    }
    return ($parts -join '/')
}

function Get-RelativeInstallPath {
    param([string]$BasePath, [string]$FilePath)
    $prefix = [IO.Path]::GetFullPath($BasePath).TrimEnd('\', '/') + [IO.Path]::DirectorySeparatorChar
    $full = [IO.Path]::GetFullPath($FilePath)
    if (-not $full.StartsWith($prefix, [StringComparison]::OrdinalIgnoreCase)) {
        throw "文件超出指定目录：$FilePath"
    }
    return $full.Substring($prefix.Length).Replace('\', '/')
}

function Invoke-LocalTool {
    param([string]$Tool, [string[]]$ToolArguments, [string]$Purpose)
    # Windows PowerShell 5.1 会把原生工具的 stderr 包成 ErrorRecord；以退出码判断成败。
    $previous = $ErrorActionPreference
    $ErrorActionPreference = 'Continue'
    try {
        $output = @(& $Tool @ToolArguments 2>&1)
        $code = $LASTEXITCODE
    }
    finally { $ErrorActionPreference = $previous }
    if ($code -ne 0) {
        $details = (@($output) | ForEach-Object { [string]$_ }) -join [Environment]::NewLine
        throw "$Purpose 失败（退出码 $code）。`n$details"
    }
    return @($output | ForEach-Object { [string]$_ })
}

function Assert-ArchiveHash {
    param([string]$Path, $Asset)
    Assert-PlainFile $Path
    if ((Get-Item -LiteralPath $Path -Force).Length -ne $Asset.Length) {
        throw "压缩包长度不符：$Path；预期 $($Asset.Length) 字节。请保留或手动移走该文件，再重试。"
    }
    $actual = (Get-FileHash -LiteralPath $Path -Algorithm SHA256).Hash
    if ($actual -ine $Asset.Sha256) {
        throw "压缩包 SHA-256 不符：$Path；预期 $($Asset.Sha256)，实际 $actual。请手动移走错误文件后重试。"
    }
}

function Get-VerifiedArchive {
    param($Asset, [string]$Directory)
    $target = Join-Path $Directory $Asset.Name
    if (Test-Path -LiteralPath $target) {
        Write-Host "[校验] 复用缓存：$($Asset.Name)"
        Assert-ArchiveHash $target $Asset
        return $target
    }
    $partial = Join-Path $Directory ($Asset.Name + '.partial-' + [guid]::NewGuid().ToString('N'))
    try {
        Write-Host "[下载] $($Asset.Name)（$($Asset.Length) 字节），请等待。"
        # 使用 Windows 的代理/网络设置；部分电脑的 curl.exe 无法直连发布资源。
        $ProgressPreference = 'SilentlyContinue'
        [Net.ServicePointManager]::SecurityProtocol = [Net.ServicePointManager]::SecurityProtocol -bor [Net.SecurityProtocolType]::Tls12
        Invoke-WebRequest -UseBasicParsing -TimeoutSec 900 -Uri $Asset.Url -OutFile $partial
        Assert-ArchiveHash $partial $Asset
        # 不覆盖共享缓存中其他安装器刚完成的文件。
        if (Test-Path -LiteralPath $target) { Assert-ArchiveHash $target $Asset }
        else { [IO.File]::Move($partial, $target) }
        return $target
    }
    finally {
        if (Test-Path -LiteralPath $partial) {
            Assert-PlainFile $partial
            Remove-Item -LiteralPath $partial -Force
        }
    }
}

function Assert-ArchiveMembers {
    param([string]$ArchivePath, $Asset, [string]$TarPath)
    Write-Host "[检查] 归档路径和文件类型：$($Asset.Name)"
    $names = @(Invoke-LocalTool $TarPath @('-tf', $ArchivePath) '读取归档目录')
    $verbose = @(Invoke-LocalTool $TarPath @('-tvf', $ArchivePath) '读取归档成员类型')
    if ($names.Count -eq 0 -or $names.Count -ne $verbose.Count) {
        throw "无法可靠识别归档成员，已停止：$($Asset.Name)"
    }
    $seen = New-Object 'System.Collections.Generic.HashSet[string]' ([StringComparer]::OrdinalIgnoreCase)
    $hasRoot = $false
    for ($i = 0; $i -lt $names.Count; $i++) {
        $safe = ConvertTo-SafeRelativePath $names[$i] $Asset.TopDirectory
        # bsdtar 的权限列首字符必须为普通文件 '-' 或目录 'd'；拒绝硬链接等所有其他类型。
        if ($verbose[$i] -notmatch '^[-d][rwxStTs-]{9}\s') {
            throw "归档含链接、特殊文件或无法识别的类型：$($names[$i])"
        }
        if (-not $seen.Add($safe)) { throw "归档含重复路径或 Windows 大小写冲突：$safe" }
        if ($safe -ceq $Asset.TopDirectory) {
            if (-not $verbose[$i].StartsWith('d')) { throw "归档顶层不是目录：$safe" }
            $hasRoot = $true
        }
    }
    if (-not $hasRoot) { throw "归档缺少预期顶层目录：$($Asset.TopDirectory)" }
}

function Assert-RequiredResources {
    param([string]$Directory)
    Assert-PlainTree $Directory
    foreach ($relative in @('runtime/sherpa-onnx-c-api.dll', 'runtime/onnxruntime.dll',
        'model/model.onnx', 'model/voices.bin', 'model/tokens.txt',
        'model/lexicon-us-en.txt', 'model/lexicon-zh.txt')) {
        $path = Join-Path $Directory $relative
        Assert-PlainFile $path
        if ((Get-Item -LiteralPath $path -Force).Length -le 0) { throw "必需文件为空：$relative" }
    }
    foreach ($relative in @('model/espeak-ng-data', 'model/dict')) {
        $path = Join-Path $Directory $relative
        Assert-PlainDirectory $path
        if (@(Get-ChildItem -LiteralPath $path -File -Recurse -Force).Count -eq 0) {
            throw "必需的数据目录为空：$relative"
        }
    }
}

function Write-InstallManifest {
    param([string]$Directory)
    $files = @(Get-ChildItem -LiteralPath $Directory -File -Recurse -Force |
        Sort-Object FullName | ForEach-Object {
            [pscustomobject][ordered]@{
                Path = Get-RelativeInstallPath $Directory $_.FullName
                Length = $_.Length
                Sha256 = (Get-FileHash -LiteralPath $_.FullName -Algorithm SHA256).Hash.ToLowerInvariant()
            }
        })
    $manifest = [ordered]@{
        SchemaVersion = 1
        RuntimeVersion = '1.12.9'
        RuntimeArchiveSha256 = $runtime.Sha256
        ModelName = $model.TopDirectory
        ModelArchiveSha256 = $model.Sha256
        VoiceName = 'zf_xiaoxiao'
        SpeakerId = 47
        Files = $files
    }
    $manifest | ConvertTo-Json -Depth 5 |
        Set-Content -LiteralPath (Join-Path $Directory $manifestName) -Encoding UTF8
}

function Assert-ReadyInstallation {
    param([string]$Directory)
    Assert-RequiredResources $Directory
    $manifestPath = Join-Path $Directory $manifestName
    Assert-PlainFile $manifestPath
    $manifest = Get-Content -LiteralPath $manifestPath -Encoding UTF8 -Raw | ConvertFrom-Json
    if ($manifest.SchemaVersion -ne 1 -or $manifest.RuntimeVersion -cne '1.12.9' -or
        $manifest.RuntimeArchiveSha256 -ine $runtime.Sha256 -or
        $manifest.ModelName -cne $model.TopDirectory -or
        $manifest.ModelArchiveSha256 -ine $model.Sha256 -or
        $manifest.VoiceName -cne 'zf_xiaoxiao' -or $manifest.SpeakerId -ne 47) {
        throw '安装清单版本不匹配。'
    }
    $actualFiles = @(Get-ChildItem -LiteralPath $Directory -File -Recurse -Force |
        Where-Object { $_.FullName -ine $manifestPath })
    if (@($manifest.Files).Count -ne $actualFiles.Count) { throw '安装文件数量与清单不一致。' }
    $seen = New-Object 'System.Collections.Generic.HashSet[string]' ([StringComparer]::OrdinalIgnoreCase)
    foreach ($entry in @($manifest.Files)) {
        $relative = ConvertTo-SafeRelativePath ([string]$entry.Path)
        if ($relative -cne $entry.Path -or -not $seen.Add($relative)) { throw '安装清单路径重复或格式不正确。' }
        $path = Join-Path $Directory $relative
        Assert-PlainFile $path
        if ((Get-Item -LiteralPath $path -Force).Length -ne $entry.Length -or
            (Get-FileHash -LiteralPath $path -Algorithm SHA256).Hash -ine $entry.Sha256) {
            throw "已安装文件校验不符：$relative"
        }
    }
}

function Copy-RuntimeNotices {
    param([string]$Source, [string]$Destination)
    # lib 已整体移入 runtime，含 C API 与 ONNX DLL；另外保留上游说明。
    foreach ($item in @(Get-ChildItem -LiteralPath $Source -Force -Recurse |
        Where-Object { $_.Name -match '^(?i:licen[cs]es?|copying|copyright|notices?|readme)(?:[._-].*)?$' })) {
        $relative = Get-RelativeInstallPath $Source $item.FullName
        $target = Join-Path (Join-Path $Destination 'upstream-notices') $relative
        if (-not (Test-Path -LiteralPath $target)) {
            $null = New-Item -ItemType Directory -Path (Split-Path -Parent $target) -Force
            Copy-Item -LiteralPath $item.FullName -Destination $target -Recurse
        }
    }
}

try {
    if ([Environment]::OSVersion.Platform -ne [PlatformID]::Win32NT -or
        [Environment]::OSVersion.Version.Major -lt 10 -or -not [Environment]::Is64BitOperatingSystem) {
        throw '本安装器只支持 Windows 10/11 x64。'
    }
    $nativeArchitecture = $env:PROCESSOR_ARCHITECTURE
    if ($env:PROCESSOR_ARCHITEW6432) { $nativeArchitecture = $env:PROCESSOR_ARCHITEW6432 }
    if ($nativeArchitecture -ine 'AMD64' -or -not [Environment]::Is64BitProcess) {
        throw '请在 Windows x64 上通过 install-kokoro.cmd 使用 64 位 Windows PowerShell；不支持 x86 或 ARM64。'
    }
    Write-Host '[晓晓离线语音] Kokoro zf_xiaoxiao（sid 47），无需密钥或管理员权限。'
    Write-Host "安装目录：$installDirectory"
    if (-not (Test-Path -LiteralPath $voicesDirectory)) {
        $null = New-Item -ItemType Directory -Path $voicesDirectory
    }
    Assert-PlainDirectory $voicesDirectory
    $lockPath = Join-Path $voicesDirectory '.kokoro-install.lock'
    if (Test-Path -LiteralPath $lockPath) { Assert-PlainFile $lockPath }
    try {
        $installLock = [IO.File]::Open($lockPath, [IO.FileMode]::OpenOrCreate,
            [IO.FileAccess]::ReadWrite, [IO.FileShare]::None)
    }
    catch { throw "未能取得安装锁。请等另一安装器结束，并确认目录可写：$lockPath" }

    if (Test-Path -LiteralPath $installDirectory) {
        try { Assert-ReadyInstallation $installDirectory }
        catch {
            throw "已有安装目录不完整、版本不符或文件被修改，已保留原目录。请先关闭练习程序，再手动重命名或移走以下目录后重试：$installDirectory`n原因：$($_.Exception.Message)"
        }
        Write-Host '[完成] 已有完整的同版本安装，校验通过，无需重复安装。' -ForegroundColor Green
    }
    else {
        $tarPath = (Get-Command tar.exe -CommandType Application -ErrorAction Stop).Source
        $cachePath = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($CacheDirectory)
        $cachePath = [IO.Path]::GetFullPath($cachePath)
        if (-not (Test-Path -LiteralPath $cachePath)) { $null = New-Item -ItemType Directory -Path $cachePath -Force }
        Assert-PlainDirectory $cachePath
        Write-Host "缓存目录：$cachePath"
        # 缓存完整时完全离线；只有此安装阶段可能发起 HTTPS 请求。
        $runtimeArchive = Get-VerifiedArchive $runtime $cachePath
        $modelArchive = Get-VerifiedArchive $model $cachePath
        Assert-ArchiveMembers $runtimeArchive $runtime $tarPath
        Assert-ArchiveMembers $modelArchive $model $tarPath

        $stagingDirectory = Join-Path $voicesDirectory ('.kokoro-install-' + [guid]::NewGuid().ToString('N'))
        $null = New-Item -ItemType Directory -Path $stagingDirectory
        $stagingCreated = $true
        $runtimeStage = Join-Path $stagingDirectory 'unpack-runtime'
        $modelStage = Join-Path $stagingDirectory 'unpack-model'
        $candidate = Join-Path $stagingDirectory 'kokoro'
        foreach ($path in @($runtimeStage, $modelStage, $candidate)) {
            $null = New-Item -ItemType Directory -Path $path
        }
        Write-Host '[解压] 校验已经通过，正在准备本地文件。'
        $null = Invoke-LocalTool $tarPath @('-xf', $runtimeArchive, '-C', $runtimeStage,
            '--no-same-owner', '--no-same-permissions') '解压运行库'
        $null = Invoke-LocalTool $tarPath @('-xf', $modelArchive, '-C', $modelStage,
            '--no-same-owner', '--no-same-permissions') '解压共享模型'
        Assert-PlainTree $stagingDirectory
        $runtimeSource = Join-Path $runtimeStage $runtime.TopDirectory
        $modelSource = Join-Path $modelStage $model.TopDirectory
        $runtimeTarget = Join-Path $candidate 'runtime'
        Assert-PlainDirectory (Join-Path $runtimeSource 'lib')
        Assert-PlainDirectory $modelSource
        [IO.Directory]::Move((Join-Path $runtimeSource 'lib'), $runtimeTarget)
        [IO.Directory]::Move($modelSource, (Join-Path $candidate 'model'))
        Copy-RuntimeNotices $runtimeSource $runtimeTarget
        $noticesPath = Join-Path $PSScriptRoot 'Kokoro-NOTICES.txt'
        if (Test-Path -LiteralPath $noticesPath) {
            Assert-PlainFile $noticesPath
            Copy-Item -LiteralPath $noticesPath -Destination (Join-Path $candidate 'Kokoro-NOTICES.txt')
        }
        Assert-RequiredResources $candidate
        Write-Host '[校验] 生成本地文件清单，后续运行可识别完整的同版本安装。'
        Write-InstallManifest $candidate
        Assert-PlainDirectory $voicesDirectory
        if (Test-Path -LiteralPath $installDirectory) { throw "目标目录在安装期间出现，已保留，未覆盖：$installDirectory" }
        # staging 与目标位于同一目录树；仅在全部成功后一次性发布，绝不覆盖旧目录。
        [IO.Directory]::Move($candidate, $installDirectory)
        Write-Host '[完成] 晓晓离线语音已安装；无需 API 密钥，播放期间不下载模型。' -ForegroundColor Green
        Write-Host '共享模型中的其他发音人数据为上游打包内容；本功能仅使用晓晓（sid 47）。'
        Write-Host '请重新打开练习程序，在语音设置中选择晓晓。'
        foreach ($name in @('date-zh.fst', 'number-zh.fst', 'phone-zh.fst')) {
            if (-not (Test-Path -LiteralPath (Join-Path (Join-Path $installDirectory 'model') $name))) {
                Write-Host "[提示] 上游模型包未包含可选规则 $name，已保留模型包中实际提供的文件。"
            }
        }
        Write-Host "已保留校验通过的缓存，便于离线重装：$cachePath"
    }
}
catch {
    Write-Host ''
    Write-Host "[安装失败] $($_.Exception.Message)" -ForegroundColor Red
    $exitCode = 1
}
finally {
    if ($stagingCreated -and $stagingDirectory) {
        try {
            $actual = [IO.Path]::GetFullPath($stagingDirectory)
            $expectedParent = [IO.Path]::GetFullPath($voicesDirectory).TrimEnd('\', '/')
            if ((Split-Path -Parent $actual) -ine $expectedParent -or
                (Split-Path -Leaf $actual) -notmatch '^\.kokoro-install-[0-9a-f]{32}$') {
                throw '临时目录的范围校验失败。'
            }
            if (Test-Path -LiteralPath $actual) {
                Assert-PlainDirectory $voicesDirectory
                Assert-PlainTree $actual
                Remove-Item -LiteralPath $actual -Recurse -Force
            }
        }
        catch { Write-Host "[提示] 临时文件已保留，请关闭程序后检查：$stagingDirectory；$($_.Exception.Message)" -ForegroundColor Yellow }
    }
    # 锁文件保留为空文件；删除锁文件会使其他并发安装器误认为锁已释放。
    if ($null -ne $installLock) { $installLock.Dispose() }
}
exit $exitCode
