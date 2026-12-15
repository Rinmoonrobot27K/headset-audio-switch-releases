# 为指定版本在两个仓库创建/更新 Release 并上传 exe（幂等，可重复执行）
#
# 用法：
#   $env:GITHUB_TOKEN = (Get-Content 'D:\Desktop\github token.txt' -Raw).Trim()
#   powershell -ExecutionPolicy Bypass -File release.ps1 -Tag v1.3.26 -Notes "本次更新说明"
#
# 行为：
#   - Release 已存在 → 更新标题/说明，并替换同名 exe 资产
#   - Release 不存在 → 创建（tag 不存在时 GitHub 会基于 main 自动建 tag）
#   - 私有仓库和公开仓库都处理，保证两边 latest 一致

param(
    [Parameter(Mandatory = $true)][string]$Tag,
    [string]$Notes = "",
    [string]$ExePath = "",
    [string[]]$Repos = @(
        'Rinmoonrobot27K/headset-audio-switch',
        'Rinmoonrobot27K/headset-audio-switch-releases'
    ),
    [string]$AssetName = 'HeadsetAudioSwitch.exe'
)

$ErrorActionPreference = 'Stop'

if (-not $ExePath) {
    $ExePath = 'E:\电脑工具\自写脚本\耳机音频自动切换\耳机音频自动切换.exe'
}
if (-not (Test-Path $ExePath)) {
    Write-Host ("找不到 exe：" + $ExePath) -ForegroundColor Red
    exit 1
}

$token = $env:GITHUB_TOKEN
if (-not $token) {
    Write-Host "缺少 GITHUB_TOKEN 环境变量（内容为 GitHub PAT）" -ForegroundColor Red
    exit 1
}

$headers = @{
    Authorization = 'token ' + $token
    Accept        = 'application/vnd.github+json'
    'User-Agent'  = 'headset-audio-switch-release'
}

function Invoke-GitHub([string]$Method, [string]$Uri, $Body = $null) {
    $ps = @{ Method = $Method; Uri = $Uri; Headers = $headers; TimeoutSec = 90 }
    if ($null -ne $Body) {
        $json = $Body | ConvertTo-Json -Depth 6
        $ps.Body = [System.Text.Encoding]::UTF8.GetBytes($json)
        $ps.ContentType = 'application/json; charset=utf-8'
    }
    return Invoke-RestMethod @ps
}

$exeSize = (Get-Item $ExePath).Length
Write-Host ("=== 发布 " + $Tag + "（exe " + $exeSize + " 字节）===") -ForegroundColor Cyan

