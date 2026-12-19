#Requires -Version 5.1
<#
.SYNOPSIS
    一键发版：编译 -> 测试 -> 打包 -> 提交并推送 GitHub/Gitee -> 双平台草稿上传完整后公开 Release。

.DESCRIPTION
    默认行为（不带参数）：
      1. 检查仓库与 GitHub 凭据
      2. 运行 build.cmd 编译整合包、三个练习程序与更新器
      3. 运行 test.cmd 执行全部逻辑与键盘回归测试（-SkipTests 可跳过）
      4. 打包 dist\PracticeToolkit-<版本>-win.zip
      5. git add -A 并提交（无变更则跳过）
      6. 推送分支、创建并推送标签
      7. 创建或续传 GitHub/Gitee 草稿 Release，校验完整附件后公开，已公开版本不覆盖

    GitHub 令牌优先取环境变量 GH_TOKEN / GITHUB_TOKEN，
    否则从 git credential 读取 github.com 的凭据（Windows 凭据管理器）。

.PARAMETER Version
    版本号，可写 v1.2.0 或 1.2.0。不填则在最新标签上递增修订号；
    没有任何标签时使用 1.0.0。

.PARAMETER Message
    提交说明。不填则使用 "Release <标签>"。

.PARAMETER Notes
    Release 说明中“本次更新”的内容，支持多行文本。

.PARAMETER NotesFile
    从文件读取“本次更新”内容（UTF-8）。

.PARAMETER SkipTests
    跳过 test.cmd（不推荐）。

.PARAMETER SkipBuild
    跳过编译与测试，直接用现有 exe 打包。

.PARAMETER Force
    仅对未公开版本强制移动标签；已公开 Release 仍禁止覆盖。

.PARAMETER DryRun
    只编译、测试、打包并打印计划，不做提交、推送或 Release 操作。

.PARAMETER Yes
    预留参数：脚本默认不询问确认。

.EXAMPLE
    release.cmd

.EXAMPLE
    release.cmd -Version v1.2.0 -Notes "新增乘法高级练习"

.EXAMPLE
    release.cmd -DryRun
