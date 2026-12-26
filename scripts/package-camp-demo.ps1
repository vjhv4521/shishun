# 将单机营地客户端、可选网关、使用说明和字体许可放入同一演示目录。
[CmdletBinding()]
param()

$ErrorActionPreference = 'Stop'
$questRepository = Split-Path -Parent $PSScriptRoot
$questOutput = Join-Path $questRepository 'Build\WindowsCampQuest'
# 客户端未构建时先终止，避免生成只有服务端的空演示包。
if (-not (Test-Path -LiteralPath (Join-Path $questOutput 'HavenCamp.exe'))) {
    throw 'Build the Windows Camp Quest Demo in Unity first.'
}
dotnet publish (Join-Path $questRepository 'Server\Haven.Gateway\Haven.Gateway.csproj') `
    --configuration Release --self-contained false --output (Join-Path $questOutput 'Gateway')
# 只有网关发布成功后才继续整理启动脚本和说明。
if ($LASTEXITCODE -ne 0) { throw 'Gateway publish failed.' }
Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'start-camp-gateway.ps1') -Destination $questOutput
Copy-Item -LiteralPath (Join-Path $questRepository 'docs\CAMP_QUESTS.md') -Destination (Join-Path $questOutput 'README.md')
Copy-Item -LiteralPath (Join-Path $questRepository 'docs\CAMP_QUEST_VALIDATION.md') -Destination $questOutput
Copy-Item -LiteralPath (Join-Path $questRepository 'Assets\HavenCamp\Fonts\OFL.txt') -Destination (Join-Path $questOutput 'Noto-Font-License.txt')
Write-Host "Camp demo package: $questOutput. Copy the entire directory. Optional Gateway requires ASP.NET Core Runtime 8 or .NET 8 SDK."
