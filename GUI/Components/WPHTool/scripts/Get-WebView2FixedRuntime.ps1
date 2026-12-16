<#
.SYNOPSIS
    下载微软官方 WebView2 固定版运行时（Fixed Version Runtime）并解压到项目的 WebView2Runtime 目录。

.DESCRIPTION
    用于在有网络的构建机上准备"随包分发"的 WebView2 运行时产物，供无网现场设备使用。
    脚本只使用微软官方渠道（developer.microsoft.com 下载页 → msedge.sf.dl.delivery.mp.microsoft.com CAB），
    不引入任何第三方 NuGet 包或第三方二进制。

    执行流程：
      1. 从官方下载页解析可用的固定版运行时 CAB 直链（版本 + 架构），按 -Version 筛选或取最新；
         也可用 -DownloadUrl（显式直链）或 -CabPath（本地已有 CAB）跳过解析与下载；
      2. 下载 CAB 到系统临时目录并校验文件大小；
      3. 用系统自带 expand.exe 解压到目标目录（默认 <项目>\WebView2Runtime）；
      4. 校验解压结果：msedgewebview2.exe 是否存在、文件数量、实际版本与期望版本是否一致；
      5. 输出摘要与后续构建提示。

.PARAMETER Version
    指定固定版运行时版本号，例如 158.0.4370.61。留空表示取官方页面上的最新版本。

.PARAMETER Architecture
    运行时架构，默认 x64。可选 x64 / x86 / arm64。

.PARAMETER Destination
    解压目标目录，默认 <脚本所在目录的上级>\WebView2Runtime。
    该目录必须最终包含 msedgewebview2.exe，csproj 才会在构建时把它复制到插件输出目录。

.PARAMETER DownloadUrl
    显式指定 CAB 下载直链，用于官方页面结构变化时的手工兜底。

.PARAMETER CabPath
    使用本机已有的 CAB 文件（内网离线准备场景），跳过解析与下载。

.PARAMETER Force
    目标目录已存在运行时内容时，先清空再重新解压。

.PARAMETER SkipVerify
    跳过解压后的版本一致性校验（仅保留"msedgewebview2.exe 是否存在"的必要校验）。

.EXAMPLE
    powershell -ExecutionPolicy Bypass -File .\scripts\Get-WebView2FixedRuntime.ps1

.EXAMPLE
    .\scripts\Get-WebView2FixedRuntime.ps1 -Version 158.0.4370.61 -Force

.EXAMPLE
    .\scripts\Get-WebView2FixedRuntime.ps1 -CabPath D:\installers\Microsoft.WebView2.FixedVersionRuntime.158.0.4370.61.x64.cab
#>
[CmdletBinding()]
param(
    [string]$Version = '',
    [ValidateSet('x64', 'x86', 'arm64')]
    [string]$Architecture = 'x64',
    [string]$Destination = '',
    [string]$DownloadUrl = '',
    [string]$CabPath = '',
    [string]$PageUrl = 'https://developer.microsoft.com/en-us/microsoft-edge/webview2/',
    [switch]$Force,
    [switch]$SkipVerify
)

$ErrorActionPreference = 'Stop'

$RuntimeFolderName = 'WebView2Runtime'
$BrowserExecutableName = 'msedgewebview2.exe'
$MinimumCabSizeMB = 50

function Write-Step {
    param([string]$Message)
    Write-Host "[WebView2] $Message" -ForegroundColor Cyan
}

function Write-Ok {
    param([string]$Message)
    Write-Host "[WebView2] $Message" -ForegroundColor Green
}

function Write-Notice {
    param([string]$Message)
    Write-Host "[WebView2] $Message" -ForegroundColor Yellow
}