#>
[CmdletBinding()]
param(
    [string]$Version,
    [string]$Message,
    [string]$Notes,
    [string]$NotesFile,
    [switch]$SkipTests,
    [switch]$SkipBuild,
    [switch]$Force,
    [switch]$DryRun,
    [switch]$Yes
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version 2.0

$script:Token = $null
$script:Slug = $null
$script:GiteeToken = $null
$script:GiteeSlug = 'zhao-yuhai/study-practice'
$script:StepNo = 0

# ============================================================ 工具函数

function Write-Step {
    param([string]$Text)
    $script:StepNo++
    Write-Host ''
    Write-Host ("[{0}] {1}" -f $script:StepNo, $Text) -ForegroundColor Cyan
}

function Write-Info {
    param([string]$Text)
    Write-Host "    $Text"
}

function Fail {
    param([string]$Text)
    Write-Host ''
    Write-Host "[失败] $Text" -ForegroundColor Red
    exit 1
}

function Invoke-Git {
    param([Parameter(ValueFromRemainingArguments = $true)][string[]]$GitArgs)
    # PowerShell 5.1 会把 git 写到 stderr 的提示（如 Everything up-to-date）
    # 在 ErrorActionPreference=Stop 下转成终止性错误，因此这里临时放宽并只看退出码。
    $previous = $ErrorActionPreference
    $ErrorActionPreference = 'Continue'
    try {
        $output = & git @GitArgs 2>&1
        $code = $LASTEXITCODE
    }
    finally {
        $ErrorActionPreference = $previous
    }
    if ($code -ne 0) {
        $text = (@($output) | ForEach-Object { [string]$_ }) -join "`n"
        throw ("git " + ($GitArgs -join ' ') + " 失败（退出码 $code）：`n" + $text)
    }
    return @($output)
}

function Invoke-GitQuiet {
    param([Parameter(ValueFromRemainingArguments = $true)][string[]]$GitArgs)
    $previous = $ErrorActionPreference
    $ErrorActionPreference = 'Continue'
    try {
        & git @GitArgs *> $null
        return $LASTEXITCODE
    }
    finally {
        $ErrorActionPreference = $previous
    }
}

function Invoke-GitHubApi {
    param(
        [string]$Method,
        [string]$Uri,
        [string]$Body
    )
    $headers = @{
        Authorization  = "token $script:Token"
        'User-Agent'   = 'practice-toolkit-release-script'
        Accept         = 'application/vnd.github+json'
        'X-GitHub-Api-Version' = '2022-11-28'
    }
    if ($PSBoundParameters.ContainsKey('Body') -and $Body) {
        $bytes = [System.Text.Encoding]::UTF8.GetBytes($Body)
        return Invoke-RestMethod -Method $Method -Uri $Uri -Headers $headers -Body $bytes -ContentType 'application/json; charset=utf-8'
    }
    return Invoke-RestMethod -Method $Method -Uri $Uri -Headers $headers
}

function Get-GitHubReleaseByTag {
    param([string]$BaseUri, [string]$Tag)
    $releases = @(Invoke-GitHubApi -Method Get -Uri ($BaseUri + '/releases?per_page=100'))
    $matches = @($releases | Where-Object { $_.tag_name -ceq $Tag })
    if ($matches.Count -gt 1) { throw "GitHub 存在多个 $Tag Release，无法安全续传。" }
    if ($matches.Count -eq 1) { return $matches[0] }
    return $null
}

function Invoke-GiteeApi {
    param(
        [ValidateSet('Get','Post','Patch','Delete')][string]$Method,
        [string]$Uri,
        [hashtable]$Form,
        [switch]$AllowNotFound
    )
    $separator = if ($Uri.Contains('?')) { '&' } else { '?' }
    $requestUri = $Uri + $separator + 'access_token=' + [uri]::EscapeDataString([string]$script:GiteeToken)
    $request = @{ UseBasicParsing=$true; Method=$Method; Uri=$requestUri; Headers=@{ Accept='application/json'; 'User-Agent'='PracticeToolkit-release-script' } }
    if ($null -ne $Form) { $request.Body = $Form; $request.ContentType = 'application/x-www-form-urlencoded' }
    try { $response = Invoke-WebRequest @request }
    catch {
        $status = 0
        if ($null -ne $_.Exception.Response) { $status = [int]$_.Exception.Response.StatusCode }
        if ($AllowNotFound -and $status -eq 404) { return $null }
        throw "Gitee API $Method $Uri 失败（HTTP $status）：$($_.Exception.Message)"
    }
    if ([string]::IsNullOrWhiteSpace($response.Content)) { return $null }
    try { return ($response.Content | ConvertFrom-Json) }
    catch { throw "Gitee API $Method $Uri 返回了无法解析的 JSON。" }
}

function Get-GiteeLatestRelease {
    $base = 'https://gitee.com/api/v5/repos/' + $script:GiteeSlug + '/releases'
    $best = $null
    $bestVersion = $null
    for ($page = 1; ; $page++) {
        $releases = @(Invoke-GiteeApi -Method Get -Uri ($base + '?per_page=100&page=' + $page))
        foreach ($release in $releases) {
            if ($null -eq $release -or $release.prerelease -or [string]$release.tag_name -notmatch '^v?\d+\.\d+\.\d+$') { continue }
            $version = [version](ConvertTo-VersionText $release.tag_name)
            if ($null -eq $bestVersion -or $version -gt $bestVersion) { $best = $release; $bestVersion = $version }
        }
        if ($releases.Count -lt 100) { break }
    }
    return $best
}

function Invoke-GiteeUpload {
    param([string]$Uri, [string]$Path, [string]$Name)
    Add-Type -AssemblyName System.Net.Http -ErrorAction SilentlyContinue
    $separator = if ($Uri.Contains('?')) { '&' } else { '?' }
    $requestUri = $Uri + $separator + 'access_token=' + [uri]::EscapeDataString([string]$script:GiteeToken)
    $client = New-Object System.Net.Http.HttpClient
    $client.Timeout = [TimeSpan]::FromMinutes(30)
    $client.DefaultRequestHeaders.UserAgent.ParseAdd('PracticeToolkit-release-script')
    $stream = [IO.File]::OpenRead($Path)
    $fileContent = New-Object System.Net.Http.StreamContent -ArgumentList $stream
    $multipart = New-Object System.Net.Http.MultipartFormDataContent
    try {
        $multipart.Add($fileContent, 'file', $Name)
        $response = $client.PostAsync($requestUri, $multipart).GetAwaiter().GetResult()
        $text = $response.Content.ReadAsStringAsync().GetAwaiter().GetResult()
        if (-not $response.IsSuccessStatusCode) { throw "Gitee 附件上传失败（HTTP $([int]$response.StatusCode)）：$text" }
        if ([string]::IsNullOrWhiteSpace($text)) { throw 'Gitee 附件上传返回空响应。' }
        try { return ($text | ConvertFrom-Json) } catch { throw "Gitee 附件上传返回了无法解析的 JSON：$text" }
    }
    finally {
        $multipart.Dispose(); $fileContent.Dispose(); $stream.Dispose(); $client.Dispose()
    }
}

function Assert-GiteeRemote {
    param([string]$ProjectRoot)
    $expected = @(('https://gitee.com/' + $script:GiteeSlug + '.git'), ('https://gitee.com/' + $script:GiteeSlug))
    $remoteNames = @(& git -C $ProjectRoot remote)
    if ($remoteNames -notcontains 'gitee') { return }
    $configured = @(& git -C $ProjectRoot remote get-url gitee 2>$null)
    if ($LASTEXITCODE -ne 0 -or $configured.Count -eq 0) { throw '无法读取已配置的 gitee 远端地址。' }
    if ([string]$configured[0].TrimEnd('/') -notin $expected) { throw 'gitee 远端必须使用 HTTPS 并指向 https://gitee.com/zhao-yuhai/study-practice.git。' }
}

function Ensure-GiteeRemote {
    param([string]$ProjectRoot)
    Assert-GiteeRemote -ProjectRoot $ProjectRoot
    $remoteNames = @(& git -C $ProjectRoot remote)
    if ($remoteNames -notcontains 'gitee') {
        & git -C $ProjectRoot remote add gitee ('https://gitee.com/' + $script:GiteeSlug + '.git')
        if ($LASTEXITCODE -ne 0) { throw '无法添加 Gitee 远端。' }
    }
}

function Invoke-GiteeGit {
    param([string]$ProjectRoot, [string[]]$GitArguments)
    $previous = @{ Prompt=$env:GIT_TERMINAL_PROMPT; AskPass=$env:GIT_ASKPASS; Token=$env:GITEE_TOKEN; Username=$env:GITEE_GIT_USERNAME }
    $previousErrorAction = $ErrorActionPreference
    $askpass = Join-Path $env:TEMP ('practice-gitee-askpass-' + [guid]::NewGuid().ToString('N') + '.cmd')
    $script = "@echo off`r`necho %* | findstr /I /C:`"username`" >nul`r`nif not errorlevel 1 (echo %GITEE_GIT_USERNAME%) else (echo %GITEE_TOKEN%)`r`n"
    [IO.File]::WriteAllText($askpass, $script, [Text.Encoding]::ASCII)
    try {
        $env:GIT_TERMINAL_PROMPT='0'; $env:GIT_ASKPASS=$askpass; $env:GITEE_TOKEN=$script:GiteeToken; $env:GITEE_GIT_USERNAME='zhao-yuhai'
        # Git writes normal fetch/push progress to stderr. With Stop this becomes
        # a terminating PowerShell error before $LASTEXITCODE can be inspected.
        $ErrorActionPreference='Continue'
        $output = & git -C $ProjectRoot -c credential.helper= @GitArguments 2>&1
        $code = $LASTEXITCODE
    }
    finally {
        foreach ($key in @('Prompt','AskPass','Token','Username')) {
            $name = switch ($key) { Prompt {'GIT_TERMINAL_PROMPT'} AskPass {'GIT_ASKPASS'} Token {'GITEE_TOKEN'} Username {'GITEE_GIT_USERNAME'} }
            $value = $previous[$key]
            if ($null -eq $value) { Remove-Item ('Env:' + $name) -ErrorAction SilentlyContinue } else { Set-Item ('Env:' + $name) -Value $value }
        }
        if (Test-Path -LiteralPath $askpass -PathType Leaf) { Remove-Item -LiteralPath $askpass -Force }
        $ErrorActionPreference = $previousErrorAction
    }
    if ($code -ne 0) { throw ('Gitee Git 操作失败：git ' + ($GitArguments -join ' ') + '。') }
    return $output
}

function Get-GitHubToken {
    if ($env:GH_TOKEN -and $env:GH_TOKEN.Trim()) { return $env:GH_TOKEN.Trim() }
    if ($env:GITHUB_TOKEN -and $env:GITHUB_TOKEN.Trim()) { return $env:GITHUB_TOKEN.Trim() }

    $previous = $env:GIT_TERMINAL_PROMPT
    $env:GIT_TERMINAL_PROMPT = '0'
    try {
        $answer = "protocol=https`nhost=github.com`n`n" | & git credential fill 2>$null
    }
    catch {
        $answer = @()
    }
    finally {
        $env:GIT_TERMINAL_PROMPT = $previous
    }

    foreach ($line in @($answer)) {
        if ([string]$line -like 'password=*') {
            return ([string]$line).Substring('password='.Length).Trim()
        }
    }
    Fail '未找到 GitHub 凭据。请先运行 git credential approve，或设置环境变量 GH_TOKEN。'
}

