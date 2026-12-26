using System;
using System.Net.Http;
using System.Reflection;
using System.Text.Json;
using Xunit;
using ZR.Infrastructure.AI;

namespace ZR.Tests;

public class AiLlmClientErrorConversionTests
{
	private static readonly MethodInfo ConvertToAiExceptionMethod = typeof(AiLlmClient).GetMethod("ConvertToAiException", BindingFlags.Static | BindingFlags.NonPublic);

	private static readonly MethodInfo BuildHttpExceptionMethod = typeof(AiLlmClient).GetMethod("BuildHttpException", BindingFlags.Static | BindingFlags.NonPublic);

	private static readonly MethodInfo ClassifyErrorMethod = typeof(AiLlmClient).GetMethod("ClassifyError", BindingFlags.Static | BindingFlags.NonPublic);

	private static AiException ConvertToAi(Exception ex, long? elapsedMs = null, int? statusCode = null)
	{
		return (AiException)ConvertToAiExceptionMethod.Invoke(null, new object[3] { ex, elapsedMs, statusCode });
	}

	private static AiHttpException BuildHttp(int? status, string errorCode = "err", string detail = "detail", string requestId = null)
	{
		return (AiHttpException)BuildHttpExceptionMethod.Invoke(null, new object[4] { status, errorCode, detail, requestId });
	}

	private static string Classify(Exception ex)
	{
		return (string)ClassifyErrorMethod.Invoke(null, new object[1] { ex });
	}

	[Fact]
	public void 已是AI异常_原样返回不重复包装()
	{
		AiTimeoutException ex = new AiTimeoutException(60, 100L);
		Assert.Same(ex, ConvertToAi(ex));
	}

	[Fact]
	public void 用户取消异常_转为取消异常并带上已处理耗时()
	{
		AiException ex = ConvertToAi(new OperationCanceledException(), 1234L);
		AiCancelledException ex2 = Assert.IsType<AiCancelledException>(ex);
		Assert.Equal("user_cancelled", ex2.CancelReason);
		Assert.Contains("1234", ex2.Message);
	}

	[Fact]
	public void Json解析异常_转为响应异常并保留截断后的响应内容()
	{
		AiException ex = ConvertToAi(new JsonException("Unexpected token"));
		AiResponseException ex2 = Assert.IsType<AiResponseException>(ex);
		Assert.Equal("response", ex2.ErrorCategory);
		Assert.Contains("Unexpected token", ex2.ResponseContent);
	}

	[Fact]
	public void Json解析异常_超长响应内容被截断避免日志膨胀()
	{
		AiException ex = ConvertToAi(new JsonException(new string('x', 500)));
		AiResponseException ex2 = Assert.IsType<AiResponseException>(ex);
		Assert.True(ex2.ResponseContent.Length < 500, "响应内容应被截断");
	}

	[Fact]
	public void Http请求异常_转为Http异常并带上状态码()
	{
		AiException ex = ConvertToAi(new HttpRequestException("bad gateway"), null, 502);
		AiHttpException ex2 = Assert.IsType<AiHttpException>(ex);
		Assert.Equal(502, ex2.HttpStatusCode);
		Assert.True(ex2.IsRetryable);
		Assert.Contains("bad gateway", ex2.Message);
	}

	[Fact]
	public void 未知异常_转为通用AI异常()
	{
		AiException ex = ConvertToAi(new InvalidOperationException("oops"));
		AiGenericException ex2 = Assert.IsType<AiGenericException>(ex);
		Assert.Equal("oops", ex2.Message);
	}

	[Theory]
	[InlineData(new object[] { 401, "认证失败" })]
	[InlineData(new object[] { 403, "认证失败" })]
	[InlineData(new object[] { 404, "端点不存在" })]
	[InlineData(new object[] { 429, "过于频繁" })]
	[InlineData(new object[] { 500, "暂时不可用" })]
	[InlineData(new object[] { 503, "暂时不可用" })]
	[InlineData(new object[] { 400, "调用失败" })]
	public void Http状态码_映射为可行动的用户提示(int statusCode, string keyword)
	{
		AiHttpException ex = BuildHttp(statusCode);
		Assert.Contains(keyword, ex.UserMessage);
	}

	[Fact]
	public void Http状态码为空_给出通用失败提示并视为可重试()
	{
		AiHttpException ex = BuildHttp(null);
		Assert.Equal("AI 服务调用失败，请稍后重试", ex.UserMessage);
		Assert.True(ex.IsRetryable);
	}

	[Theory]
	[InlineData(new object[] { 500, true })]
	[InlineData(new object[] { 503, true })]
	[InlineData(new object[] { 504, true })]
	[InlineData(new object[] { 408, true })]
	[InlineData(new object[] { 429, true })]
	[InlineData(new object[] { 400, false })]
	[InlineData(new object[] { 401, false })]
	[InlineData(new object[] { 403, false })]
	[InlineData(new object[] { 404, false })]
	public void Http状态码_可重试标记正确(int statusCode, bool expected)
	{
		Assert.Equal(expected, BuildHttp(statusCode).IsRetryable);
	}

	[Fact]
	public void Http异常_保留错误码与请求ID便于远端日志关联()
	{
		AiHttpException ex = BuildHttp(500, "server_error", "upstream failed", "req-abc");
		Assert.Equal(500, ex.HttpStatusCode);
		Assert.Equal("server_error", ex.ErrorCode);
		Assert.Equal("upstream failed", ex.Message);
		Assert.Equal("req-abc", ex.ProviderRequestId);
	}

	[Theory]
	[InlineData(new object[] { "ai_http", "http" })]
	[InlineData(new object[] { "rate_limit", "rate_limit" })]
	[InlineData(new object[] { "timeout", "timeout" })]
	[InlineData(new object[] { "json", "parse_error" })]
	[InlineData(new object[] { "http", "http_request" })]
	[InlineData(new object[] { "other", "unexpected" })]
	public void 错误分类_稳定取值用于日志埋点(string kind, string expected)
	{
		Assert.Equal(expected, Classify(BuildByKind(kind)));
	}

	[Fact]
	public void 错误分类_治理拒绝时透传拒绝原因()
	{
		Assert.Equal("quota_exceeded", Classify(new AiGovernanceDeniedException("quota_exceeded", "超限")));
	}

	private static Exception BuildByKind(string kind)
	{
		if (1 == 0)
		{
		}
		Exception result = kind switch
		{
			"ai_http" => (Exception)new AiHttpException(500, "e", "m"), 
			"rate_limit" => new AiRateLimitException("限流"), 
			"timeout" => new AiTimeoutException(60, 100L), 
			"json" => new JsonException("bad"), 
			"http" => new HttpRequestException("boom"), 
			"other" => new InvalidOperationException("boom"), 
			_ => throw new ArgumentOutOfRangeException("kind", kind, "未知类型"), 
		};
		if (1 == 0)
		{
		}
		return result;
	}
}
