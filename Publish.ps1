#requires -Version 7.2

<#
.SYNOPSIS
构建、验证 MyNUnit Windows x64 自包含版，可选发布到 GitHub。
.EXAMPLE
pwsh -File ./Publish.ps1 0.1.1
.EXAMPLE
pwsh -File ./Publish.ps1 0.1.1 -Publish -Notes '改进测试树和失败详情。'
.DESCRIPTION
需要 Windows、Git、.NET 10 或更高版本 SDK、.NET 6 运行时及 .NET Framework 4.8。
默认只在 artifacts/releases 下生成 ZIP。正式发布前将改动提交到 main。
-Publish 会推送 main、创建 GitHub Release 草稿，校验附件后发布正式版。
认证使用 GH_TOKEN、GITHUB_TOKEN 或 Git 凭据管理器，需要仓库 Contents 写权限。
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory, Position=0)]
    [ValidatePattern('^v?(0|[1-9]\d*)\.(0|[1-9]\d*)\.(0|[1-9]\d*)$')]
    [string]$Version,
    [switch]$Publish,
    [string]$Notes = ''
)

$ErrorActionPreference = 'Stop'
if (!$IsWindows) { throw '请在 Windows 上运行此脚本。' }
$Version = $Version.TrimStart('v','V')
$tag = "v$Version"
$repo = 'martinzzrrxx/mynunit'
$api = "https://api.github.com/repos/$repo"
$assetName = "MyNUnit-$tag-win-x64-self-contained.zip"

function Invoke-Checked([string]$Command, [string[]]$Arguments) {
    & $Command @Arguments
    if ($LASTEXITCODE -ne 0) { throw "$Command $($Arguments -join ' ') 失败，退出码 $LASTEXITCODE。" }
}

function Assert-ReleaseSource {
    if ((Invoke-Checked git @('branch','--show-current')) -ne 'main') { throw '请从 main 发布。' }
    if (Invoke-Checked git @('status','--porcelain')) { throw '请先提交工作区改动，再正式发布。' }
    if ((Invoke-Checked git @('rev-parse','HEAD')) -ne $commit) { throw '构建期间提交发生变化，请重试。' }
    if ((Invoke-Checked git @('remote','get-url','--push','origin')) -notin @("https://github.com/$repo.git","https://github.com/$repo","git@github.com:$repo.git")) {
        throw "请确认 origin 指向 $repo。"
    }
}

function Get-ReleaseToken {
    if ($env:GH_TOKEN) { return $env:GH_TOKEN }
    if ($env:GITHUB_TOKEN) { return $env:GITHUB_TOKEN }
    $credential = "protocol=https`nhost=github.com`npath=$repo.git`n`n" | git credential fill
    $password = $credential | Where-Object { $_.StartsWith('password=') }
    if (!$password) { throw '请登录 GitHub 或设置 GH_TOKEN。' }
    return $password.Substring(9)
}

function Invoke-ReleaseApi([string]$Path, [string]$Method='GET', [hashtable]$Body, [string]$Upload) {
    $url = "$api/$Path"
    $options = @('--silent','--show-error','--fail-with-body','--connect-timeout','20','--max-time','600','-H','@-','-X',$Method)
    if ($Upload) {
        $url = "https://uploads.github.com/repos/$repo/$Path"
        $options += @('-H','Content-Type: application/zip','--data-binary',"@$Upload")
    } elseif ($Body) {
        $json = Join-Path $work 'request.json'
        $Body | ConvertTo-Json -Depth 6 | Set-Content -LiteralPath $json -Encoding utf8NoBOM
        $options += @('-H','Content-Type: application/json','--data-binary',"@$json")
    }
    # 通过标准输入传递认证头，避免令牌进入命令行。
    $response = "Authorization: Bearer $token" | curl.exe @options $url
    if ($LASTEXITCODE) { throw "GitHub $Method $Path 失败。$($response -join ' ')" }
    $response | ConvertFrom-Json
}

