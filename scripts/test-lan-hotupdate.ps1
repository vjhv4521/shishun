# 由客户端侧核对网关连通性、托管状态和当前应用版本的资源指针。
[CmdletBinding()]
param(
    [Parameter(Mandatory)]
    [ValidatePattern('^[0-9A-Za-z.-]+$')]
    [string]$ServerAddress,
    [ValidateRange(1, 65535)]
    [int]$Port = 5080,
    [ValidatePattern('^[0-9A-Za-z][0-9A-Za-z._-]*$')]
    [string]$AppVersion = '0.1.0'
)

$ErrorActionPreference = 'Stop'
# 主机和端口共同构成网关地址，版本文件按平台与应用版本定位。
$baseUrl = "http://${ServerAddress}:$Port"
$healthUrl = "$baseUrl/health"
$versionUrl = "$baseUrl/patches/PC/$AppVersion/DefaultPackage.version"

Write-Host "Checking TCP ${ServerAddress}:$Port ..."
# 先检查目标端口，区分网络不可达与接口响应错误。
$connection = Test-NetConnection -ComputerName $ServerAddress -Port $Port -WarningAction SilentlyContinue
if (-not $connection.TcpTestSucceeded) {
    throw "Cannot connect to TCP ${ServerAddress}:$Port. Confirm both computers share a private LAN, Gateway is running, and the firewall rule exists."
}

Write-Host "Checking $healthUrl ..."
# 检查服务健康状态和资源托管开关。
$health = Invoke-RestMethod -Uri $healthUrl -Method Get -TimeoutSec 10
if ($health.status -ne 'ok' -or $health.patchHosting -ne $true) {
    throw "Gateway health check failed: status=$($health.status), patchHosting=$($health.patchHosting)"
}

Write-Host "Checking $versionUrl ..."
$response = Invoke-WebRequest -Uri $versionUrl -Method Get -TimeoutSec 10
# 兼容不同 PowerShell 版本返回的字节数组和字符串。
if ($response.Content -is [byte[]]) {
    $version = [Text.Encoding]::UTF8.GetString($response.Content).Trim()
}
else {
    $version = ([string]$response.Content).Trim()
}
# 空指针无法确定客户端应读取的清单版本。
if ([string]::IsNullOrWhiteSpace($version)) {
    throw 'The patch version file exists but is empty.'
}

[pscustomobject]@{
    Tcp5080 = 'ok'
    Gateway = $health.status
    PatchHosting = $health.patchHosting
    PublishedVersion = $version
    VersionUrl = $versionUrl
}