$failed = 0
foreach ($repo in $Repos) {
    Write-Host ""
    Write-Host ("--- " + $repo) -ForegroundColor Yellow
    $parked = @()
    try {
        $rel = $null
        try {
            $rel = Invoke-GitHub 'GET' ("https://api.github.com/repos/$repo/releases/tags/$Tag")
        }
        catch {
            $code = 0
            try { if ($_.Exception.Response) { $code = [int]$_.Exception.Response.StatusCode } } catch { }
            if ($code -ne 404) {
                throw ("查询 Release 失败：HTTP " + $code + " " + $_.Exception.Message)
            }
            $rel = $null   # 404 = 还没有
        }

        if ($null -eq $rel) {
            $rel = Invoke-GitHub 'POST' "https://api.github.com/repos/$repo/releases" @{
                tag_name         = $Tag
                target_commitish = 'main'
                name             = $Tag
                body             = $Notes
                draft            = $false
                prerelease       = $false
            }
            Write-Host ("  已创建 Release：" + $rel.html_url)
        }
        else {
            $rel = Invoke-GitHub 'PATCH' ("https://api.github.com/repos/$repo/releases/" + $rel.id) @{
                name = $Tag
                body = $Notes
                draft = $false
                prerelease = $false
            }
            Write-Host ("  已更新 Release：" + $rel.html_url)
        }

        # 旧资产不直接删：先改名让位，等新资产上传成功再删。
        # 原来是"先删后传"，一旦上传失败（文件被占用等）两个仓库就都没 exe 了。
        $assets = Invoke-GitHub 'GET' ("https://api.github.com/repos/$repo/releases/" + $rel.id + "/assets")
        $oldAssets = @()
        foreach ($a in $assets) {
            if ($a.name -eq $AssetName) { $oldAssets += $a }
        }
        $parked = @()
        foreach ($a in $oldAssets) {
            $parkedName = 'old_' + [Guid]::NewGuid().ToString('N').Substring(0,6) + '_' + $AssetName
            try {
                Invoke-GitHub 'PATCH' ("https://api.github.com/repos/$repo/releases/assets/" + $a.id) @{ name = $parkedName } | Out-Null
                $parked += @{ id = $a.id; name = $a.name }
                Write-Host ("  旧资产已临时改名避让")
            }
            catch {
                Write-Host ("  旧资产改名失败，继续尝试上传：" + $_.Exception.Message) -ForegroundColor Yellow
            }
        }

        # 先复制到临时文件再上传：
        # 程序正在运行时，Invoke-RestMethod -InFile 会以独占方式打开源文件而失败。
        $tempExe = Join-Path $env:TEMP ('hs_upload_' + [Guid]::NewGuid().ToString('N').Substring(0,8) + '.exe')
        Copy-Item $ExePath $tempExe -Force

        $uploadBase = ([string]$rel.upload_url).Split('{')[0]
        $resp = Invoke-RestMethod -Method Post `
            -Uri ($uploadBase + '?name=' + $AssetName) `
            -Headers @{ Authorization = 'token ' + $token; 'User-Agent' = 'headset-audio-switch-release' } `
            -InFile $tempExe `
            -ContentType 'application/octet-stream' `
            -TimeoutSec 180
        foreach ($p in $parked) {
            try { Invoke-GitHub 'DELETE' ("https://api.github.com/repos/$repo/releases/assets/" + $p.id) } catch { }
        }
        Write-Host ("  已上传 " + $resp.name + " " + $resp.size + " 字节") -ForegroundColor Green
        Write-Host ("  下载：" + $resp.browser_download_url)
        Remove-Item $tempExe -Force -ErrorAction SilentlyContinue
    }
    catch {
        $failed++
        # 上传失败：把避让改名的旧资产恢复原名，别让 Release 变成没有附件
        if ($parked) {
            foreach ($p in $parked) {
                try { Invoke-GitHub 'PATCH' ("https://api.github.com/repos/$repo/releases/assets/" + $p.id) @{ name = $p.name } | Out-Null } catch { }
            }
        }
        $msg = $_.Exception.Message
        try {
            $resp = $_.Exception.Response
            if ($resp) {
                $msg = "HTTP " + [int]$resp.StatusCode + " — " + $msg
                $sr = New-Object System.IO.StreamReader($resp.GetResponseStream())
                $body = $sr.ReadToEnd()
                if ($body) { $msg = $msg + " | " + $body }
            }
        }
        catch { }
        Write-Host ("  失败：" + $msg) -ForegroundColor Red
    }
}

# 刷新 jsDelivr 缓存：它把 @main 引用缓存很久（实测发版后还返回旧版本），
# 客户端更新检查（主源就是 jsDelivr）要等缓存自然过期才看得到新版本。
# purge 接口调用后立即生效。
# 经验：GitHub raw 传播有延迟，purge 太早会回源到旧内容并重新缓存 ——
# 所以连续 purge 2 次（间隔 2 秒），第二次一定拿到已传播的新文件。
try {
    $purge = "https://purge.jsdelivr.net/gh/Rinmoonrobot27K/headset-audio-switch-releases@main/version.json"
    for ($pi = 1; $pi -le 2; $pi++) {
        $r = Invoke-RestMethod -Uri $purge -TimeoutSec 30 -Headers @{ 'User-Agent' = 'HeadsetAudioSwitch-release' }
        if ($r.status -eq 'finished') { Write-Host ("已刷新 jsDelivr 缓存（第 " + $pi + " 次）") -ForegroundColor Green }
        else { Write-Host ("jsDelivr purge 状态: " + $r.status) -ForegroundColor Yellow }
        if ($pi -lt 2) { Start-Sleep -Seconds 2 }
    }
}
catch { Write-Host ("jsDelivr purge 失败（可忽略，缓存会自然过期）: " + $_.Exception.Message) -ForegroundColor Yellow }

Write-Host ""
if ($failed -eq 0) {
    Write-Host ("全部完成：" + $Tag + " 已在 " + $Repos.Count + " 个仓库发布") -ForegroundColor Green
    exit 0
}
else {
    Write-Host ("有 " + $failed + " 个仓库失败") -ForegroundColor Red
    exit 1
}
