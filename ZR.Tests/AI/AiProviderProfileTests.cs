using System;
using Infrastructure.Model;
using Xunit;
using ZR.Infrastructure.AI;

namespace ZR.Tests;

public class AiProviderProfileTests
{
	[Fact]
	public void 未登记渠道_按OpenAI基准但不主动下发扩展字段()
	{
		AiProviderProfile aiProviderProfile = AiProviderProfiles.Resolve("moonshot");
		Assert.Equal("https://api.openai.com", aiProviderProfile.DefaultBaseUrl);
		Assert.Equal("/v1/chat/completions", aiProviderProfile.DefaultEndpoint);
		Assert.Equal("gpt-4o-mini", aiProviderProfile.DefaultModel);
		Assert.True(aiProviderProfile.RequiresApiKey);
		Assert.False(aiProviderProfile.SupportsStreamUsageOptions);
		Assert.False(aiProviderProfile.SupportsThinkingField);
		Assert.False(aiProviderProfile.UsesInputOutputTokens);
	}

	[Theory]
	[InlineData(null)]
	[InlineData(new object[] { "" })]
	[InlineData(new object[] { "   " })]
	public void 渠道名为空_等同未登记渠道(string provider)
	{
		AiProviderProfile aiProviderProfile = AiProviderProfiles.Resolve(provider);
		Assert.Equal("https://api.openai.com", aiProviderProfile.DefaultBaseUrl);
		Assert.False(aiProviderProfile.SupportsStreamUsageOptions);
	}

	[Fact]
	public void OpenAI渠道_协议基准()
	{
		AiProviderProfile aiProviderProfile = AiProviderProfiles.Resolve("openai");
		Assert.Equal("https://api.openai.com", aiProviderProfile.DefaultBaseUrl);
		Assert.Equal("/v1/chat/completions", aiProviderProfile.DefaultEndpoint);
		Assert.Equal("gpt-4o-mini", aiProviderProfile.DefaultModel);
		Assert.True(aiProviderProfile.RequiresApiKey);
		Assert.True(aiProviderProfile.SupportsStreamUsageOptions);
		Assert.False(aiProviderProfile.SupportsThinkingField);
		Assert.False(aiProviderProfile.UsesInputOutputTokens);
	}

	[Fact]
	public void DeepSeek渠道_端点不带v1且用标准usage字段()
	{
		AiProviderProfile aiProviderProfile = AiProviderProfiles.Resolve("deepseek");
		Assert.Equal("https://api.deepseek.com", aiProviderProfile.DefaultBaseUrl);
		Assert.Equal("/chat/completions", aiProviderProfile.DefaultEndpoint);
		Assert.Equal("deepseek-chat", aiProviderProfile.DefaultModel);
		Assert.True(aiProviderProfile.SupportsStreamUsageOptions);
		Assert.False(aiProviderProfile.SupportsThinkingField);
		Assert.False(aiProviderProfile.UsesInputOutputTokens);
	}

	[Fact]
	public void 通义渠道_BaseUrl自带v1且usage与思考字段为方言()
	{
		AiProviderProfile aiProviderProfile = AiProviderProfiles.Resolve("qwen");
		Assert.Equal("https://dashscope.aliyuncs.com/compatible-mode/v1", aiProviderProfile.DefaultBaseUrl);
		Assert.Equal("/chat/completions", aiProviderProfile.DefaultEndpoint);
		Assert.Equal("qwen-turbo", aiProviderProfile.DefaultModel);
		Assert.True(aiProviderProfile.RequiresApiKey);
		Assert.True(aiProviderProfile.SupportsStreamUsageOptions);
		Assert.True(aiProviderProfile.SupportsThinkingField);
		Assert.True(aiProviderProfile.UsesInputOutputTokens);
	}

	[Fact]
	public void Ollama渠道_免Key且不认stream_options()
	{
		AiProviderProfile aiProviderProfile = AiProviderProfiles.Resolve("ollama");
		Assert.Equal("http://127.0.0.1:11434/v1", aiProviderProfile.DefaultBaseUrl);
		Assert.Equal("/chat/completions", aiProviderProfile.DefaultEndpoint);
		Assert.Equal("qwen2.5:7b", aiProviderProfile.DefaultModel);
		Assert.False(aiProviderProfile.RequiresApiKey);
		Assert.False(aiProviderProfile.SupportsStreamUsageOptions);
		Assert.False(aiProviderProfile.SupportsThinkingField);
	}

	[Fact]
	public void 智谱渠道_仅确认支持stream_options其余同基准()
	{
		AiProviderProfile aiProviderProfile = AiProviderProfiles.Resolve("bigmodel");
		Assert.True(aiProviderProfile.SupportsStreamUsageOptions);
		Assert.Equal("https://api.openai.com", aiProviderProfile.DefaultBaseUrl);
		Assert.Equal("/v1/chat/completions", aiProviderProfile.DefaultEndpoint);
		Assert.True(aiProviderProfile.RequiresApiKey);
	}