Push-Location $PSScriptRoot
$work = $null
try {
    $commit = Invoke-Checked git @('rev-parse','HEAD')
    if ($Publish) {
        Assert-ReleaseSource
        if (Invoke-Checked git @('ls-remote','origin',"refs/tags/$tag")) { throw "$tag 已存在，请使用新版本号。" }
        $token = Get-ReleaseToken
        $releases = Invoke-ReleaseApi 'releases?per_page=100'
        $existing = $releases | Where-Object tag_name -eq $tag
        if ($existing -and (!$existing.draft -or $existing.target_commitish -ne $commit -or $existing.assets.Count)) {
            throw "已有同名版本或带附件的草稿，请先检查 https://github.com/$repo/releases 。"
        }
    }

    $output = Join-Path $PSScriptRoot "artifacts/releases/$tag"
    [IO.Directory]::CreateDirectory($output) | Out-Null
    $workName = [guid]::NewGuid().ToString('N')
    $work = (New-Item -ItemType Directory -Path (Join-Path $output $workName)).FullName
    $package = Join-Path $work 'win-x64'
    $archive = Join-Path $work $assetName
    Write-Host "正在构建 $tag Windows x64 自包含版…"
    $buildOptions = @('--disable-build-servers','-m:1','-p:UseSharedCompilation=false','--nologo')
    Invoke-Checked dotnet (@('publish','src/MyNUnit.Desktop','-c','Release','-r','win-x64','--self-contained','true',"-p:Version=$Version",'-o',$package) + $buildOptions)
    foreach ($project in 'MyNUnit.SampleTests','MyNUnit.LegacySampleTests','MyNUnit.DesktopSmoke') {
        Invoke-Checked dotnet (@('build',"tests/$project",'-c','Debug') + $buildOptions)
    }

    [IO.Compression.ZipFile]::CreateFromDirectory($package, $archive)
    $check = Join-Path $work 'extracted'
    [IO.Compression.ZipFile]::ExtractToDirectory($archive, $check)
    foreach ($file in 'MyNUnit.Desktop.exe','coreclr.dll','hostfxr.dll','hostpolicy.dll') {
        if (!(Test-Path -LiteralPath "$check/$file")) { throw "缺少 $file" }
    }
    $product = (Get-Item "$check/MyNUnit.Desktop.exe").VersionInfo.ProductVersion
    if ($product.Split('+')[0] -ne $Version) { throw "程序版本不匹配：$product" }
    Invoke-Checked pwsh @('-NoProfile','-File','tests/Verify-Runner.ps1','-RunnerPath',"$check/Runner/MyNUnit.Runner.dll")
    Invoke-Checked pwsh @('-NoProfile','-File','tests/Verify-LegacyRunner.ps1','-RunnerPath',"$check/LegacyRunner/MyNUnit.LegacyRunner.exe")
    Invoke-Checked pwsh @('-NoProfile','-File','tests/Verify-Desktop.ps1','-PublishDirectory',$check)

    $hash = (Get-FileHash -LiteralPath $archive -Algorithm SHA256).Hash.ToLowerInvariant()
    $zip = Join-Path $output $assetName
    [IO.File]::Move($archive, $zip, $true)
    Write-Host "已验证 $zip"
    Write-Host "SHA-256 $hash"
    if (!$Publish) { return }

    Assert-ReleaseSource
    Invoke-Checked git @('push','origin',"${commit}:refs/heads/main")
    $description = @"
$Notes

### Windows x64 安装

下载 **$assetName**，完整解压后打开 **MyNUnit.Desktop.exe**。应用内置 .NET 10，请保留 Runner 和 LegacyRunner 目录。现代 .NET 测试需要安装测试程序集对应的运行时，旧版 NUnit 2 测试需要 .NET Framework 4.8。

SHA-256 $hash
"@
    if (!$existing) {
        $existing = Invoke-ReleaseApi 'releases' POST @{
            tag_name=$tag; target_commitish=$commit; name="MyNUnit $tag · Windows x64"; draft=$true; prerelease=$false
        }
    }
    $id = $existing.id
    if (!$id -or !$existing.draft) { throw '未获得有效发布草稿。' }
    $asset = Invoke-ReleaseApi "releases/$id/assets?name=$assetName" POST -Upload $zip
    if ($asset.state -ne 'uploaded' -or $asset.digest -ne "sha256:$hash") {
        throw "附件校验失败，请检查草稿 https://github.com/$repo/releases 。"
    }
    $release = Invoke-ReleaseApi "releases/$id" PATCH @{body=$description.Trim(); draft=$false; prerelease=$false}
    if ($release.draft -or $release.tag_name -ne $tag) { throw '请检查 GitHub 发布状态。' }
    Write-Host "已发布 $($release.html_url)"
    Write-Host $release.assets[0].browser_download_url
}
finally {
    Pop-Location
    if ($work -and (Resolve-Path -LiteralPath $work).Path -eq (Join-Path $output $workName)) {
        Remove-Item -LiteralPath $work -Recurse -Force
    }
}
