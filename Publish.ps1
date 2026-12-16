#requires -Version 7.2

<#
.SYNOPSIS
构建、验证 MyNUnit Windows x64 自包含版，可选发布到 GitHub。
.EXAMPLE
pwsh -File ./Publish.ps1 0.1.1
.EXAMPLE
pwsh -File ./Publish.ps1 0.1.1 -Publish -Notes 'Improved the test tree and failure details.'
.PARAMETER Notes
GitHub Release 页面仅使用英文，请提供英文更新说明。
.DESCRIPTION
需要 Windows、Git、.NET 10 或更高版本 SDK、.NET 6 运行时及 .NET Framework 4.8。
默认在 artifacts/releases 下生成安装包、便携 ZIP 和更新文件。首次运行自动安装项目指定版本的 vpk。
可用 MYNUNIT_SIGN_PARAMS 指定证书存储区的签名参数，请勿传入密码。正式发布前将改动提交到 main。
本地验证增量包可传入 -PreviousReleaseDirectory artifacts/releases/v0.5.0。
-Publish 会推送 main、创建 GitHub Release 草稿，校验附件后发布正式版。
认证使用 GH_TOKEN、GITHUB_TOKEN 或 Git 凭据管理器，需要仓库 Contents 写权限。
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory, Position=0)]
    [ValidatePattern('^v?(0|[1-9]\d*)\.(0|[1-9]\d*)\.(0|[1-9]\d*)$')]
    [string]$Version,
    [switch]$Publish,
    [string]$Notes = '',
    [string]$PreviousReleaseDirectory
)

$ErrorActionPreference = 'Stop'
if ($Publish -and $Notes -match '\p{IsCJKUnifiedIdeographs}') {
    throw 'GitHub release notes must be in English. Translate the text supplied to -Notes before publishing.'
}
if (!$IsWindows) { throw '请在 Windows 上运行此脚本。' }
$Version = $Version.TrimStart('v','V')
$tag = "v$Version"
$repo = 'martinzzrrxx/mynunit'
$api = "https://api.github.com/repos/$repo"
$assetName = "MyNUnit-$tag-win-x64-self-contained.zip"
$appId = 'MyNUnit.Desktop'
$setupName = 'MyNUnit-Setup.exe'
$indexName = 'releases.win.json'

