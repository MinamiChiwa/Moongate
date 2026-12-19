<#
  宿主冒烟检查：用构建输出在临时工具根里实际启动后端，核对数据根初始化、本机发现文件、命名管道握手与 HTTP 接口。
  Windows 与 macOS 共用；不接触游戏，不需要任何外部组件。
  1. 模拟模式启动，示例前端经握手取得令牌并跑完一次回放操作；
  2. 非模拟模式在全新工具根里初始化并启动（走工具根接管与旧位置迁入的判断）；
  3. 同一工具根再次启动，确认已初始化的数据根能重新打开。
#>
param(
    [ValidateSet('Debug', 'Release')]
    [string]$Configuration = 'Release'
)
$ErrorActionPreference = 'Stop'
$repositoryRoot = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '../..'))
$flavor = $Configuration.ToLowerInvariant()
$hostDll = Join-Path $repositoryRoot "artifacts/build/bin/MabiTool.Host/$flavor/MabiTool.Host.dll"
$exampleDll = Join-Path $repositoryRoot "artifacts/build/bin/MabiTool.FrontendExamples/$flavor/MabiTool.FrontendExamples.dll"
foreach ($required in $hostDll, $exampleDll) {
    if (-not (Test-Path -LiteralPath $required)) { throw "缺少构建产物 $required；请先运行 backend.ps1 -Action Build -Configuration $Configuration" }
}
$temporaryParent = Join-Path $repositoryRoot 'artifacts/tmp'
[void][IO.Directory]::CreateDirectory($temporaryParent)
foreach ($name in 'MABITOOL_API_TOKEN', 'MABITOOL_RUNTIME_DIRECTORY', 'MABITOOL_BOOTSTRAP_DIRECTORY', 'MABITOOL_DATA_ROOT', 'MABITOOL_UPDATE_CONFIGURATION') {
    Remove-Item -LiteralPath "Env:$name" -ErrorAction SilentlyContinue
}
$env:MABITOOL_API_PORT = '0'
Remove-Item -LiteralPath 'Env:MABITOOL_ALLOWED_ORIGINS' -ErrorAction SilentlyContinue

function Start-SmokeHost([string]$ToolRoot, [string[]]$Extra) {
    $log = Join-Path $ToolRoot 'host'
    $arguments = @($hostDll) + $Extra + @('--portable-root', $ToolRoot)
    $process = Start-Process -FilePath 'dotnet' -ArgumentList $arguments -PassThru -NoNewWindow `
        -RedirectStandardOutput "$log.out.log" -RedirectStandardError "$log.err.log"
    $discovery = Join-Path $ToolRoot 'runtime/instance.json'
    $deadline = [DateTime]::UtcNow.AddSeconds(90)
    while ([DateTime]::UtcNow -lt $deadline) {
        if ($process.HasExited) {
            throw "宿主提前退出（退出码 $($process.ExitCode)）：`n$(Get-Content -LiteralPath "$log.err.log" -Raw)`n$(Get-Content -LiteralPath "$log.out.log" -Raw)"
        }
        if (Test-Path -LiteralPath $discovery) {
            try {
                $info = Get-Content -LiteralPath $discovery -Raw | ConvertFrom-Json
                if ($info.processId -eq $process.Id) { return [pscustomobject]@{ Process = $process; Discovery = $discovery; Info = $info } }
            } catch { }
        }
        Start-Sleep -Milliseconds 100
    }
    Stop-Process -Id $process.Id -Force -ErrorAction SilentlyContinue
    throw "宿主 90 秒内没有发布本机发现文件：`n$(Get-Content -LiteralPath "$log.err.log" -Raw)"
}

function Stop-SmokeHost($Running) {
    if (-not $Running.Process.HasExited) { Stop-Process -Id $Running.Process.Id -Force }
    $Running.Process.WaitForExit(15000) | Out-Null
}

$temporary = Join-Path $temporaryParent ('host-smoke-' + [Guid]::NewGuid().ToString('N'))
try {
    # 1. 模拟模式：握手、令牌、HTTP 与事件流、数据库写入。
    $mockRoot = Join-Path $temporary 'mock'
    [void][IO.Directory]::CreateDirectory($mockRoot)
    $running = Start-SmokeHost $mockRoot @('--mock', '--initialize-data')
    try {
        $output = & dotnet $exampleDll $running.Discovery normal
        if ($LASTEXITCODE -ne 0) { throw "示例前端失败（退出码 $LASTEXITCODE）：$output" }
        $operation = ($output | Select-Object -Last 1) | ConvertFrom-Json
        if ($operation.state -ne 'succeeded') { throw "回放操作没有成功：$($output | Select-Object -Last 1)" }
    } finally { Stop-SmokeHost $running }
    Write-Host "模拟模式：握手与回放操作通过（$($running.Info.apiBaseUri)）"

    # 2. 非模拟模式：全新工具根初始化并启动。
    $liveRoot = Join-Path $temporary 'live'
    [void][IO.Directory]::CreateDirectory($liveRoot)
    $running = Start-SmokeHost $liveRoot @('--initialize-data')
    Stop-SmokeHost $running
    foreach ($expected in 'bootstrap/data-root.json', 'data/.mabitool-data-root.json', 'data/store/main.sqlite') {
        if (-not (Test-Path -LiteralPath (Join-Path $liveRoot $expected))) { throw "初始化后缺少 $expected" }
    }
    Write-Host '非模拟模式：数据根初始化并启动通过'

    # 3. 已初始化的数据根重新打开。
    $running = Start-SmokeHost $liveRoot @()
    Stop-SmokeHost $running
    Write-Host '非模拟模式：已有数据根重新打开通过'
} finally {
    if (Test-Path -LiteralPath $temporary) { Remove-Item -LiteralPath $temporary -Recurse -Force -ErrorAction SilentlyContinue }
}