function Get-GiteeToken {
    if ($env:GITEE_TOKEN -and $env:GITEE_TOKEN.Trim()) { return $env:GITEE_TOKEN.Trim() }
    $userToken = [Environment]::GetEnvironmentVariable('GITEE_TOKEN', 'User')
    if ($userToken -and $userToken.Trim()) { return $userToken.Trim() }
    Fail '未找到 Gitee 凭据。请设置 Windows 用户环境变量 GITEE_TOKEN（需要仓库写入权限）。'
}

function Get-RepoSlug {
    $url = @(Invoke-Git remote get-url origin)
    if ($url.Count -eq 0) { Fail '当前仓库没有 origin 远端。' }
    $text = [string]$url[0]
    $match = [regex]::Match($text, 'github\.com[:/](?<owner>[^/]+)/(?<repo>[^/]+?)(?:\.git)?/?$')
    if (-not $match.Success) { Fail "无法从远端地址识别 GitHub 仓库：$text" }
    return ($match.Groups['owner'].Value + '/' + $match.Groups['repo'].Value)
}

function ConvertTo-VersionText {
    param([string]$Text)
    $clean = $Text.Trim().TrimStart('v', 'V')
    if ($clean -notmatch '^\d+\.\d+\.\d+$') { Fail "版本号应为三段数字：$Text" }
    $parsed = [version]'0.0.0'
    if (-not [version]::TryParse($clean, [ref]$parsed)) {
        Fail "版本号格式不正确：$Text（应形如 v1.2.0）"
    }
    if ($parsed.Major -gt 65534 -or $parsed.Minor -gt 65534 -or $parsed.Build -gt 65534) { Fail '版本号超出程序集支持范围。' }
    return $parsed.ToString(3)
}

function Get-LatestVersionText {
    # 同时参考本地与远端标签，避免远端已有版本被误判为首次发版。
    $tags = @(Invoke-Git tag --list 'v*')
    foreach ($remoteLine in @(Invoke-Git ls-remote --tags --refs origin 'v*')) {
        $text = [string]$remoteLine
        $index = $text.LastIndexOf('refs/tags/')
        if ($index -lt 0) { continue }
        $tags += $text.Substring($index + 'refs/tags/'.Length).Trim()
    }

    $best = $null
    $bestText = $null
    foreach ($tag in $tags) {
        $clean = ([string]$tag).TrimStart('v', 'V')
        $parsed = [version]'0.0.0'
        if (-not [version]::TryParse($clean, [ref]$parsed)) { continue }
        if ($null -eq $best -or $parsed -gt $best) {
            $best = $parsed
            $bestText = $clean
        }
    }
    return $bestText
}

function New-PlannedVersion {
    $latest = Get-LatestVersionText
    $planned = '1.0.0'
    if ($latest) {
        $parsed = [version]$latest
        $planned = ('{0}.{1}.{2}' -f $parsed.Major, $parsed.Minor, ($parsed.Build + 1))
    }
    # 开发中的版本源可以高于已发标签，不因默认发版而把程序降级。
    $localVersion = ConvertTo-VersionText ([IO.File]::ReadAllText((Join-Path $PSScriptRoot 'version.txt')).Trim())
    if ([version]$localVersion -gt [version]$planned) { return $localVersion }
    return $planned
}

function Get-Sha256 {
    param([string]$Path)
    # 直接使用 .NET 计算，避免依赖 Get-FileHash（在部分 PowerShell 环境中不可用）。
    $sha = [System.Security.Cryptography.SHA256]::Create()
    $stream = [System.IO.File]::OpenRead($Path)
    try {
        $hash = $sha.ComputeHash($stream)
    }
    finally {
        $stream.Dispose()
        $sha.Dispose()
    }
    $builder = New-Object System.Text.StringBuilder
    foreach ($byte in $hash) { [void]$builder.Append($byte.ToString('x2')) }
    return $builder.ToString()
}

function Assert-ReleaseDraft {
    param($Release, [string]$Tag)
    # 两次检查共用同一条规则，任何公开版本均不可续传或覆盖。
    if ($null -ne $Release -and -not $Release.draft) { throw "$Tag 已公开，请递增版本号，不能替换附件。" }
}

function Assert-ReleaseVersion {
    param([string]$Version, $PublishedLatest)
    # 防止显式指定旧版本后把 GitHub 最新版入口回退，导致其他客户端错过升级。
    if ($null -ne $PublishedLatest -and [version]$Version -le [version](ConvertTo-VersionText $PublishedLatest.tag_name)) {
        throw '正式版本必须高于当前公开版本，不能将更新入口指向旧版本。'
    }
}

function Assert-GiteeReleaseVersion {
    param([string]$Version, [string]$Tag, $PublishedLatest)
    # Only an exact same-tag retry may resume; published asset hashes are verified before the index is restored.
    if ($null -ne $PublishedLatest -and $PublishedLatest.tag_name -ceq $Tag) { return }
    Assert-ReleaseVersion -Version $Version -PublishedLatest $PublishedLatest
}

