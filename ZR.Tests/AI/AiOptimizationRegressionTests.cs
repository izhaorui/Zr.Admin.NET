using System;
using System.Net;
using System.Net.Http;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using Moq;
using Xunit;
using ZR.Infrastructure.AI;

namespace ZR.Tests;

public class AiOptimizationRegressionTests
{
	private static readonly MethodInfo ConvertExceptionMethod = typeof(AiLlmClientRetryWrapper).GetMethod("ConvertException", BindingFlags.Static | BindingFlags.NonPublic);

	private static readonly MethodInfo ShouldRetryMethod = typeof(ExponentialBackoffRetryPolicy).GetMethod("ShouldRetry", BindingFlags.Instance | BindingFlags.NonPublic);

	private static readonly MethodInfo CalculateDelayMethod = typeof(ExponentialBackoffRetryPolicy).GetMethod("CalculateDelay", BindingFlags.Instance | BindingFlags.NonPublic);

	private static AiException Convert(Exception ex)
	{
		return (AiException)ConvertExceptionMethod.Invoke(null, new object[1] { ex });
	}

	private static bool ShouldRetry(AiException ex)
	{
		return (bool)ShouldRetryMethod.Invoke(CreatePolicy(), new object[1] { ex });
	}

	private static ExponentialBackoffRetryPolicy CreatePolicy(int maxRetries = 3, int initialDelayMs = 1, int maxDelayMs = 5)
	{
		return new ExponentialBackoffRetryPolicy(Mock.Of<ILogger<ExponentialBackoffRetryPolicy>>(), new ExponentialBackoffOptions
		{
			MaxRetries = maxRetries,
			InitialDelayMs = initialDelayMs,
			MaxDelayMs = maxDelayMs
		});
	}

	[Theory]
	[InlineData(new object[] { HttpStatusCode.Unauthorized })]
	[InlineData(new object[] { HttpStatusCode.Forbidden })]
	[InlineData(new object[] { HttpStatusCode.NotFound })]
	public void 客户端错误状态码_不进入重试(HttpStatusCode status)
	{
		AiException ex = Convert(new HttpRequestException("client error", null, status));
		Assert.False(ShouldRetry(ex));
	}

	[Theory]
	[InlineData(new object[] { HttpStatusCode.RequestTimeout })]
	[InlineData(new object[] { HttpStatusCode.TooManyRequests })]
	[InlineData(new object[] { HttpStatusCode.InternalServerError })]
	[InlineData(new object[] { HttpStatusCode.ServiceUnavailable })]
	public void 超时限流与服务端错误状态码_进入重试(HttpStatusCode status)
	{
		AiException ex = Convert(new HttpRequestException("server error", null, status));
		Assert.True(ShouldRetry(ex));
	}

	[Fact]
	public async Task 用户取消的请求_不进入重试()
	{
		ExponentialBackoffRetryPolicy policy = CreatePolicy();
		int calls = 0;
		await Assert.ThrowsAnyAsync<AiException>(() => policy.ExecuteAsync<int>(async () =>
		{
			calls++;
			throw Convert(new OperationCanceledException());
		}, "cancel-regression", CancellationToken.None));
		Assert.Equal(1, calls);
	}

	[Fact]
	public void 大尝试次数的退避延迟_不溢出且不超过上限()
	{
		ExponentialBackoffRetryPolicy obj = CreatePolicy();
		AiTimeoutException ex = new AiTimeoutException(60, 1L);
		for (int i = 0; i < 50; i++)
		{
			int actual = (int)CalculateDelayMethod.Invoke(obj, new object[2] { ex, 40 });
			Assert.InRange(actual, 1, 7);
		}
	}
}