	[Theory]
	[InlineData(new object[] { "QWEN" })]
	[InlineData(new object[] { " qwen " })]
	[InlineData(new object[] { "Qwen" })]
	public void 渠道名大小写与空白_不影响匹配(string provider)
	{
		AiProviderProfile aiProviderProfile = AiProviderProfiles.Resolve(provider);
		Assert.Equal("qwen-turbo", aiProviderProfile.DefaultModel);
		Assert.True(aiProviderProfile.SupportsThinkingField);
	}

	[Fact]
	public void 渠道对象_按名取到同一实例_避免重复分配()
	{
		Assert.Same(AiProviderProfiles.Resolve("qwen"), AiProviderProfiles.Resolve("QWEN"));
	}

	[Theory]
	[InlineData(new object[] { "qwen-vl-plus", true })]
	[InlineData(new object[] { "qwen3-vl-flash", true })]
	[InlineData(new object[] { "vl-8k", true })]
	[InlineData(new object[] { "gpt-4o-vision", true })]
	[InlineData(new object[] { "gpt-4o", false })]
	[InlineData(new object[] { "qwen3.7-flash", false })]
	[InlineData(new object[] { "deepseek-reasoner", false })]
	[InlineData(new object[] { "", false })]
	[InlineData(new object[] { null, false })]
	public void 视觉模型判定_沿用命名约定(string model, bool expected)
	{
		Assert.Equal(expected, AiProviderProfiles.Resolve("qwen").IsVisionModel(model));
	}

	[Theory]
	[InlineData(new object[] { "ollama", true })]
	[InlineData(new object[] { "OLLAMA", true })]
	[InlineData(new object[] { "openai", false })]
	[InlineData(new object[] { "qwen", false })]
	[InlineData(new object[] { "moonshot", false })]
	[InlineData(new object[] { null, false })]
	public void 允许空ApiKey_仅本地免Key渠道(string provider, bool expected)
	{
		Assert.Equal(expected, AiLlmClient.AllowsEmptyApiKey(provider));
	}

	[Fact]
	public void 解析渠道_未配置时用能力表默认值()
	{
		(string, string, string, string, string) tuple = AiLlmClient.ResolveProvider(new AiOptions
		{
			Provider = "qwen"
		});
		Assert.Equal("https://dashscope.aliyuncs.com/compatible-mode/v1", tuple.Item2);
		Assert.Equal("/chat/completions", tuple.Item3);
		Assert.Equal("qwen-turbo", tuple.Item4);
	}

	[Fact]
	public void 解析渠道_显式配置优先于能力表默认值()
	{
		(string, string, string, string, string) tuple = AiLlmClient.ResolveProvider(new AiOptions
		{
			Provider = "deepseek",
			BaseUrl = "https://proxy.internal",
			ChatEndpoint = "/v1/chat/completions",
			Model = "deepseek-reasoner"
		});
		Assert.Equal("https://proxy.internal", tuple.Item2);
		Assert.Equal("/v1/chat/completions", tuple.Item3);
		Assert.Equal("deepseek-reasoner", tuple.Item4);
	}

	[Fact]
	public void 解析渠道_未登记渠道回退OpenAI默认()
	{
		(string, string, string, string, string) tuple = AiLlmClient.ResolveProvider(new AiOptions
		{
			Provider = "moonshot"
		});
		Assert.Equal("https://api.openai.com", tuple.Item2);
		Assert.Equal("/v1/chat/completions", tuple.Item3);
		Assert.Equal("gpt-4o-mini", tuple.Item4);
	}

	[Fact]
	public void 请求地址拼装_通义BaseUrl自带v1不会重复()
	{
		Uri uri = AiLlmClient.BuildRequestUri(new AiOptions
		{
			Provider = "qwen"
		});
		Assert.Equal("https://dashscope.aliyuncs.com/compatible-mode/v1/chat/completions", uri.ToString());
	}

	[Fact]
	public void 请求地址拼装_OpenAI默认路径()
	{
		Uri uri = AiLlmClient.BuildRequestUri(new AiOptions
		{
			Provider = "openai"
		});
		Assert.Equal("https://api.openai.com/v1/chat/completions", uri.ToString());
	}

	[Fact]
	public void 视觉模型解析_未配置视觉模型时保持为空_交由调用方友好报错()
	{
		(string, string, string, string, string) tuple = AiLlmClient.ResolveVisionProvider(new AiOptions
		{
			Provider = "qwen"
		});
		Assert.Equal(string.Empty, tuple.Item4);
		Assert.Equal("https://dashscope.aliyuncs.com/compatible-mode/v1", tuple.Item2);
		Assert.Equal("/chat/completions", tuple.Item3);
	}
}