function Assert-ReleaseAssets {
    param([object[]]$Assets, [object[]]$Files)
    # 只有服务端已完整接收的唯一同名附件才算就绪；提供 digest 时一并核对。
    foreach ($file in $Files) {
        $matches = [System.Collections.Generic.List[object]]::new()
        foreach ($container in @($Assets)) {
            foreach ($asset in @($container)) {
                if ($null -ne $asset -and $asset.name -ceq $file.Name -and $asset.state -eq 'uploaded') { $matches.Add($asset) }
            }
        }
        if ($matches.Count -ne 1 -or [long]$matches[0].size -ne (Get-Item -LiteralPath $file.Path).Length) {
            throw "发布附件不完整：$($file.Name)，草稿将保持未公开。"
        }
        $digestProperty = $matches[0].PSObject.Properties['digest']
        if ($null -ne $digestProperty -and $digestProperty.Value -and $digestProperty.Value -cne ('sha256:' + (Get-Sha256 $file.Path))) {
            throw "发布附件哈希不一致：$($file.Name)，草稿将保持未公开。"
        }
    }
}

function New-ReleaseNotes {
    param(
        [string]$Tag,
        [string]$Notes,
        [string]$NotesFile,
        [string]$ZipName,
        [string]$Sha256
    )

    $updateText = $Notes
    if (-not $updateText -and $NotesFile) {
        if (-not (Test-Path $NotesFile)) { Fail "找不到说明文件：$NotesFile" }
        $updateText = Get-Content -Path $NotesFile -Encoding UTF8 -Raw
    }
    if (-not $updateText) {
        $updateText = '维护性更新：优化使用体验与稳定性。'
    }

    $lines = New-Object System.Collections.Generic.List[string]
    $lines.Add("## 学习练习小工具整合包 $Tag")
    $lines.Add('')
    $lines.Add('适配读屏的 Windows 学习练习工具，一个入口选择不同练习。')
    $lines.Add('')
    $lines.Add('### 本次更新')
    $lines.Add('')
    $lines.Add($updateText.Trim())
    $lines.Add('')
    $lines.Add('### 包含工具')
    $lines.Add('')
    $lines.Add('| 程序 | 说明 |')
    $lines.Add('| --- | --- |')
    $lines.Add('| PracticeToolkit.exe | 整合包启动器，选择要练习的工具 |')
    $lines.Add('| PinyinPractice.exe | 拼音打字练习，可独立运行 |')
    $lines.Add('| ArithmeticPractice.exe | 数学加减乘除算术练习，可独立运行 |')
    $lines.Add('| ScenarioMathPractice.exe | 情景数学应用题练习，可独立运行 |')
    $lines.Add('| PracticeUpdater.exe | 自动更新器，请通过启动器使用 |')
    $lines.Add('')
    $lines.Add('### 下载与安装')
    $lines.Add('')
    $lines.Add(('1. 下载 `{0}` 并解压到任意目录。' -f $ZipName))
    $lines.Add('2. 双击 `PracticeToolkit.exe`，选择要练习的工具。')
    $lines.Add('3. 请完整解压；五个 exe 放在同一目录。练习程序也可独立运行。')
    $lines.Add('4. 后续可在启动器检查并确认更新；个人配置和修改过的词库、题库会保留。')
    $lines.Add('')
    $lines.Add('### 运行要求')
    $lines.Add('')
    $lines.Add('- Windows 7 及以上')
    $lines.Add('- .NET Framework 4.x（Windows 自带）')
    $lines.Add('- 建议安装中文系统语音（简体中文 Windows 默认自带）')
    $lines.Add('')
    $lines.Add('### 快捷键')
    $lines.Add('')
    $lines.Add('| 按键 | 功能 |')
    $lines.Add('| --- | --- |')
    $lines.Add('| Enter / 空格 | 确认答案 |')
    $lines.Add('| F5 / Ctrl+R | 重听当前题目或读音 |')
    $lines.Add('| Ctrl+N | 下一题 / 换一题 |')
    $lines.Add('')
    $lines.Add('### 校验')
    $lines.Add('')
    $lines.Add(('安装包 `{0}` 的 SHA256：' -f $ZipName))
    $lines.Add('')
    $lines.Add('```')
    $lines.Add($Sha256)
    $lines.Add('```')
    return ($lines -join "`n")
}

function New-GiteeLatestIndex {
    param([string]$Tag, [string]$Notes, [object[]]$Files, [string]$Repository)
    $base = 'https://gitee.com/' + $Repository + '/releases/download/' + $Tag + '/'
    $assets = @()
    foreach ($file in $Files) {
        $item = Get-Item -LiteralPath $file.Path -ErrorAction Stop
        $assets += [ordered]@{
            name = $file.Name
            browser_download_url = $base + [uri]::EscapeDataString($file.Name)
            size = [long]$item.Length
        }
    }
    return ([ordered]@{ tag_name=$Tag; body=$Notes; draft=$false; prerelease=$false; assets=$assets } | ConvertTo-Json -Depth 6)
}

function Test-GiteeRemoteAsset {
    param([string]$Tag, [string]$Name, [string]$Path, [long]$ExpectedSize, [string]$ExpectedHash)
    $tempRoot = Join-Path $root 'obj\gitee-release-verification'
    New-Item -ItemType Directory -Path $tempRoot -Force | Out-Null
    $temp = Join-Path $tempRoot ([guid]::NewGuid().ToString('N') + '.download')
    try {
        $url = 'https://gitee.com/' + $script:GiteeSlug + '/releases/download/' + $Tag + '/' + [uri]::EscapeDataString($Name)
        $null = Invoke-WebRequest -UseBasicParsing -Uri $url -OutFile $temp -TimeoutSec 1800
        $item = Get-Item -LiteralPath $temp
        return ($item.Length -eq $ExpectedSize -and (Get-Sha256 $temp) -eq $ExpectedHash)
    }
    finally {
        if (Test-Path -LiteralPath $temp -PathType Leaf) { Remove-Item -LiteralPath $temp -Force }
    }
}

function Get-GiteeAssetDisposition {
    param([bool]$Draft, [object[]]$ExistingAssets, [long]$ExpectedSize, [bool]$ContentsMatch)
    if ($ExistingAssets.Count -gt 1) { throw 'Gitee Release 存在重复同名附件。' }
    if ($ExistingAssets.Count -eq 0) {
        if (-not $Draft) { throw 'Gitee 已公开版本缺少附件，不会修改公开版本。' }
        return 'Upload'
    }
    $sizeMatches = [long]$ExistingAssets[0].size -eq $ExpectedSize
    if ($sizeMatches -and $ContentsMatch) { return 'Keep' }
    if (-not $Draft) { throw 'Gitee 已公开附件内容不匹配，不会覆盖公开版本。' }
    return 'Replace'
}

