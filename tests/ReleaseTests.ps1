#Requires -Version 5.1
# 只从 AST 提取纯校验函数；绝不执行发版主流程、凭据读取或任何网络操作。
param([Parameter(Mandatory=$true)][string]$SourceRoot)
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version 2.0
$tokens=$null; $errors=$null
$ast = [Management.Automation.Language.Parser]::ParseFile((Join-Path $SourceRoot 'release.ps1'), [ref]$tokens, [ref]$errors)
if ($errors.Count -gt 0) { throw $errors[0].Message }
$selected = @('Assert-ReleaseDraft','Assert-ReleaseVersion','Assert-ReleaseAssets','ConvertTo-VersionText','Get-Sha256')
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
Check 'new release may start as draft' { Assert-ReleaseDraft -Release $null -Tag 'v2.0.0' }
Check 'draft may resume' { Assert-ReleaseDraft -Release ([pscustomobject]@{draft=$true}) -Tag 'v2.0.0' }
Check 'published release is immutable' { Assert-ReleaseDraft -Release ([pscustomobject]@{draft=$false}) -Tag 'v2.0.0' } $true
Check 'first public version allowed' { Assert-ReleaseVersion -Version '2.0.0' -PublishedLatest $null }
Check 'higher numeric version allowed' { Assert-ReleaseVersion -Version '1.10.0' -PublishedLatest ([pscustomobject]@{tag_name='v1.9.0'}) }
Check 'same public version rejected' { Assert-ReleaseVersion -Version '1.0.0' -PublishedLatest ([pscustomobject]@{tag_name='v1.0.0'}) } $true
Check 'lower public version rejected' { Assert-ReleaseVersion -Version '1.0.0' -PublishedLatest ([pscustomobject]@{tag_name='v2.0.0'}) } $true
Check 'prerelease version text rejected' { [void](ConvertTo-VersionText 'v1.0.0-beta') } $true
$fixture=Join-Path $SourceRoot ('obj/release-tests-' + [Guid]::NewGuid().ToString('N'))
[void](New-Item -ItemType Directory -Path $fixture -Force)
$sample=Join-Path $fixture 'sample.txt'
[IO.File]::WriteAllText($sample, 'release fixture', (New-Object Text.UTF8Encoding($false)))
$files=@([pscustomobject]@{Name='sample.txt'; Path=$sample})
$good=[pscustomobject]@{name='sample.txt'; state='uploaded'; size=(Get-Item -LiteralPath $sample).Length; digest=('sha256:' + (Get-Sha256 $sample))}
Check 'complete asset may publish' { Assert-ReleaseAssets -Assets @($good) -Files $files }
Check 'missing asset cannot publish' { Assert-ReleaseAssets -Assets @() -Files $files } $true
Check 'duplicate asset cannot publish' { Assert-ReleaseAssets -Assets @($good,$good) -Files $files } $true
Check 'wrong size cannot publish' { Assert-ReleaseAssets -Assets @([pscustomobject]@{name='sample.txt';state='uploaded';size=1}) -Files $files } $true
Check 'unfinished asset cannot publish' { Assert-ReleaseAssets -Assets @([pscustomobject]@{name='sample.txt';state='new';size=$good.size}) -Files $files } $true
Check 'wrong digest cannot publish' { Assert-ReleaseAssets -Assets @([pscustomobject]@{name='sample.txt';state='uploaded';size=$good.size;digest='sha256:bad'}) -Files $files } $true
# 单独删除这两个明确创建的路径，不递归清理源目录。
Remove-Item -LiteralPath $sample
Remove-Item -LiteralPath $fixture
Write-Output "RELEASE TESTS: PASS ($script:checks checks)"
