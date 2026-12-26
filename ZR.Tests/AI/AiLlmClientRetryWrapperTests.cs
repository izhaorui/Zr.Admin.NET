using System;
using System.Collections.Generic;
using System.Net.Http;
using System.Reflection;
using Infrastructure.Model;
using Xunit;
using ZR.Infrastructure.AI;

namespace ZR.Tests;

public class AiLlmClientRetryWrapperTests
{
	private static readonly MethodInfo BuildRetryPolicyMethod = typeof(AiLlmClientRetryWrapper).GetMethod("BuildRetryPolicy", BindingFlags.Static | BindingFlags.NonPublic);

	private static readonly MethodInfo ConvertExceptionMethod = typeof(AiLlmClientRetryWrapper).GetMethod("ConvertException", BindingFlags.Static | BindingFlags.NonPublic);

	private static readonly MethodInfo TryParseHttpExceptionMethod = typeof(AiLlmClientRetryWrapper).GetMethod("TryParseHttpException", BindingFlags.Static | BindingFlags.NonPublic);

	private static readonly FieldInfo RetryOptionsField = typeof(ExponentialBackoffRetryPolicy).GetField("_options", BindingFlags.Instance | BindingFlags.NonPublic);

	private static readonly MethodInfo ResolveTotalAttemptBudgetMethod = typeof(AiLlmClientRetryWrapper).GetMethod("ResolveTotalAttemptBudget", BindingFlags.Static | BindingFlags.NonPublic);

	private static IAiRetryPolicy Build(AiOptions options)
	{
		int num = (int)ResolveTotalAttemptBudgetMethod.Invoke(null, new object[1] { options });
		try
		{
			return (IAiRetryPolicy)BuildRetryPolicyMethod.Invoke(null, new object[2] { options, num });
		}
		catch (TargetInvocationException ex) when (ex.InnerException != null)
		{
			throw ex.InnerException;
		}
	}

	private static ExponentialBackoffOptions ReadOptions(IAiRetryPolicy policy)
	{
		return (ExponentialBackoffOptions)RetryOptionsField.GetValue(policy);
	}

	private static AiException Convert(Exception ex)
	{
		return (AiException)ConvertExceptionMethod.Invoke(null, new object[1] { ex });
	}

	private static AiHttpException ParseHttp(HttpRequestException ex)
	{
		return (AiHttpException)TryParseHttpExceptionMethod.Invoke(null, new object[1] { ex });
	}

	[Fact]
	public void 配置为null_装配为不重试策略()
	{
		Assert.IsType<NoRetryPolicy>(Build(null));
	}

	[Fact]
	public void 关闭自动重试_装配为不重试策略()
	{
		Assert.IsType<NoRetryPolicy>(Build(new AiOptions
		{
			EnableRetry = false,
			MaxRetries = 3
		}));
	}

	[Theory]
	[InlineData(new object[] { 0 })]
	[InlineData(new object[] { -1 })]
	public void 总尝试预算非正_回落默认预算并仍启用退避(int totalAttempts)
	{
		IAiRetryPolicy aiRetryPolicy = Build(new AiOptions
		{
			EnableRetry = true,
			MaxTotalAttempts = totalAttempts,
			MaxRetries = 3
		});
		Assert.IsType<ExponentialBackoffRetryPolicy>(aiRetryPolicy);
		Assert.Equal(4, ReadOptions(aiRetryPolicy).MaxRetries);
	}

	[Fact]
	public void 总尝试预算为一次_装配为不重试策略()
	{
		Assert.IsType<NoRetryPolicy>(Build(new AiOptions
		{
			EnableRetry = true,
			MaxTotalAttempts = 1
		}));
	}

	[Fact]
	public void 启用重试_装配指数退避策略并正确映射参数()
	{
		IAiRetryPolicy aiRetryPolicy = Build(new AiOptions
		{
			EnableRetry = true,
			MaxTotalAttempts = 4,
			InitialRetryDelayMs = 800,
			MaxRetryDelayMs = 12000
		});
		Assert.IsType<ExponentialBackoffRetryPolicy>(aiRetryPolicy);
		ExponentialBackoffOptions exponentialBackoffOptions = ReadOptions(aiRetryPolicy);
		Assert.Equal(4, exponentialBackoffOptions.MaxRetries);
		Assert.Equal(800, exponentialBackoffOptions.InitialDelayMs);
		Assert.Equal(12000, exponentialBackoffOptions.MaxDelayMs);
		Assert.False(exponentialBackoffOptions.RetryOnTimeout);
	}

