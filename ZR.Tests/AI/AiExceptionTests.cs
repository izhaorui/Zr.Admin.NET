using Xunit;
using ZR.Infrastructure.AI;

namespace ZR.Tests;

public class AiExceptionTests
{
	[Theory]
	[InlineData(new object[] { 500, true })]
	[InlineData(new object[] { 502, true })]
	[InlineData(new object[] { 503, true })]
	[InlineData(new object[] { 504, true })]
	[InlineData(new object[] { 408, true })]
	[InlineData(new object[] { 429, true })]
	[InlineData(new object[] { 400, false })]
	[InlineData(new object[] { 401, false })]
	[InlineData(new object[] { 403, false })]
	[InlineData(new object[] { 404, false })]
	[InlineData(new object[] { 422, false })]
	public void Http异常_按状态码判定可重试(int statusCode, bool expected)
	{
		Assert.Equal(expected, new AiHttpException(statusCode, "e", "m").IsRetryable);
	}

	[Fact]
	public void Http异常_无响应状态码_视为可重试()
	{
		Assert.True(new AiHttpException(null, "timeout", "m").IsRetryable);
	}

	[Fact]
	public void Http异常_保留状态码与请求ID()
	{
		AiHttpException ex = new AiHttpException(429, "rate_limit_exceeded", "m", "太频繁", "req-123");
		Assert.Equal(429, ex.HttpStatusCode);
		Assert.Equal("req-123", ex.ProviderRequestId);
	}

	[Fact]
	public void 分类与错误码_为各类异常提供稳定取值()
	{
		Assert.Equal("http", new AiHttpException(500, "server_error", "m").ErrorCategory);
		Assert.Equal("server_error", new AiHttpException(500, "server_error", "m").ErrorCode);
		Assert.Equal("timeout", new AiTimeoutException(60, 100L).ErrorCategory);
		Assert.Equal("timeout_exceeded", new AiTimeoutException(60, 100L).ErrorCode);
		Assert.Equal("rate_limit", new AiRateLimitException().ErrorCategory);
		Assert.Equal("rate_limit_exceeded", new AiRateLimitException().ErrorCode);
		Assert.Equal("config", new AiConfigurationException("ApiKey", "m").ErrorCategory);
		Assert.Equal("config_invalid", new AiConfigurationException("ApiKey", "m").ErrorCode);
		Assert.Equal("response", new AiResponseException("m").ErrorCategory);
		Assert.Equal("response_parse_error", new AiResponseException("m").ErrorCode);
		Assert.Equal("cancelled", new AiCancelledException().ErrorCategory);
		Assert.Equal("generic", new AiGenericException("e", "m").ErrorCategory);
	}

	[Fact]
	public void 错误分类_始终非空_便于日志聚合()
	{
		AiException[] array = new AiException[7]
		{
			new AiGenericException("e", "m"),
			new AiHttpException(500, "e", "m"),
			new AiTimeoutException(1, 1L),
			new AiRateLimitException(),
			new AiConfigurationException("f", "m"),
			new AiResponseException("m"),
			new AiCancelledException()
		};
		AiException[] array2 = array;
		foreach (AiException ex in array2)
		{
			Assert.False(string.IsNullOrWhiteSpace(ex.ErrorCategory));
			Assert.False(string.IsNullOrWhiteSpace(ex.ErrorCode));
			Assert.False(string.IsNullOrWhiteSpace(ex.UserMessage));
		}
	}

	[Fact]
	public void 所有具体异常_都可被基类AiException捕获()
	{
		AiException[] array = new AiException[7]
		{
			new AiGenericException("e", "m"),
			new AiHttpException(500, "e", "m"),
			new AiTimeoutException(1, 1L),
			new AiRateLimitException(),
			new AiConfigurationException("f", "m"),
			new AiResponseException("m"),
			new AiCancelledException()
		};
		AiException[] array2 = array;
		foreach (AiException ex in array2)
		{
			Assert.IsAssignableFrom<AiException>(ex);
		}
	}