function Publish-GiteeRelease {
    param([string]$Tag, [string]$Notes, [string]$TargetCommit, [object[]]$Files)
    $base = 'https://gitee.com/api/v5/repos/' + $script:GiteeSlug
    $release = Invoke-GiteeApi -Method Get -Uri ($base + '/releases/tags/' + [uri]::EscapeDataString($Tag)) -AllowNotFound
    if ($null -eq $release) {
        $release = Invoke-GiteeApi -Method Post -Uri ($base + '/releases') -Form @{
            tag_name=$Tag; name=('学习练习小工具整合包 ' + $Tag); body=$Notes; target_commitish=$TargetCommit; prerelease='true'
        }
    }
    if ($null -eq $release -or [long]$release.id -le 0 -or $release.tag_name -ne $Tag) { throw "Gitee Release $Tag 元数据不正确。" }
    $releaseId = [long]$release.id
    if ($release.prerelease) {
        $release = Invoke-GiteeApi -Method Patch -Uri ($base + '/releases/' + $releaseId) -Form @{
            tag_name=$Tag; name=('学习练习小工具整合包 ' + $Tag); body=$Notes; target_commitish=$TargetCommit; prerelease='true'
        }
        if ($null -eq $release -or $release.tag_name -ne $Tag -or -not $release.prerelease) { throw "无法更新 Gitee 草稿 $Tag。" }
    }
    $assetsUri = $base + '/releases/' + $releaseId + '/attach_files'
    $assets = @(Invoke-GiteeApi -Method Get -Uri ($assetsUri + '?per_page=100'))
    foreach ($file in $Files) {
        $local = Get-Item -LiteralPath $file.Path -ErrorAction Stop
        $hash = Get-Sha256 $file.Path
        $matches = @($assets | Where-Object { $_.name -ceq $file.Name })
        $contentsMatch = $false
        if ($matches.Count -eq 1 -and [long]$matches[0].size -eq $local.Length) {
            $contentsMatch = Test-GiteeRemoteAsset -Tag $Tag -Name $file.Name -Path $file.Path -ExpectedSize $local.Length -ExpectedHash $hash
        }
        $disposition = Get-GiteeAssetDisposition -Draft ([bool]$release.prerelease) -ExistingAssets $matches -ExpectedSize $local.Length -ContentsMatch $contentsMatch
        if ($disposition -eq 'Keep') { continue }
        if ($disposition -eq 'Replace') {
            $attachmentId = [long]$matches[0].id
            if ($attachmentId -le 0) { throw "无法安全删除 Gitee 草稿中的旧附件：$($file.Name)。" }
            $null = Invoke-GiteeApi -Method Delete -Uri ($assetsUri + '/' + $attachmentId)
            $assets = @(Invoke-GiteeApi -Method Get -Uri ($assetsUri + '?per_page=100'))
            if (@($assets | Where-Object { $_.name -ceq $file.Name }).Count -ne 0) { throw "无法确认已删除 Gitee 草稿中的旧附件：$($file.Name)。" }
        }
        $uploaded = Invoke-GiteeUpload -Uri $assetsUri -Path $file.Path -Name $file.Name
        if ($null -eq $uploaded -or [long]$uploaded.id -le 0 -or $uploaded.name -ne $file.Name -or [long]$uploaded.size -ne $local.Length) {
            throw "Gitee 未确认附件上传：$($file.Name)。"
        }
        $assets = @(Invoke-GiteeApi -Method Get -Uri ($assetsUri + '?per_page=100'))
        $matches = @($assets | Where-Object { $_.name -ceq $file.Name })
        if ($matches.Count -ne 1) { throw "Gitee 上传后附件列表不一致：$($file.Name)。" }
        if (-not (Test-GiteeRemoteAsset -Tag $Tag -Name $file.Name -Path $file.Path -ExpectedSize $local.Length -ExpectedHash $hash)) {
            throw "Gitee 上传附件内容校验失败：$($file.Name)。"
        }
    }
    if ($release.prerelease) {
        $null = Invoke-GiteeApi -Method Patch -Uri ($base + '/releases/' + $releaseId) -Form @{
            tag_name=$Tag; name=$release.name; body=$release.body; target_commitish=$release.target_commitish; prerelease='false'
        }
    }
    $published = Invoke-GiteeApi -Method Get -Uri ($base + '/releases/' + $releaseId)
    if ($published.tag_name -ne $Tag -or $published.prerelease) { throw "无法确认 Gitee Release $Tag 已正式公开。" }
    return $published
}

# ============================================================ 主流程

$root = $PSScriptRoot
if (-not $root) { $root = Split-Path -Parent $MyInvocation.MyCommand.Path }
Push-Location $root

