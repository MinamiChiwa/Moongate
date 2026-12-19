param(
    [ValidateSet('Build', 'Test', 'Verify')]
    [string]$Action = 'Build',
    [ValidateSet('Debug', 'Release')]
    [string]$Configuration = 'Release',
    # 只用于在 Windows 上预演非 Windows 的项目范围；其他系统上始终按该范围构建。
    [switch]$PortableProjectsOnly
)
$ErrorActionPreference = 'Stop'
if ($Action -ne 'Build') {
    throw '全量 Test/Verify 入口已停用。按改动选择具体测试项目与最小用例，用 dotnet test --filter 运行。'
}
# 这些项目依赖 Windows 自带的 .NET Framework 或 Windows 窗体，只能在 Windows 上构建。
$windowsOnlyProjects = @(
    'src/PortableLauncher/MabiTool.PortableLauncher.csproj',
    'tests/EndToEnd/ObservationDebugTool/MabiTool.ObservationDebugTool.csproj',
    'tests/EndToEnd/MabiTool.ObservationDebugTool.Tests/MabiTool.ObservationDebugTool.Tests.csproj'
)
$repositoryRoot = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '../..'))
Push-Location $repositoryRoot
try {
    $target = 'MabiTool.slnx'
    if ($PortableProjectsOnly -or -not [OperatingSystem]::IsWindows()) {
        # 解决方案文件不能按系统取舍项目，这里生成一份只含可移植项目的筛选文件。
        $solution = [xml](Get-Content -LiteralPath (Join-Path $repositoryRoot 'MabiTool.slnx') -Raw -Encoding utf8)
        $all = @($solution.SelectNodes('//Project') | ForEach-Object { $_.GetAttribute('Path') })
        $missing = @($windowsOnlyProjects | Where-Object { $_ -notin $all })
        if ($missing.Count -gt 0) { throw "仅限 Windows 的项目清单与解决方案不一致：$($missing -join '、')" }
        $portable = @($all | Where-Object { $_ -notin $windowsOnlyProjects })
        $filterDirectory = Join-Path $repositoryRoot 'artifacts/build'
        [void][IO.Directory]::CreateDirectory($filterDirectory)
        $target = Join-Path $filterDirectory 'MabiTool.portable.slnf'
        $filter = [ordered]@{ solution = [ordered]@{ path = '../../MabiTool.slnx'; projects = $portable } }
        [IO.File]::WriteAllText($target, ($filter | ConvertTo-Json -Depth 4), [Text.UTF8Encoding]::new($false))
    }
    dotnet restore $target --locked-mode --disable-parallel -maxcpucount:1 -nodeReuse:false
    if ($LASTEXITCODE -ne 0) { throw '.NET 依赖还原失败' }
    dotnet build $target --configuration $Configuration --no-restore -maxcpucount:1 -nodeReuse:false
    if ($LASTEXITCODE -ne 0) { throw '.NET 构建失败' }
} finally { Pop-Location }
