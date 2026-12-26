# 启动单机营地演示配套网关，使用本机回环地址。
[CmdletBinding()]
param()

$ErrorActionPreference = 'Stop'
# Camp demo is single-player. Never inherit the LAN listener from another workflow.
$env:ASPNETCORE_URLS = 'http://127.0.0.1:5080'
# 检查当前进程是否具有在线生成所需的配置。
if ([string]::IsNullOrWhiteSpace($env:DeepSeek__ApiKey)) {
    Write-Warning 'DeepSeek Key is not configured. The game will use local camp quests.'
}
Write-Host 'Camp Gateway: http://127.0.0.1:5080/health. Press Ctrl+C to stop.'
$packagedGateway = Join-Path $PSScriptRoot 'Gateway\Haven.Gateway.dll'
# 发布目录优先运行随包网关，源码目录则通过工程启动。
if (Test-Path -LiteralPath $packagedGateway) {
    Push-Location (Split-Path -Parent $packagedGateway)
    try { dotnet $packagedGateway --PatchStorage:Root (Join-Path $PSScriptRoot 'patches') }
    finally { Pop-Location }
} else {
    $questRepository = Split-Path -Parent $PSScriptRoot
    dotnet run --project (Join-Path $questRepository 'Server\Haven.Gateway\Haven.Gateway.csproj') --no-launch-profile
}
# 将网关进程的非正常退出反馈给调用者。
if ($LASTEXITCODE -ne 0) { throw "Gateway exited with code $LASTEXITCODE" }
