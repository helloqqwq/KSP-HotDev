#Requires -Version 5.1
[CmdletBinding()]
param(
    [Parameter(Position = 0)]
    [string]$Command = 'help',

    [Parameter(Position = 1, ValueFromRemainingArguments = $true)]
    [string[]]$Rest = @()
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

$Root = $PSScriptRoot
$LocalPropsPath = Join-Path $Root 'ksp-hot-dev.local.props'
$DirectoryPropsPath = Join-Path $Root 'Directory.Build.props'
$LoaderProject = Join-Path $Root 'src\KspHotDev.Loader\KspHotDev.Loader.csproj'
$PayloadProject = Join-Path $Root 'src\KspHotDev.SamplePayload\KspHotDev.SamplePayload.csproj'
$LoaderArtifactDir = Join-Path $Root 'artifacts\loader'
$PayloadArtifactDir = Join-Path $Root 'artifacts\payload'
$HotDir = Join-Path $Root 'hot'
$HotDll = Join-Path $HotDir 'KspHotDev.SamplePayload.dll'
$HotPdb = Join-Path $HotDir 'KspHotDev.SamplePayload.pdb'
$BuildCounterPath = Join-Path $Root 'build-counter.txt'
$DefaultPort = 31080

function Get-KspDir {
    if (-not (Test-Path -LiteralPath $LocalPropsPath)) {
        throw "缺少 $LocalPropsPath，先运行 ksphot install 或手动填写游戏路径。"
    }

    [xml]$doc = Get-Content -LiteralPath $LocalPropsPath -Raw
    $node = $doc.SelectSingleNode('/Project/PropertyGroup/KspDir')
    if ($null -eq $node -or [string]::IsNullOrWhiteSpace($node.InnerText)) {
        throw "无法从 $LocalPropsPath 读取 KspDir。"
    }

    $dir = $node.InnerText.Trim()
    if (-not (Test-Path -LiteralPath (Join-Path $dir 'KSP_x64.exe'))) {
        throw "KspDir 无效，找不到 KSP_x64.exe: $dir"
    }
    return $dir
}

function Get-HotPort {
    param([string]$KspDir)
    $configPath = Join-Path $KspDir 'GameData\KspHotDev\hotdev.cfg'
    if (Test-Path -LiteralPath $configPath) {
        foreach ($line in Get-Content -LiteralPath $configPath) {
            if ($line -match '^\s*port\s*=\s*(\d+)\s*$') {
                $parsed = [int]$Matches[1]
                if ($parsed -gt 0 -and $parsed -le 65535) {
                    return $parsed
                }
            }
        }
    }
    return $DefaultPort
}

function Invoke-BuildProject {
    param([string]$Project, [string]$Label, [string]$BuildVersion = '', [int]$BuildNumber = 0)
    Write-Host ">> 编译 $Label" -ForegroundColor Cyan
    if ($BuildVersion.Length -gt 0) {
        & dotnet build $Project -c Release --nologo -v:minimal "/p:HotBuildVersion=$BuildVersion" "/p:HotBuildNumber=$BuildNumber"
    }
    else {
        & dotnet build $Project -c Release --nologo -v:minimal
    }
    if ($LASTEXITCODE -ne 0) {
        throw "$Label 编译失败，旧热载荷保持运行。"
    }
}

function Get-NextHotBuildNumber {
    $next = 1
    if (Test-Path -LiteralPath $BuildCounterPath) {
        try {
            $current = [int](Get-Content -LiteralPath $BuildCounterPath -Raw).Trim()
            if ($current -ge 65534) {
                $next = 1
            }
            else {
                $next = $current + 1
            }
        }
        catch {
            $next = 1
        }
    }
    Set-Content -LiteralPath $BuildCounterPath -Value $next -Encoding ascii
    return $next
}

function Build-Loader {
    Invoke-BuildProject -Project $LoaderProject -Label 'KspHotDev.Loader'
}

function Copy-Atomic {
    param([string]$Source, [string]$Destination)
    $temp = "$Destination.tmp"
    Copy-Item -LiteralPath $Source -Destination $temp -Force
    Move-Item -LiteralPath $temp -Destination $Destination -Force
}

function Build-Payload {
    if (-not (Test-Path -LiteralPath (Join-Path $LoaderArtifactDir 'KspHotDev.Loader.dll'))) {
        Build-Loader
    }

    $buildNumber = Get-NextHotBuildNumber
    $buildVersion = "1.0.$buildNumber.0"
    Invoke-BuildProject -Project $PayloadProject -Label 'KspHotDev.SamplePayload' -BuildVersion $buildVersion -BuildNumber $buildNumber

    New-Item -ItemType Directory -Force -Path $HotDir | Out-Null
    $srcDll = Join-Path $PayloadArtifactDir ("KspHotDev.SamplePayload.g{0}.dll" -f $buildNumber)
    $srcPdb = Join-Path $PayloadArtifactDir ("KspHotDev.SamplePayload.g{0}.pdb" -f $buildNumber)
    if (-not (Test-Path -LiteralPath $srcDll)) {
        throw "找不到编译产物: $srcDll"
    }

    if (Test-Path -LiteralPath $srcPdb) {
        Copy-Atomic -Source $srcPdb -Destination $HotPdb
    }
    Copy-Atomic -Source $srcDll -Destination $HotDll
    Write-Host ">> 已更新: $HotDll" -ForegroundColor Green
    Write-Host ">> KSP 内的加载器会自动热重载；可用 ksphot status 确认 Generation。"
}

function Invoke-Install {
    $kspDir = Get-KspDir
    Build-Loader
    Build-Payload

    $moduleDir = Join-Path $kspDir 'GameData\KspHotDev'
    $pluginsDir = Join-Path $moduleDir 'Plugins'
    New-Item -ItemType Directory -Force -Path $pluginsDir | Out-Null

    $loaderSrc = Join-Path $LoaderArtifactDir 'KspHotDev.Loader.dll'
    $loaderDst = Join-Path $pluginsDir 'KspHotDev.Loader.dll'
    try {
        Copy-Item -LiteralPath $loaderSrc -Destination $loaderDst -Force
    }
    catch {
        throw "写入 $loaderDst 失败。KSP 若正在运行，请先退出游戏再安装加载器（只有更新加载器本身需要重启）。原因: $($_.Exception.Message)"
    }

    $configPath = Join-Path $moduleDir 'hotdev.cfg'
    $configLines = @(
        '# KSP Hot Dev bootstrap configuration'
        "port=$DefaultPort"
        "payload=$HotDll"
        'autoReload=true'
        'showOverlay=true'
    )
    Set-Content -LiteralPath $configPath -Value $configLines -Encoding utf8
    Write-Host ">> 已安装加载器: $loaderDst" -ForegroundColor Green
    Write-Host ">> 已写入配置: $configPath"
    Write-Host ">> 启动 KSP 一次；之后只改 Payload 源码，运行 ksphot build 或 ksphot watch 即可。"
}

function Send-HotCommand {
    param([string]$Text, [int]$Port, [int]$TimeoutMs = 65000)

    $client = [System.Net.Sockets.TcpClient]::new()
    try {
        $client.Connect('127.0.0.1', $Port)
        $client.ReceiveTimeout = $TimeoutMs
        $client.SendTimeout = 5000
        $stream = $client.GetStream()
        $encoding = [System.Text.UTF8Encoding]::new($false)
        $writer = [System.IO.StreamWriter]::new($stream, $encoding, 4096, $true)
        $reader = [System.IO.StreamReader]::new($stream, $encoding, $false, 4096, $true)
        try {
            $writer.NewLine = "`n"
            $writer.AutoFlush = $true
            $writer.WriteLine($Text)
            $response = $reader.ReadLine()
            if ($null -eq $response) {
                throw '连接被关闭，未收到响应。'
            }
            return $response
        }
        finally {
            $writer.Dispose()
            $reader.Dispose()
        }
    }
    finally {
        $client.Dispose()
    }
}

function Invoke-HotCommand {
    param([string]$Text)
    $kspDir = Get-KspDir
    $port = Get-HotPort -KspDir $kspDir
    try {
        $response = Send-HotCommand -Text $Text -Port $port
        Write-Host $response
        if ($response.StartsWith('ERR')) {
            exit 1
        }
    }
    catch {
        Write-Host "没有连上热加载器 (127.0.0.1:$port)。" -ForegroundColor Red
        Write-Host "确认 KSP 正在运行、已运行过 ksphot install，并查看 KSP.log 中的 [KspHotDev] 行。" -ForegroundColor Yellow
        Write-Host $_.Exception.Message -ForegroundColor DarkGray
        exit 1
    }
}

function Get-PayloadSourceSignature {
    $paths = @()
    $payloadDir = Join-Path $Root 'src\KspHotDev.SamplePayload'
    $files = Get-ChildItem -LiteralPath $payloadDir -Recurse -File |
        Where-Object { $_.FullName -notmatch '\\(obj|bin)\\' }
    $paths += $files

    foreach ($extra in @($PayloadProject, $LocalPropsPath, $DirectoryPropsPath)) {
        if (Test-Path -LiteralPath $extra) {
            $paths += Get-Item -LiteralPath $extra
        }
    }

    $parts = $paths |
        Sort-Object FullName |
        ForEach-Object { '{0}:{1}:{2}' -f $_.FullName, $_.LastWriteTimeUtc.Ticks, $_.Length }
    return ($parts -join "`n")
}

function Invoke-Watch {
    $kspDir = Get-KspDir
    $port = Get-HotPort -KspDir $kspDir
    Build-Payload
    $last = Get-PayloadSourceSignature

    Write-Host ">> 监听 Payload 源码中。修改并保存后会自动编译、替换 DLL。Ctrl+C 结束。" -ForegroundColor Cyan
    Write-Host ">> 热加载器端口: $port；若自动重载关闭，可运行 ksphot autoreload on。"

    while ($true) {
        Start-Sleep -Milliseconds 300
        $now = Get-PayloadSourceSignature
        if ($now -eq $last) {
            continue
        }

        Start-Sleep -Milliseconds 250
        $last = Get-PayloadSourceSignature
        Write-Host ">> 检测到变更: $(Get-Date -Format 'HH:mm:ss')" -ForegroundColor Cyan
        try {
            Build-Payload
        }
        catch {
            Write-Host ">> 编译失败，旧版本继续运行: $($_.Exception.Message)" -ForegroundColor Red
        }
    }
}

function Show-Help {
    @'
KSP Hot Dev

用法:
  ksphot install                 编译并安装稳定加载器，写入热载荷配置
  ksphot build                   只编译 Payload 并复制到 hot/（游戏内自动热重载）
  ksphot watch                   监听 Payload 源码，保存即编译、编译成功后自动热重载
  ksphot ping                    测试游戏内控制端口
  ksphot status                  查看生成号、当前载荷、错误和可用命令
  ksphot probe                   测试 Harmony 补丁重载（预期: OK base|patched）
  ksphot reload [dll路径]        立即重载当前载荷（或指定 DLL）
  ksphot unload                  卸载当前载荷，移除 Harmony 补丁
  ksphot cmd <name> [args...]    调用 Payload 注册的命令
  ksphot overlay [on|off]        显示/隐藏游戏内状态窗口
  ksphot autoreload [on|off]     开关文件变化自动重载
  ksphot help                    显示本帮助

示例:
  ksphot cmd terrain.status
  ksphot cmd terrain.impact 25 30 0.25
  ksphot reload

说明:
  - 只替换 Payload 程序集；加载器本身更新后需要重启 KSP 一次。
  - 游戏内窗口可用 Ctrl+Shift+H 切换。
'@ | Write-Host
}

try {
    switch ($Command.ToLowerInvariant()) {
        'install' {
            Invoke-Install
        }
        'build' {
            Build-Payload
        }
        'watch' {
            Invoke-Watch
        }
        'ping' {
            Invoke-HotCommand -Text 'PING'
        }
        'status' {
            Invoke-HotCommand -Text 'STATUS'
        }
        'probe' {
            Invoke-HotCommand -Text 'PROBE'
        }
        'reload' {
            $target = ($Rest -join ' ').Trim()
            if ($target.Length -gt 0) {
                Invoke-HotCommand -Text ('RELOAD ' + $target)
            }
            else {
                Invoke-HotCommand -Text 'RELOAD'
            }
        }
        'unload' {
            Invoke-HotCommand -Text 'UNLOAD'
        }
        'cmd' {
            if ($Rest.Count -eq 0) {
                throw '用法: ksphot cmd <name> [args...]'
            }
            Invoke-HotCommand -Text ('CMD ' + ($Rest -join ' '))
        }
        'overlay' {
            $value = ($Rest -join ' ').Trim()
            if ($value.Length -gt 0) {
                Invoke-HotCommand -Text ('OVERLAY ' + $value)
            }
            else {
                Invoke-HotCommand -Text 'OVERLAY'
            }
        }
        'autoreload' {
            $value = ($Rest -join ' ').Trim()
            if ($value.Length -gt 0) {
                Invoke-HotCommand -Text ('AUTORELOAD ' + $value)
            }
            else {
                Invoke-HotCommand -Text 'AUTORELOAD'
            }
        }
        'help' {
            Show-Help
        }
        default {
            throw "未知命令: $Command。运行 ksphot help 查看用法。"
        }
    }
}
catch {
    Write-Host "错误: $($_.Exception.Message)" -ForegroundColor Red
    exit 1
}