function Resolve-DefaultDestination {
    $scriptDirectory = $PSScriptRoot
    if ([string]::IsNullOrWhiteSpace($scriptDirectory)) {
        $scriptDirectory = (Get-Location).Path
    }

    $projectDirectory = Split-Path -Parent $scriptDirectory
    if ([string]::IsNullOrWhiteSpace($projectDirectory)) {
        $projectDirectory = (Get-Location).Path
    }

    return (Join-Path $projectDirectory $RuntimeFolderName)
}

function Get-FixedRuntimeCandidates {
    param([string]$Page)

    Write-Step "读取 WebView2 官方下载页：$Page"
    $response = Invoke-WebRequest -Uri $Page -UseBasicParsing -TimeoutSec 60 -Headers @{ 'User-Agent' = 'Mozilla/5.0 (Windows NT 10.0; Win64; x64)' }

    # 页面内嵌数据里的 URL 以 \u002F 转义斜杠，文件名中带有版本号与架构，可直接提取。
    $pattern = '(?<url>https:(?:\\u002F|/)+[^"''<>\s]*?Microsoft\.WebView2\.FixedVersionRuntime\.(?<version>\d+\.\d+\.\d+\.\d+)\.(?<arch>x64|x86|arm64)\.cab)'
    $found = [regex]::Matches($response.Content, $pattern)

    $candidates = @()
    foreach ($match in $found) {
        $candidates += [pscustomobject]@{
            Version      = $match.Groups['version'].Value
            Architecture = $match.Groups['arch'].Value
            Url          = ($match.Groups['url'].Value -replace '\\u002F', '/')
        }
    }

    return $candidates
}

function Select-Candidate {
    param(
        [object[]]$Candidates,
        [string]$WantedVersion,
        [string]$WantedArchitecture
    )

    $pool = @($Candidates | Where-Object { $_.Architecture -eq $WantedArchitecture })
    if ($pool.Count -eq 0) {
        throw "官方页面未提供 $WantedArchitecture 架构的固定版运行时。"
    }

    if (-not [string]::IsNullOrWhiteSpace($WantedVersion)) {
        $matched = @($pool | Where-Object { $_.Version -eq $WantedVersion })
        if ($matched.Count -eq 0) {
            $available = ($pool | Sort-Object { [version]$_.Version } -Descending | Select-Object -ExpandProperty Version) -join ', '
            throw "官方页面未找到版本 $WantedVersion（$WantedArchitecture）。当前可选版本：$available"
        }

        return $matched[0]
    }

    return ($pool | Sort-Object { [version]$_.Version } -Descending | Select-Object -First 1)
}

function Invoke-CabDownload {
    param(
        [string]$Url,
        [string]$TargetFile
    )

    Write-Step "开始下载 CAB：$Url"
    $client = New-Object System.Net.WebClient
    try {
        $client.Headers.Add('User-Agent', 'Mozilla/5.0 (Windows NT 10.0; Win64; x64)')
        $client.DownloadFile($Url, $TargetFile)
    }
    finally {
        $client.Dispose()
    }

    if (-not (Test-Path -LiteralPath $TargetFile)) {
        throw "下载失败，未生成文件：$TargetFile"
    }

    $sizeMB = [math]::Round((Get-Item -LiteralPath $TargetFile).Length / 1MB, 1)
    if ($sizeMB -lt $MinimumCabSizeMB) {
        throw "下载的 CAB 仅 $sizeMB MB，明显小于正常值（应大于 $MinimumCabSizeMB MB），请检查网络代理或下载链接。"
    }

    Write-Ok "下载完成：$sizeMB MB"
}

function Expand-FixedRuntimeCab {
    param(
        [string]$CabFile,
        [string]$TargetDirectory
    )

    $expand = Join-Path $env:WINDIR 'System32\expand.exe'
    if (-not (Test-Path -LiteralPath $expand)) {
        throw "未找到系统自带的 expand.exe：$expand"
    }

    if (-not (Test-Path -LiteralPath $TargetDirectory)) {
        New-Item -ItemType Directory -Path $TargetDirectory -Force | Out-Null
    }

    Write-Step "解压到：$TargetDirectory"
    $output = & $expand $CabFile '-F:*' $TargetDirectory 2>&1
    if ($LASTEXITCODE -ne 0) {
        throw ("expand.exe 解压失败，退出码 {0}。输出：{1}" -f $LASTEXITCODE, ($output -join ' | '))
    }
}