	[Fact]
	public void 未显式提供时_UserMessage回退到面向用户的友好默认值()
	{
		Assert.Equal("AI 服务调用失败，请稍后重试", new AiHttpException(500, "server_error", "raw provider detail").UserMessage);
		Assert.Equal("AI 服务响应超时，请稍后重试", new AiTimeoutException(60, 100L).UserMessage);
		Assert.Equal("请求过于频繁，请稍后再试", new AiRateLimitException().UserMessage);
		Assert.Equal("AI 服务配置不完整，请联系管理员", new AiConfigurationException("ApiKey", "raw").UserMessage);
		Assert.Equal("AI 服务返回异常，请稍后重试或联系管理员", new AiResponseException("raw").UserMessage);
		Assert.Equal("请求已取消", new AiCancelledException().UserMessage);
		Assert.Equal("AI 服务异常，请稍后重试或联系管理员", new AiGenericException("e", "raw").UserMessage);
	}

	[Fact]
	public void UserMessage_不泄露底层原始错误文本()
	{
		AiHttpException ex = new AiHttpException(500, "server_error", "sk-secret-provider-detail");
		Assert.DoesNotContain("sk-secret-provider-detail", ex.UserMessage);
	}

	[Fact]
	public void 显式提供的UserMessage_优先于默认文案()
	{
		AiHttpException ex = new AiHttpException(503, "e", "raw", "AI 服务暂时不可用，请稍后重试");
		Assert.Equal("AI 服务暂时不可用，请稍后重试", ex.UserMessage);
	}

	[Fact]
	public void 超时异常_记录配置秒数与实际耗时()
	{
		AiTimeoutException ex = new AiTimeoutException(30, 31500L);
		Assert.Equal(30, ex.TimeoutSeconds);
		Assert.Equal(31500L, ex.ElapsedMilliseconds);
		Assert.Contains("30", ex.Message);
		Assert.Contains("31500", ex.Message);
	}

	[Fact]
	public void 超时异常_可自定义Message()
	{
		AiTimeoutException ex = new AiTimeoutException(30, 100L, "自定义超时说明");
		Assert.Equal("自定义超时说明", ex.Message);
		Assert.Equal("AI 服务响应超时，请稍后重试", ex.UserMessage);
	}

	[Fact]
	public void 限流异常_保留RetryAfter与限流类型()
	{
		AiRateLimitException ex = new AiRateLimitException("限流", 30, "tpm");
		Assert.Equal(30, ex.RetryAfterSeconds);
		Assert.Equal("tpm", ex.LimitType);
	}

	[Fact]
	public void 限流异常_无响应头时RetryAfter为空()
	{
		Assert.Null(new AiRateLimitException().RetryAfterSeconds);
	}

	[Fact]
	public void 配置异常_记录缺失字段名()
	{
		AiConfigurationException ex = new AiConfigurationException("AiOptions.ApiKey", "缺少 ApiKey");
		Assert.Equal("AiOptions.ApiKey", ex.ConfigField);
		Assert.Equal("缺少 ApiKey", ex.Message);
	}

	[Fact]
	public void 响应异常_保留响应内容便于排障()
	{
		AiResponseException ex = new AiResponseException("无法解析", "{\"error\":\"bad\"}");
		Assert.Equal("{\"error\":\"bad\"}", ex.ResponseContent);
	}

	[Fact]
	public void 取消异常_记录取消原因与耗时()
	{
		AiCancelledException ex = new AiCancelledException("user_cancelled", 888L);
		Assert.Equal("user_cancelled", ex.CancelReason);
		Assert.Equal("user_cancelled", ex.ErrorCode);
		Assert.Contains("888", ex.Message);
	}

	[Fact]
	public void 取消异常_默认原因为用户取消()
	{
		Assert.Equal("user_cancelled", new AiCancelledException().CancelReason);
	}
}
