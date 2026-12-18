#Requires -Version 5.1
# 只从 AST 提取纯校验函数；绝不执行发版主流程、凭据读取或任何网络操作。
param([Parameter(Mandatory=$true)][string]$SourceRoot)
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version 2.0
$tokens=$null; $errors=$null
$ast = [Management.Automation.Language.Parser]::ParseFile((Join-Path $SourceRoot 'release.ps1'), [ref]$tokens, [ref]$errors)
if ($errors.Count -gt 0) { throw $errors[0].Message }
$selected = @('Assert-ReleaseDraft','Assert-ReleaseVersion','Assert-GiteeReleaseVersion','Assert-ReleaseAssets','Assert-GiteeRemote','ConvertTo-VersionText','Get-Sha256','New-GiteeLatestIndex','Get-GiteeLatestRelease','Get-GiteeAssetDisposition','Test-GiteeRemoteAsset')
$definitions = @($ast.FindAll({ param($node) $node -is [Management.Automation.Language.FunctionDefinitionAst] }, $true))
foreach ($definition in $definitions) {
    if ($selected -contains $definition.Name) { Invoke-Expression $definition.Extent.Text }
}
# 将参数校验的 Fail 转为测试异常，防止测试分支调用 exit。
function Fail { param([string]$Text) throw $Text }
$script:checks=0
# 对纯函数运行正反用例，异常必须与预期一致才计为通过。
function Check {
    param([string]$Name, [scriptblock]$Body, [bool]$Reject=$false)
    $threw=$false
    try { & $Body } catch { if (-not $Reject) { throw }; $threw=$true }
    if ($Reject -and -not $threw) { throw "Expected rejection: $Name" }
    $script:checks++
    Write-Output "PASS: $Name"
}
$script:GiteeSlug='zhao-yuhai/study-practice'
function Invoke-GiteeApi {
    param([string]$Method,[string]$Uri)
    if ($Uri -like '*page=1') {
        return @(
            [pscustomobject]@{tag_name='v1.9.0';prerelease=$false},
            [pscustomobject]@{tag_name='v1.10.0';prerelease=$false},
            [pscustomobject]@{tag_name='v2.0.0';prerelease=$true},
            [pscustomobject]@{tag_name='not-a-version';prerelease=$false}
        )
    }
    return @()
}
Check 'Gitee latest release uses highest stable numeric version' { if ((Get-GiteeLatestRelease).tag_name -ne 'v1.10.0') { throw 'Gitee latest release selection mismatch.' } }
Check 'configured Gitee remote is accepted for preflight' { Assert-GiteeRemote -ProjectRoot $SourceRoot }
Check 'new release may start as draft' { Assert-ReleaseDraft -Release $null -Tag 'v2.0.0' }
Check 'draft may resume' { Assert-ReleaseDraft -Release ([pscustomobject]@{draft=$true}) -Tag 'v2.0.0' }
Check 'published release is immutable' { Assert-ReleaseDraft -Release ([pscustomobject]@{draft=$false}) -Tag 'v2.0.0' } $true
Check 'same Gitee tag may resume only for later asset verification' { Assert-GiteeReleaseVersion -Version '1.10.0' -Tag 'v1.10.0' -PublishedLatest ([pscustomobject]@{tag_name='v1.10.0'}) }
Check 'older version cannot replace a newer Gitee release' { Assert-GiteeReleaseVersion -Version '1.9.0' -Tag 'v1.9.0' -PublishedLatest ([pscustomobject]@{tag_name='v1.10.0'}) } $true
Check 'Gitee tag comparison is case-sensitive for retry eligibility' { Assert-GiteeReleaseVersion -Version '1.2.3' -Tag 'v1.2.3' -PublishedLatest ([pscustomobject]@{tag_name='V1.2.3'}) } $true
Check 'draft missing attachment can upload' { if ((Get-GiteeAssetDisposition -Draft $true -ExistingAssets @() -ExpectedSize 10 -ContentsMatch $false) -ne 'Upload') { throw 'Expected upload.' } }
Check 'Gitee draft can replace mismatched attachment' { if ((Get-GiteeAssetDisposition -Draft $true -ExistingAssets @([pscustomobject]@{size=10;id=3}) -ExpectedSize 10 -ContentsMatch $false) -ne 'Replace') { throw 'Expected draft replacement.' } }
Check 'matching Gitee draft asset is retained' { if ((Get-GiteeAssetDisposition -Draft $true -ExistingAssets @([pscustomobject]@{size=10;id=3}) -ExpectedSize 10 -ContentsMatch $true) -ne 'Keep') { throw 'Expected matching asset retention.' } }
Check 'published Gitee attachment is immutable' { Get-GiteeAssetDisposition -Draft $false -ExistingAssets @([pscustomobject]@{size=10;id=3}) -ExpectedSize 10 -ContentsMatch $false } $true
Check 'missing Gitee published attachment is not recreated' { Get-GiteeAssetDisposition -Draft $false -ExistingAssets @() -ExpectedSize 10 -ContentsMatch $false } $true
Check 'first public version allowed' { Assert-ReleaseVersion -Version '2.0.0' -PublishedLatest $null }
Check 'higher numeric version allowed' { Assert-ReleaseVersion -Version '1.10.0' -PublishedLatest ([pscustomobject]@{tag_name='v1.9.0'}) }
Check 'same public version rejected' { Assert-ReleaseVersion -Version '1.0.0' -PublishedLatest ([pscustomobject]@{tag_name='v1.0.0'}) } $true
Check 'lower public version rejected' { Assert-ReleaseVersion -Version '1.0.0' -PublishedLatest ([pscustomobject]@{tag_name='v2.0.0'}) } $true
Check 'prerelease version text rejected' { [void](ConvertTo-VersionText 'v1.0.0-beta') } $true
$fixture=Join-Path $SourceRoot ('obj/release-tests-' + [Guid]::NewGuid().ToString('N'))
[void](New-Item -ItemType Directory -Path $fixture -Force)
$root = $SourceRoot
$script:GiteeSlug='zhao-yuhai/study-practice'
$script:RemoteAssetContent='release fixture'
function Invoke-WebRequest {
    param([switch]$UseBasicParsing,[string]$Uri,[string]$OutFile,[int]$TimeoutSec)
    [IO.File]::WriteAllText($OutFile,$script:RemoteAssetContent,(New-Object Text.UTF8Encoding($false)))
    return [pscustomobject]@{StatusCode=200}
}
$sample=Join-Path $fixture 'sample.txt'
[IO.File]::WriteAllText($sample, 'release fixture', (New-Object Text.UTF8Encoding($false)))
$files=@([pscustomobject]@{Name='sample.txt'; Path=$sample})
$good=[pscustomobject]@{name='sample.txt'; state='uploaded'; size=(Get-Item -LiteralPath $sample).Length; digest=('sha256:' + (Get-Sha256 $sample))}
Check 'complete asset may publish' { Assert-ReleaseAssets -Assets @($good) -Files $files }
Check 'Gitee public index exposes stable release asset URL' {
    $index = New-GiteeLatestIndex -Tag 'v1.2.3' -Notes 'Gitee fixture' -Files @([pscustomobject]@{Path=$sample;Name='sample.txt'}) -Repository 'zhao-yuhai/study-practice' | ConvertFrom-Json
    if ($index.tag_name -ne 'v1.2.3' -or $index.draft -or $index.prerelease -or $index.assets.Count -ne 1 -or $index.assets[0].name -ne 'sample.txt' -or $index.assets[0].browser_download_url -ne 'https://gitee.com/zhao-yuhai/study-practice/releases/download/v1.2.3/sample.txt') { throw 'Gitee public index contract mismatch.' }
}
Check 'Gitee remote asset verification returns only a matching boolean' {
    $verified = Test-GiteeRemoteAsset -Tag 'v1.2.3' -Name 'sample.txt' -Path $sample -ExpectedSize (Get-Item $sample).Length -ExpectedHash (Get-Sha256 $sample)
    if ($verified -isnot [bool] -or -not $verified) { throw 'Expected one true verification result.' }
}
Check 'same-size Gitee remote content mismatch is not accepted' {
    $script:RemoteAssetContent='evil----fixture'
    $verified = Test-GiteeRemoteAsset -Tag 'v1.2.3' -Name 'sample.txt' -Path $sample -ExpectedSize (Get-Item $sample).Length -ExpectedHash (Get-Sha256 $sample)
    if ($verified -isnot [bool] -or $verified) { throw 'Mismatched contents were accepted.' }
    $script:RemoteAssetContent='release fixture'
}
Check 'missing asset cannot publish' { Assert-ReleaseAssets -Assets @() -Files $files } $true
Check 'duplicate asset cannot publish' { Assert-ReleaseAssets -Assets @($good,$good) -Files $files } $true
Check 'wrong size cannot publish' { Assert-ReleaseAssets -Assets @([pscustomobject]@{name='sample.txt';state='uploaded';size=1}) -Files $files } $true
Check 'unfinished asset cannot publish' { Assert-ReleaseAssets -Assets @([pscustomobject]@{name='sample.txt';state='new';size=$good.size}) -Files $files } $true
Check 'wrong digest cannot publish' { Assert-ReleaseAssets -Assets @([pscustomobject]@{name='sample.txt';state='uploaded';size=$good.size;digest='sha256:bad'}) -Files $files } $true
# 单独删除这两个明确创建的路径，不递归清理源目录。
Remove-Item -LiteralPath $sample
Remove-Item -LiteralPath $fixture
Write-Output "RELEASE TESTS: PASS ($script:checks checks)"