	[Fact]
	public void 延迟低于下限时_抬升到安全值避免高频重试()
	{
		IAiRetryPolicy policy = Build(new AiOptions
		{
			EnableRetry = true,
			MaxRetries = 2,
			InitialRetryDelayMs = 0,
			MaxRetryDelayMs = 0
		});
		ExponentialBackoffOptions exponentialBackoffOptions = ReadOptions(policy);
		Assert.Equal(100, exponentialBackoffOptions.InitialDelayMs);
		Assert.Equal(1000, exponentialBackoffOptions.MaxDelayMs);
	}

	[Fact]
	public void 初始延迟大于最大延迟_装配时failFast抛出()
	{
		Assert.Throws<ArgumentOutOfRangeException>(() => Build(new AiOptions
		{
			EnableRetry = true,
			MaxRetries = 3,
			InitialRetryDelayMs = 60000,
			MaxRetryDelayMs = 30000
		}));
	}

	[Fact]
	public void 异常转换_已是AI异常则原样返回()
	{
		AiRateLimitException ex = new AiRateLimitException("限流", 3);
		Assert.Same(ex, Convert(ex));
	}

	[Fact]
	public void 异常转换_用户取消转为取消异常()
	{
		AiException ex = Convert(new OperationCanceledException());
		AiCancelledException ex2 = Assert.IsType<AiCancelledException>(ex);
		Assert.Equal("operation_cancelled", ex2.CancelReason);
	}

	[Fact]
	public void 异常转换_Http请求异常转为可重试的Http异常()
	{
		AiException ex = Convert(new HttpRequestException("connection refused"));
		AiHttpException ex2 = Assert.IsType<AiHttpException>(ex);
		Assert.Null(ex2.HttpStatusCode);
		Assert.True(ex2.IsRetryable);
		Assert.Contains("connection refused", ex2.Message);
	}

	[Fact]
	public void 异常转换_未知异常转为通用AI异常()
	{
		AiException ex = Convert(new InvalidOperationException("oops"));
		AiGenericException ex2 = Assert.IsType<AiGenericException>(ex);
		Assert.Equal("oops", ex2.Message);
		Assert.Equal("generic", ex2.ErrorCategory);
	}

	[Fact]
	public void Http异常解析_内部为取消异常时识别为超时()
	{
		HttpRequestException ex = new HttpRequestException("请求失败", new OperationCanceledException());
		AiHttpException ex2 = ParseHttp(ex);
		Assert.Equal("timeout", ex2.ErrorCode);
		Assert.Null(ex2.HttpStatusCode);
		Assert.Equal("请求超时，请稍后重试", ex2.UserMessage);
	}

	[Fact]
	public void Http异常解析_普通失败给出通用错误码()
	{
		AiHttpException ex = ParseHttp(new HttpRequestException("boom"));
		Assert.Equal("http_error", ex.ErrorCode);
		Assert.Null(ex.HttpStatusCode);
	}

	[Fact]
	public void 流式包装_不在此层重试_仅标准化异常()
	{
		IAsyncEnumerable<AiLlmClient.AiStreamChunk> asyncEnumerable = AiLlmClientRetryWrapper.StreamChatWithToolsAsync(new AiOptions
		{
			Enable = true
		}, Array.Empty<object>(), Array.Empty<object>(), "test");
		Assert.NotNull(asyncEnumerable);
	}

	[Fact]
	public void 重试配置默认值_开启重试且默认三次()
	{
		AiOptions aiOptions = new AiOptions();
		Assert.True(aiOptions.EnableRetry);
		Assert.Equal(3, aiOptions.MaxRetries);
		Assert.Equal(500, aiOptions.InitialRetryDelayMs);
		Assert.Equal(30000, aiOptions.MaxRetryDelayMs);
	}
}