function Test-FixedRuntimeLayout {
    param(
        [string]$TargetDirectory,
        [string]$ExpectedVersion,
        [switch]$DoNotVerifyVersion
    )

    $exeItem = Get-ChildItem -LiteralPath $TargetDirectory -Recurse -File -Filter $BrowserExecutableName -ErrorAction SilentlyContinue | Select-Object -First 1
    if (-not $exeItem) {
        throw "解压完成但未在目标目录中找到 $BrowserExecutableName，请确认 CAB 完整：$TargetDirectory"
    }

    # CAB 内部若带一层子目录（版本号 / 架构），把内容上移一层，保证 BrowserExecutableFolder 指向根目录。
    if (-not [string]::Equals($exeItem.DirectoryName, (Get-Item -LiteralPath $TargetDirectory).FullName, 'OrdinalIgnoreCase')) {
        Write-Step "检测到 CAB 内含子目录 $($exeItem.DirectoryName)，正在整理为根目录结构。"
        Get-ChildItem -LiteralPath $exeItem.DirectoryName -Force | Move-Item -Destination $TargetDirectory -Force
    }

    $files = @(Get-ChildItem -LiteralPath $TargetDirectory -Recurse -File)
    $totalMB = [math]::Round((($files | Measure-Object -Property Length -Sum).Sum) / 1MB, 1)
    $actualVersion = ''

    $exePath = Join-Path $TargetDirectory $BrowserExecutableName
    $versionText = (Get-Item -LiteralPath $exePath).VersionInfo.ProductVersion
    $versionMatch = [regex]::Match([string]$versionText, '\d+\.\d+\.\d+\.\d+')
    if ($versionMatch.Success) {
        $actualVersion = $versionMatch.Value
    }

    if ([string]::IsNullOrWhiteSpace($actualVersion)) {
        $manifest = Get-ChildItem -LiteralPath $TargetDirectory -File -Filter '*.manifest' -ErrorAction SilentlyContinue | Select-Object -First 1
        if ($manifest) {
            $actualVersion = $manifest.BaseName
        }
    }

    Write-Ok "解压结果：$($files.Count) 个文件，共 $totalMB MB，运行时版本 $actualVersion"

    if ($DoNotVerifyVersion -or [string]::IsNullOrWhiteSpace($ExpectedVersion)) {
        return
    }

    if (-not [string]::IsNullOrWhiteSpace($actualVersion) -and -not $actualVersion.StartsWith($ExpectedVersion)) {
        Write-Notice "期望版本 $ExpectedVersion 与实际解压版本 $actualVersion 不一致，请确认 CAB 与目标目录内容。"
    }
}

# ---------------------------------------------------------------- 主流程

$Destination = if ([string]::IsNullOrWhiteSpace($Destination)) { Resolve-DefaultDestination } else { $Destination }
$Destination = [System.IO.Path]::GetFullPath($Destination)

Write-Step "目标目录：$Destination"

if ([string]::IsNullOrWhiteSpace($CabPath) -and [string]::IsNullOrWhiteSpace($DownloadUrl)) {
    $candidates = @(Get-FixedRuntimeCandidates -Page $PageUrl)
    if ($candidates.Count -eq 0) {
        throw "未能从官方下载页解析出固定版运行时链接。请用 -DownloadUrl 指定 CAB 直链，或用 -CabPath 指定本地 CAB。"
    }

    Write-Step "官方页面解析到 $($candidates.Count) 个 CAB 链接。"
    $selected = Select-Candidate -Candidates $candidates -WantedVersion $Version -WantedArchitecture $Architecture
    $DownloadUrl = $selected.Url
    $Version = $selected.Version
    Write-Step "选中版本：$($selected.Version)（$($selected.Architecture)）"
}

