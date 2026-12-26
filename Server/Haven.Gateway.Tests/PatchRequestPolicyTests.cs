using Haven.Gateway.Services;
using Xunit;

namespace Haven.Gateway.Tests;

// 验证补丁故障模拟的生效范围。
public sealed class PatchRequestPolicyTests
{
    // 只阻断用于下载的资源内容。
    // path 为路径。
    [Theory]
    [InlineData("/patches/PC/0.1.0/abc.rawfile")]
    [InlineData("/patches/PC/0.1.0/abc.bundle")]
    [InlineData("/PATCHES/PC/0.1.0/ABC.BUNDLE")]
    public void FaultModeRejectsOnlyDownloadPayloads(string path)
    {
        Assert.True(PatchRequestPolicy.ShouldSimulateDownloadFailure(path, true));
    }

    // 保留版本发现和其他接口。
    // path 为路径。
    [Theory]
    [InlineData("/patches/PC/0.1.0/DefaultPackage.version")]
    [InlineData("/patches/PC/0.1.0/DefaultPackage_0.1.0-hotfix.1.bytes")]
    [InlineData("/health")]
    [InlineData("")]
    public void FaultModeLeavesDiscoveryAndOtherRoutesAvailable(string path)
    {
        Assert.False(PatchRequestPolicy.ShouldSimulateDownloadFailure(path, true));
    }

    // 关闭故障模拟后允许正常下载。
    [Fact]
    public void DisabledFaultModeNeverRejectsDownloads()
    {
        Assert.False(PatchRequestPolicy.ShouldSimulateDownloadFailure("/patches/PC/0.1.0/abc.rawfile", false));
    }
}