try {
    Write-Host ''
    Write-Host '学习练习小工具整合包 · 一键发版' -ForegroundColor Green
    Write-Host "仓库：$root"

    if ((Invoke-GitQuiet rev-parse --is-inside-work-tree) -ne 0) {
        Fail "当前目录不是 git 仓库：$root"
    }
    $sourceBranch = (@(Invoke-Git branch --show-current))[0].Trim()
    if ($sourceBranch -ne 'main') { Fail '双平台发布与 Gitee 更新清单要求从 main 分支执行。' }

    # ---------- 1. 版本号与仓库
    Write-Step '确定版本与仓库'
    if (-not $Version) {
        $Version = New-PlannedVersion
        Write-Info "未指定版本，按最新标签递增修订号：v$Version"
    }
    else {
        $Version = ConvertTo-VersionText $Version
        Write-Info "使用指定版本：v$Version"
    }
    $tag = 'v' + $Version
    $zipName = "PracticeToolkit-$tag-win.zip"
    $script:Slug = Get-RepoSlug
    Write-Info "标签：$tag"
    Write-Info "GitHub 仓库：$script:Slug"
    Write-Info "安装包：$zipName"

    if (-not $Message) { $Message = "Release $tag" }

    # ---------- 2. 凭据（dry run 也校验，提前暴露问题）
    Write-Step '检查 GitHub 与 Gitee 凭据'
    $script:Token = Get-GitHubToken
    $script:GiteeToken = Get-GiteeToken
    try {
        $who = Invoke-GitHubApi -Method Get -Uri 'https://api.github.com/user'
        Write-Info "已认证为：$($who.login)"
        $repoInfo = Invoke-GitHubApi -Method Get -Uri "https://api.github.com/repos/$script:Slug"
        Write-Info "仓库可写检查：$($repoInfo.full_name)（私有：$($repoInfo.private)）"
        $giteeInfo = Invoke-GiteeApi -Method Get -Uri ('https://gitee.com/api/v5/repos/' + $script:GiteeSlug)
        Write-Info "Gitee 仓库可访问：$($giteeInfo.full_name)"
        Assert-GiteeRemote -ProjectRoot $root
    }
    catch {
        Fail "GitHub 或 Gitee API 访问失败：$($_.Exception.Message)"
    }

    # 在本地构建、提交和推送之前拒绝覆盖公开版本，Force 也不能绕过。
    $base = "https://api.github.com/repos/$script:Slug"
    $existingRelease = Get-GitHubReleaseByTag -BaseUri $base -Tag $tag
    Assert-ReleaseDraft -Release $existingRelease -Tag $tag
    $publishedLatest = $null
    try { $publishedLatest = Invoke-GitHubApi -Method Get -Uri "$base/releases/latest" }
    catch {
        if ($null -eq $_.Exception.Response -or [int]$_.Exception.Response.StatusCode -ne 404) { throw }
    }
    Assert-ReleaseVersion -Version $Version -PublishedLatest $publishedLatest
    $giteeLatest = Get-GiteeLatestRelease
    Assert-GiteeReleaseVersion -Version $Version -Tag $tag -PublishedLatest $giteeLatest
    [IO.File]::WriteAllText((Join-Path $root 'version.txt'), ($Version + [Environment]::NewLine), (New-Object Text.UTF8Encoding($false)))

    # ---------- 3. 编译
    Write-Step '编译程序'
    if ($SkipBuild) {
        Write-Info '已指定 -SkipBuild，跳过编译与测试。'
    }
    else {
        & cmd /c "`"$root\build.cmd`""
        if ($LASTEXITCODE -ne 0) { Fail '编译失败，已中止发版。' }
    }

    $exes = @('PracticeToolkit.exe', 'PinyinPractice.exe', 'ArithmeticPractice.exe', 'ScenarioMathPractice.exe', 'PracticeUpdater.exe')
    foreach ($exe in $exes) {
        $path = Join-Path $root $exe
        if (-not (Test-Path $path)) { Fail "缺少可执行文件：$exe。请先完整编译。" }
        Write-Info ("{0}  {1:N0} 字节" -f $exe, (Get-Item $path).Length)
    }

    # ---------- 4. 测试
    Write-Step '运行测试'
    if ($SkipBuild -or $SkipTests) {
        Write-Info '已跳过测试。'
    }
    else {
        & cmd /c "`"$root\test.cmd`""
        if ($LASTEXITCODE -ne 0) { Fail '测试未通过，已中止发版。' }
    }

    # ---------- 5. 打包
    Write-Step '打包安装文件'
    $package = & (Join-Path $root 'package.ps1') -SourceRoot $root -Version $Version
    $stage = $package.Stage
    $zipPath = $package.ZipPath
    $zipSize = (Get-Item $zipPath).Length
    $zipHash = $package.ZipHash
    Write-Info ("已生成 {0}（{1:N0} 字节）" -f $zipName, $zipSize)
    Write-Info "SHA256：$zipHash"
    $notesBody = New-ReleaseNotes -Tag $tag -Notes $Notes -NotesFile $NotesFile -ZipName $zipName -Sha256 $zipHash
    $uploadFiles = @(@{ Path = $zipPath; Name = $zipName })
    foreach ($file in $package.Files) { $uploadFiles += @{ Path = $file.Path; Name = $file.Name } }
    $uploadFiles += @{ Path = $package.ManifestPath; Name = 'update.json' }

    if ($DryRun) {
        Write-Step '预演结束'
        Write-Host ''
        Write-Host '已指定 -DryRun，未提交、未推送、未创建 Release。' -ForegroundColor Yellow
        Write-Host "计划提交：$Message" -ForegroundColor Yellow
        Write-Host "计划标签：$tag" -ForegroundColor Yellow
        Write-Host "计划附件：$zipName、完整程序与数据附件、update.json；GitHub/Gitee 两端上传完整后才公开。" -ForegroundColor Yellow
        exit 0
    }

    # ---------- 6. 提交
    Write-Step '提交到本地仓库'
    & git add -A
    if ($LASTEXITCODE -ne 0) { Fail 'git add 失败。' }

    $staged = @(& git diff --cached --name-only 2>$null)
    if ($staged.Count -eq 0) {
        Write-Info '没有需要提交的变更，跳过提交。'
    }
    else {
        Write-Info ("待提交文件 {0} 个：" -f $staged.Count)
        foreach ($file in $staged) { Write-Info "  $file" }
        Invoke-Git commit -m $Message | Out-Null
        Write-Info '已创建提交。'
    }

    $headBranch = (@(Invoke-Git rev-parse --abbrev-ref HEAD))[0].Trim()
    $headCommit = (@(Invoke-Git rev-parse HEAD))[0].Trim()
    Write-Info "分支：$headBranch"
    Write-Info "提交：$headCommit"

    # ---------- 7. 标签
    Write-Step "准备标签 $tag"
    $tagExists = ((Invoke-GitQuiet rev-parse -q --verify "refs/tags/$tag") -eq 0)
    if ($tagExists) {
        $tagCommit = (@(Invoke-Git rev-list -n 1 $tag))[0].Trim()
        if ($tagCommit -ne $headCommit) {
            if (-not $Force) {
                & git -C $root merge-base --is-ancestor $tagCommit $headCommit
                if ($LASTEXITCODE -ne 0) { Fail "标签 $tag 已存在并指向 $tagCommit，不是当前提交。请换版本号，或加 -Force 强制移动。" }
                $tagRangeFiles = @(Invoke-Git diff --name-only ($tagCommit + '..' + $headCommit))
                if (@($tagRangeFiles | Where-Object { $_ -notin @('updates/latest.json','release.ps1') }).Count -gt 0) {
                    Fail "标签 $tag 之后存在非更新清单改动，拒绝以相同版本续发。请递增版本号。"
                }
                if ($tagRangeFiles -contains 'updates/latest.json') {
                    $indexPath = Join-Path $root 'updates\latest.json'
                    if (-not (Test-Path -LiteralPath $indexPath -PathType Leaf)) { Fail "标签 $tag 之后的 HEAD 不同，但缺少更新清单；拒绝移动标签。" }
                    $existingIndex = Get-Content -LiteralPath $indexPath -Raw -Encoding UTF8 | ConvertFrom-Json
                    if ($existingIndex.tag_name -ne $tag) { Fail "当前更新清单并非 $tag，拒绝移动已有标签。" }
                    Write-Info '检测到先前已提交的同版本 Gitee 清单提交；保留不可变标签并续传。'
                }
                else { Write-Info '检测到仅发布工具的同版本修复提交；保留不可变标签并续传。' }
            }
            else {
                Invoke-Git tag -f -a $tag -m "Release $tag" | Out-Null
                Write-Info '已强制移动标签到当前提交。'
            }
        }
        else {
            Write-Info '标签已指向当前提交。'
        }
    }
    else {
        Invoke-Git tag -a $tag -m "Release $tag" | Out-Null
        Write-Info '已创建标签。'
    }

    # 先验证 Gitee 的分支和标签，避免已知冲突时只推送到 GitHub。
    Write-Step '检查并推送到 Gitee'
    Ensure-GiteeRemote -ProjectRoot $root
    $giteeBranch = @(Invoke-GiteeGit -ProjectRoot $root -GitArguments @('ls-remote','gitee',"refs/heads/$headBranch"))
    if ($giteeBranch.Count -gt 0 -and [string]$giteeBranch[0].Trim()) {
        $giteeHead = (([string]$giteeBranch[0]) -split '\s+')[0]
        Invoke-GiteeGit -ProjectRoot $root -GitArguments @('fetch','gitee',$headBranch) | Out-Null
        & git -C $root merge-base --is-ancestor $giteeHead $headCommit
        if ($LASTEXITCODE -ne 0) { throw 'Gitee 主分支包含本地没有的提交，已停止发布；请先合并 Gitee 修改。' }
    }
    $localTagCommit = (@(Invoke-Git rev-parse ($tag + '^{}')))[0].Trim()
    $remoteTagLines = @(Invoke-GiteeGit -ProjectRoot $root -GitArguments @('ls-remote','gitee',('refs/tags/' + $tag),('refs/tags/' + $tag + '^{}')))
    $remoteTagCommit = $null
    foreach ($line in $remoteTagLines) {
        $columns = ([string]$line -split '\s+')
        if ($columns.Count -ge 2 -and $columns[1] -eq ('refs/tags/' + $tag + '^{}')) { $remoteTagCommit = $columns[0]; break }
        if ($columns.Count -ge 2 -and $columns[1] -eq ('refs/tags/' + $tag) -and -not $remoteTagCommit) { $remoteTagCommit = $columns[0] }
    }
    if ($remoteTagCommit -and $remoteTagCommit -ne $localTagCommit) { throw "Gitee 已有不同提交的标签 $tag，拒绝覆盖。" }

    Invoke-GiteeGit -ProjectRoot $root -GitArguments @('push','gitee',("$headBranch`:$headBranch")) | Out-Null
    if (-not $remoteTagCommit) { Invoke-GiteeGit -ProjectRoot $root -GitArguments @('push','gitee',("refs/tags/$tag")) | Out-Null }
    Write-Info "已推送分支和标签到 Gitee（同提交既有标签保持不变）。"

    # ---------- 8. 推送
    Write-Step '推送到 GitHub'
    $pushArgs = @('push', 'origin', "$headBranch`:$headBranch")
    if ($Force) { $pushArgs += '--force-with-lease' }
    Invoke-Git @pushArgs | Out-Null
    Write-Info "已推送分支 $headBranch。"

    $tagPushArgs = @('push', 'origin', "refs/tags/$tag")
    if ($Force) { $tagPushArgs += '--force' }
    $githubTagLines = @(Invoke-Git ls-remote origin ('refs/tags/' + $tag) ('refs/tags/' + $tag + '^{}'))
    $githubTagCommit = $null
    foreach ($line in $githubTagLines) {
        $columns = ([string]$line -split '\s+')
        if ($columns.Count -ge 2 -and $columns[1] -eq ('refs/tags/' + $tag + '^{}')) { $githubTagCommit = $columns[0]; break }
        if ($columns.Count -ge 2 -and $columns[1] -eq ('refs/tags/' + $tag) -and -not $githubTagCommit) { $githubTagCommit = $columns[0] }
    }
    if ($githubTagCommit -and $githubTagCommit -ne $localTagCommit) { throw "GitHub 已有不同提交的标签 $tag，拒绝覆盖。" }
    if (-not $githubTagCommit) { Invoke-Git @tagPushArgs | Out-Null; Write-Info "已推送标签 $tag。" }
    else { Write-Info "GitHub 已有同提交标签 $tag，保持不可变标签。" }

    # ---------- 9. Release
    Write-Step '创建或续传 GitHub 草稿 Release'
    $release = $existingRelease
    # 提交、测试期间可能有其他发版者公开了版本，上传前必须再次确认。
    # 标签查询不会返回 draft Release，因此从已认证的分页列表中查找。
    $release = Get-GitHubReleaseByTag -BaseUri $base -Tag $tag
    Assert-ReleaseDraft -Release $release -Tag $tag

    if (-not $release) {
        $payloadJson = @{
            tag_name         = $tag
            target_commitish = $headBranch
            name             = "学习练习小工具整合包 $tag"
            body             = $notesBody
            draft            = $true
            prerelease       = $false
        } | ConvertTo-Json -Depth 5
        $release = Invoke-GitHubApi -Method Post -Uri "$base/releases" -Body $payloadJson
        Write-Info "已创建草稿 Release #$($release.id)。"
    }
    else {
        $payloadJson = @{
            tag_name   = $tag
            name       = "学习练习小工具整合包 $tag"
            body       = $notesBody
            draft      = $true
            prerelease = $false
        } | ConvertTo-Json -Depth 5
        $release = Invoke-GitHubApi -Method Patch -Uri "$base/releases/$($release.id)" -Body $payloadJson
        Write-Info "已续传草稿 Release #$($release.id)。"
    }

    # 只替换未公开草稿的附件；所有用户文件始终不进入安装包和更新清单。
    # 同名旧附件先删除，保证附件与本次构建一致。
    # 无附件时 API 可能返回空值、空数组或嵌套空数组，这里逐个校验对象类型，
    # 避免严格模式下访问不存在的 name 属性。
    $assetsRaw = Invoke-GitHubApi -Method Get -Uri "$base/releases/$($release.id)/assets"
    $assets = @()
    if ($null -ne $assetsRaw) {
        foreach ($candidate in @($assetsRaw)) {
            if ($null -eq $candidate) { continue }
            if ($candidate -is [array]) { continue }
            if ($null -eq $candidate.PSObject.Properties['id']) { continue }
            $assets += $candidate
        }
    }
    foreach ($existing in $assets) {
        $existingName = [string]$existing.name
        foreach ($file in $uploadFiles) {
            if ($existingName -eq $file.Name) {
                Invoke-GitHubApi -Method Delete -Uri "$base/releases/assets/$($existing.id)" | Out-Null
                Write-Info "已删除旧附件：$existingName"
                break
            }
        }
    }

    # 上传新附件
    $uploadBase = "https://uploads.github.com/repos/$script:Slug/releases/$($release.id)/assets"
    foreach ($file in $uploadFiles) {
        $encodedName = [uri]::EscapeDataString($file.Name)
        $url = "$uploadBase`?name=$encodedName"
        # 同样需要绕过 5.1 对 stderr 的异常转换。
        $previous = $ErrorActionPreference
        $ErrorActionPreference = 'Continue'
        try {
            $response = & curl.exe -sS -X POST `
                -H "Authorization: token $script:Token" `
                -H 'User-Agent: practice-toolkit-release-script' `
                -H 'Content-Type: application/octet-stream' `
                --data-binary "@$($file.Path)" $url 2>&1
            $curlCode = $LASTEXITCODE
        }
        finally {
            $ErrorActionPreference = $previous
        }
        $responseText = (@($response) | ForEach-Object { [string]$_ }) -join "`n"
        if ($curlCode -ne 0) { Fail "上传附件 $($file.Name) 失败（curl 退出码 $curlCode）：$responseText" }
        try {
            $parsed = $responseText | ConvertFrom-Json
        }
        catch {
            Fail "上传附件 $($file.Name) 返回无法解析：$responseText"
        }
        if ([string]$parsed.state -ne 'uploaded') { Fail "上传附件 $($file.Name) 失败：$responseText" }
        if ([string]$parsed.name -cne $file.Name -or [long]$parsed.size -ne (Get-Item -LiteralPath $file.Path).Length) {
            Fail "上传附件名称或大小不一致：$($file.Name)，草稿将保持未公开。"
        }
        Write-Info ("已上传 {0}（{1:N0} 字节）" -f $parsed.name, $parsed.size)
    }

    # 再查询一次服务端附件，全部就绪后才让客户端发现新版本。
    $verifiedAssets = @(Invoke-GitHubApi -Method Get -Uri "$base/releases/$($release.id)/assets")
    Assert-ReleaseAssets -Assets $verifiedAssets -Files $uploadFiles

    # Gitee Release 完整后才提交公开清单，避免客户端先看到尚未可下载的版本。
    Write-Step '创建或续传 Gitee Release 并生成更新清单'
    $null = Publish-GiteeRelease -Tag $tag -Notes $notesBody -TargetCommit $headCommit -Files $uploadFiles
    $indexPath = Join-Path $root 'updates\latest.json'
    New-Item -ItemType Directory -Path (Split-Path -Parent $indexPath) -Force | Out-Null
    $indexText = New-GiteeLatestIndex -Tag $tag -Notes $notesBody -Files $uploadFiles -Repository $script:GiteeSlug
    [IO.File]::WriteAllText($indexPath, ($indexText + "`n"), (New-Object Text.UTF8Encoding($false)))
    & git add -- updates/latest.json
    if ($LASTEXITCODE -ne 0) { throw '无法暂存 Gitee 更新清单。' }
    $indexStaged = @(& git diff --cached --name-only -- updates/latest.json 2>$null)
    if ($indexStaged.Count -gt 0) {
        Invoke-Git commit -m ("Publish Gitee update index $tag") | Out-Null
        Write-Info '已提交 Gitee 更新清单。'
    }
    Invoke-Git push origin ("$headBranch`:$headBranch") | Out-Null
    Invoke-GiteeGit -ProjectRoot $root -GitArguments @('push','gitee',("$headBranch`:$headBranch")) | Out-Null
    Write-Info 'Gitee 更新清单已同步到两端主分支。'

    Write-Step '公开 GitHub Release'
    $publish = @{ draft=$false; prerelease=$false; make_latest='true' } | ConvertTo-Json
    $release = Invoke-GitHubApi -Method Patch -Uri "$base/releases/$($release.id)" -Body $publish
    Write-Info '全部附件校验完成，正式版本已公开。'

    # ---------- 10. 结果
    Write-Step '发版完成'
    $final = Invoke-GitHubApi -Method Get -Uri "$base/releases/tags/$tag"
    $finalAssets = @($final.assets | Where-Object { $null -ne $_ })
    Write-Host ''
    Write-Host ("版本：{0}" -f $final.tag_name) -ForegroundColor Green
    Write-Host ("页面：{0}" -f $final.html_url) -ForegroundColor Green
    Write-Host ("SHA256：{0}" -f $zipHash)
    Write-Host ''
    Write-Host '附件：'
    foreach ($asset in $finalAssets) {
        Write-Host ("  - {0}（{1:N0} 字节）" -f $asset.name, $asset.size)
    }
    Write-Host ''
    exit 0
}
catch {
    Write-Host ''
    Write-Host "[失败] $($_.Exception.Message)" -ForegroundColor Red
    if ($_.ScriptStackTrace) {
        Write-Host '调用栈：' -ForegroundColor DarkGray
        Write-Host $_.ScriptStackTrace -ForegroundColor DarkGray
    }
    exit 1
}
finally {
    Pop-Location
}