function Invoke-Checked([string]$Command, [string[]]$Arguments) {
    & $Command @Arguments
    if ($LASTEXITCODE -ne 0) { throw "$Command 失败，退出码 $LASTEXITCODE。" }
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
        $options += @('-H','Content-Type: application/octet-stream','--data-binary',"@$Upload")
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
    $project = [xml](Get-Content src/MyNUnit.Desktop/MyNUnit.Desktop.csproj -Raw)
    $toolVersion = ($project.Project.ItemGroup.PackageReference | Where-Object Include -eq Velopack).Version
    $toolDir = Join-Path $PSScriptRoot "artifacts/vpk/$toolVersion"
    $vpk = Join-Path $toolDir 'vpk.exe'
    if (!(Test-Path -LiteralPath $vpk)) {
        Invoke-Checked dotnet @('tool','install','vpk','--version',$toolVersion,'--tool-path',$toolDir)
    }
    if ($Publish) {
        if ($PreviousReleaseDirectory) { throw '正式发布自动从 GitHub 获取上一个版本。' }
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
    $feed = (New-Item -ItemType Directory -Path (Join-Path $work 'feed')).FullName
    Write-Host "正在构建 $tag Windows x64 自包含版…"
    $buildOptions = @('--disable-build-servers','-m:1','-p:UseSharedCompilation=false','--nologo')
    Invoke-Checked dotnet (@('publish','src/MyNUnit.Desktop','-c','Release','-r','win-x64','--self-contained','true',"-p:Version=$Version",'-o',$package) + $buildOptions)
    # Keep debugging symbols locally, outside both distribution formats.
    foreach ($symbol in Get-ChildItem -LiteralPath $package -File -Recurse -Filter '*.pdb') {
        $destination = Join-Path "$output/symbols" ([IO.Path]::GetRelativePath($package, $symbol.FullName))
        [IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($destination)) | Out-Null
        [IO.File]::Move($symbol.FullName, $destination, $true)
    }
    if ($Publish) {
        $previous = $releases | Where-Object { !$_.draft -and !$_.prerelease -and $_.tag_name -match '^v\d+\.\d+\.\d+$' } |
            Sort-Object { [version]$_.tag_name.Substring(1) } -Descending | Select-Object -First 1
        if ($previous -and [version]$previous.tag_name.Substring(1) -ge [version]$Version) { throw '版本号必须高于最新正式版。' }
        foreach ($item in $previous.assets | Where-Object { $_.name -eq $indexName -or $_.name -match '^MyNUnit\.Desktop-\d+\.\d+\.\d+-full\.nupkg$' }) {
            $dest = Join-Path $feed $item.name
            Invoke-Checked curl.exe @('-fsSL','--retry','3','--max-time','600','-o',$dest,$item.browser_download_url)
            if ("sha256:$((Get-FileHash -LiteralPath $dest).Hash)" -ne $item.digest) { throw "上版附件校验失败 $($item.name)" }
        }
    } elseif ($PreviousReleaseDirectory) {
        Copy-Item -LiteralPath (Join-Path $PreviousReleaseDirectory $indexName) -Destination $feed
        $base = @(Get-ChildItem -LiteralPath $PreviousReleaseDirectory -File -Filter "$appId-*-full.nupkg")
        if ($base.Count -ne 1) { throw '上版目录必须包含一个完整更新包。' }
        Copy-Item -LiteralPath $base[0].FullName -Destination $feed
    }
    $basePackages = @(Get-ChildItem -LiteralPath $feed -Filter "$appId-*-full.nupkg" -File)
    $hasBase = Test-Path -LiteralPath "$feed/$indexName"
    if ($basePackages.Count -ne [int]$hasBase) { throw '上版完整包和更新索引必须同时存在。' }
    $signing = @()
    if ($env:MYNUNIT_SIGN_PARAMS) { $signing = @('--signParams',$env:MYNUNIT_SIGN_PARAMS) }
    Invoke-Checked $vpk (@('pack','--packId',$appId,'--packVersion',$Version,'--packDir',$package,
        '--mainExe','MyNUnit.Desktop.exe','--packTitle','MyNUnit','--packAuthors','martinzzrrxx',
        '--icon','src/MyNUnit.Desktop/Assets/MyNUnit.ico','--outputDir',$feed,'--channel','win','--runtime','win-x64') + $signing)
    $fullName = "$appId-$Version-full.nupkg"
    $deltaName = "$appId-$Version-delta.nupkg"
    $index = Get-Content -LiteralPath "$feed/$indexName" -Raw | ConvertFrom-Json
    $required = @($fullName)
    if ($hasBase) { $required += $deltaName }
    foreach ($name in $required) {
        $entry = @($index.Assets | Where-Object FileName -eq $name)
        if ($entry.Count -ne 1 -or $entry[0].SHA256 -ne (Get-FileHash -LiteralPath "$feed/$name").Hash) {
            throw "更新索引或校验值不匹配 $name"
        }
    }
    # GitHubSource reads each release separately. Only reference assets uploaded with this tag.
    $index.Assets = @($index.Assets | Where-Object { $_.FileName -in $required })
    $index | ConvertTo-Json -Depth 8 | Set-Content -LiteralPath "$feed/$indexName" -Encoding utf8NoBOM
    $bundle = [IO.Compression.ZipFile]::OpenRead("$feed/$fullName")
    try {
        foreach ($file in 'MyNUnit.Desktop.exe','coreclr.dll','Runner/MyNUnit.Runner.dll','LegacyRunner/MyNUnit.LegacyRunner.exe') {
            if (!$bundle.GetEntry("lib/app/$file")) { throw "更新包缺少 $file" }
        }
        if ($bundle.Entries.FullName -match '\.pdb$') { throw '更新包包含调试符号。' }
    } finally { $bundle.Dispose() }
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
    if ($hasBase) {
        Invoke-Checked dotnet @('tests/MyNUnit.DesktopSmoke/bin/Debug/net10.0/MyNUnit.DesktopSmoke.dll',
            '--verify-update',$basePackages[0].FullName,$feed)
    }

    $files = [ordered]@{
        $setupName = "$feed/$appId-win-Setup.exe"
        $assetName = $archive
        $indexName = "$feed/$indexName"
        $fullName = "$feed/$fullName"
    }
    if ($hasBase) { $files[$deltaName] = "$feed/$deltaName" }
    $hashes = @{}
    foreach ($name in $files.Keys) {
        $hashes[$name] = (Get-FileHash -LiteralPath $files[$name]).Hash.ToLowerInvariant()
    }
    foreach ($name in $files.Keys) {
        [IO.File]::Move($files[$name], (Join-Path $output $name), $true)
        Write-Host "$name SHA-256 $($hashes[$name])"
    }
    Write-Host "安装程序 $(Join-Path $output $setupName)"
    if (!$Publish) { return }

    Assert-ReleaseSource
    Invoke-Checked git @('push','origin',"${commit}:refs/heads/main")
    $description = @"
$Notes

### Installation on Windows x64

- **Installer (recommended)** — Download and run [$setupName](https://github.com/$repo/releases/download/$tag/$setupName) to enable in-app updates. If you use an older ZIP release, run the installer once to switch to in-app updates.
- **Portable version** — Download **$assetName** and extract the entire archive.

You can skip the JSON and .nupkg files. MyNUnit includes .NET 10. To run modern .NET tests, install the runtime targeted by your test assembly. Legacy NUnit 2 tests require .NET Framework 4.8.

### SHA-256 checksums

- Installer — $($hashes[$setupName])
- Portable ZIP — $($hashes[$assetName])
"@
    if (!$existing) {
        $existing = Invoke-ReleaseApi 'releases' POST @{
            tag_name=$tag; target_commitish=$commit; name="MyNUnit $tag · Windows x64"; draft=$true; prerelease=$false
        }
    }
    $id = $existing.id
    if (!$id -or !$existing.draft) { throw '未获得有效发布草稿。' }
    foreach ($name in $files.Keys) {
        $asset = Invoke-ReleaseApi "releases/$id/assets?name=$name" POST -Upload (Join-Path $output $name)
        if ($asset.state -ne 'uploaded' -or $asset.digest -ne "sha256:$($hashes[$name])") {
            throw "附件 $name 校验失败，请检查草稿 https://github.com/$repo/releases 。"
        }
    }
    $release = Invoke-ReleaseApi "releases/$id" PATCH @{name="MyNUnit $tag · Windows x64"; body=$description.Trim(); draft=$false; prerelease=$false}
    if ($release.draft -or $release.tag_name -ne $tag) { throw '请检查 GitHub 发布状态。' }
    Write-Host "已发布 $($release.html_url)"
    Write-Host ($release.assets | Where-Object name -eq $setupName).browser_download_url
}
finally {
    Pop-Location
    if ($work -and (Resolve-Path -LiteralPath $work).Path -eq (Join-Path $output $workName)) {
        Remove-Item -LiteralPath $work -Recurse -Force
    }
}
