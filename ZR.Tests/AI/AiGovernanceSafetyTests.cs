using System;
using Infrastructure.Cache;
using Infrastructure.Model;
using Moq;
using Xunit;
using ZR.Infrastructure.AI;
using ZR.ServiceCore.AI.Governance;

namespace ZR.Tests;

public class AiGovernanceSafetyTests
{
    [Theory]
    [InlineData("qwen")]
    [InlineData("OpenAI")]
    [InlineData(" deepseek ")]
    [InlineData("ollama")]
    public void 内置厂商允许使用默认连接配置(string provider)
    {
        Assert.Null(AiProviderProfiles.ValidateConnection(provider, null, null, null));
    }

    [Theory]
    [InlineData("bigmodel")]
    [InlineData("gemini")]
    [InlineData("custom")]
    public void 其他厂商必须提供连接配置(string provider)
    {
        Assert.NotNull(AiProviderProfiles.ValidateConnection(provider, null, null, null));
        Assert.NotNull(AiProviderProfiles.ValidateConnection(provider, "https://example.com", null, null));
        Assert.NotNull(AiProviderProfiles.ValidateConnection(provider, "https://example.com", "/chat/completions", null));
        Assert.Null(AiProviderProfiles.ValidateConnection(provider, "https://example.com", "/chat/completions", "model"));
    }

    [Theory]
    [InlineData(false, true)]
    [InlineData(true, false)]
    public void 限流计数故障按严格模式决定是否放行(bool strict, bool allowed)
    {
        var cache = new Mock<ICache>();
        cache.Setup(x => x.Increment(It.IsAny<string>(), It.IsAny<int>())).Throws(new InvalidOperationException("缓存不可用"));
        var options = new AiOptions { ChatRateLimitPerMinute = 2, ChatRateLimitFailClosed = strict };
        var result = AiCallGovernanceService.TryAcquireChatRateSlot(cache.Object, options, "tenant", 1, DateTime.Now, out var message, out var unavailable);
        Assert.Equal(allowed, result);
        Assert.Equal(strict, unavailable);
        Assert.Equal(strict, message != null);
    }

    [Fact]
    public void 限流开启时超额拒绝_关闭时不访问缓存()
    {
        var cache = new Mock<ICache>();
        cache.SetupSequence(x => x.Increment(It.IsAny<string>(), It.IsAny<int>())).Returns(2).Returns(3);
        var options = new AiOptions { ChatRateLimitPerMinute = 2, ChatRateLimitFailClosed = true };
        Assert.True(AiCallGovernanceService.TryAcquireChatRateSlot(cache.Object, options, "tenant", 1, DateTime.Now, out _, out _));
        Assert.False(AiCallGovernanceService.TryAcquireChatRateSlot(cache.Object, options, "tenant", 1, DateTime.Now, out var message, out var unavailable));
        Assert.NotNull(message);
        Assert.False(unavailable);
        options.ChatRateLimitPerMinute = 0;
        Assert.True(AiCallGovernanceService.TryAcquireChatRateSlot(cache.Object, options, "tenant", 1, DateTime.Now, out _, out _));
        cache.Verify(x => x.Increment(It.IsAny<string>(), It.IsAny<int>()), Times.Exactly(2));
    }
}