$existingExe = Join-Path $Destination $BrowserExecutableName
if ((Test-Path -LiteralPath $existingExe) -and -not $Force) {
    $hintVersion = [regex]::Match([string](Get-Item -LiteralPath $existingExe).VersionInfo.ProductVersion, '\d+\.\d+\.\d+\.\d+')
    $hint = if ($hintVersion.Success) { $hintVersion.Value } else { '未知版本' }
    Write-Ok "目标目录已存在 WebView2 固定版运行时（$hint），无需重复准备。如需重装请加 -Force。"
    exit 0
}

if ((Test-Path -LiteralPath $Destination) -and $Force) {
    $entries = @(Get-ChildItem -LiteralPath $Destination -Force)
    if ($entries.Count -gt 0) {
        if (-not (Test-Path -LiteralPath $existingExe)) {
            throw "目标目录非空且不是 WebView2 运行时目录，已中止以免误删：$Destination"
        }

        Write-Notice "清理已有运行时内容：$Destination"
        Remove-Item -Path (Join-Path $Destination '*') -Recurse -Force
    }
}

$temporaryDirectory = Join-Path ([System.IO.Path]::GetTempPath()) ('WebView2Fixed_' + [guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $temporaryDirectory -Force | Out-Null

try {
    if (-not [string]::IsNullOrWhiteSpace($CabPath)) {
        $cabFile = (Get-Item -LiteralPath $CabPath).FullName
        Write-Step "使用本地 CAB：$cabFile"
    }
    else {
        $cabName = Split-Path -Leaf $DownloadUrl
        if ([string]::IsNullOrWhiteSpace($cabName) -or $cabName -notlike '*.cab') {
            $cabName = 'Microsoft.WebView2.FixedVersionRuntime.cab'
        }

        $cabFile = Join-Path $temporaryDirectory $cabName
        Invoke-CabDownload -Url $DownloadUrl -TargetFile $cabFile
    }

    Expand-FixedRuntimeCab -CabFile $cabFile -TargetDirectory $Destination
    Test-FixedRuntimeLayout -TargetDirectory $Destination -ExpectedVersion $Version -DoNotVerifyVersion:$SkipVerify

    Write-Ok '================================================================'
    Write-Ok "WebView2 固定版运行时已就绪：$Destination"
    if (-not [string]::IsNullOrWhiteSpace($Version)) {
        Write-Ok "版本：$Version（$Architecture）"
    }
    Write-Ok '下一步：'
    Write-Ok '  1) dotnet build C:\TestApp\GUI\Components\WPHTool\WPHTool.csproj'
    Write-Ok '    构建时会把该目录复制到插件输出目录的 WebView2Runtime 子目录。'
    Write-Ok '  2) 交付到现场时保持 插件目录\WebView2Runtime\msedgewebview2.exe 结构不变。'
    Write-Ok '  3) 如需临时切换运行时，可设置环境变量 PMI_WEBVIEW2_RUNTIME 指向该目录。'
    Write-Ok '================================================================'
}
finally {
    if (Test-Path -LiteralPath $temporaryDirectory) {
        $removed = $false
        for ($attempt = 1; $attempt -le 3; $attempt++) {
            Remove-Item -LiteralPath $temporaryDirectory -Recurse -Force -ErrorAction SilentlyContinue
            if (-not (Test-Path -LiteralPath $temporaryDirectory)) {
                $removed = $true
                break
            }

            Start-Sleep -Seconds 1
        }

        if (-not $removed) {
            Write-Notice "临时目录未能自动清理（可能被杀毒软件或 expand.exe 占用），请手工删除：$temporaryDirectory"
        }
    }
}
