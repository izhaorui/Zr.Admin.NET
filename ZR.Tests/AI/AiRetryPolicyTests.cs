using System;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using Moq;
using Xunit;
using ZR.Infrastructure.AI;

namespace ZR.Tests;

public class AiRetryPolicyTests
{
	private static readonly MethodInfo CalculateDelayMethod = typeof(ExponentialBackoffRetryPolicy).GetMethod("CalculateDelay", BindingFlags.Instance | BindingFlags.NonPublic);

	private static readonly MethodInfo ShouldRetryMethod = typeof(ExponentialBackoffRetryPolicy).GetMethod("ShouldRetry", BindingFlags.Instance | BindingFlags.NonPublic);

	private static ExponentialBackoffRetryPolicy CreatePolicy(int maxRetries = 3, int initialDelayMs = 1, int maxDelayMs = 5, bool retryOnTimeout = false)
	{
		return new ExponentialBackoffRetryPolicy(Mock.Of<ILogger<ExponentialBackoffRetryPolicy>>(), new ExponentialBackoffOptions
		{
			MaxRetries = maxRetries,
			InitialDelayMs = initialDelayMs,
			MaxDelayMs = maxDelayMs,
			RetryOnTimeout = retryOnTimeout
		});
	}

	private static int InvokeCalculateDelay(ExponentialBackoffRetryPolicy policy, AiException ex, int attemptNumber)
	{
		return (int)CalculateDelayMethod.Invoke(policy, new object[2] { ex, attemptNumber });
	}

	private static AiException BuildException(string kind)
	{
		if (1 == 0)
		{
		}
		AiException result = kind switch
		{
			"timeout" => (AiException)new AiTimeoutException(60, 100L), 
			"rate_limit" => new AiRateLimitException("限流"), 
			"response" => new AiResponseException("无法解析"), 
			"http_none" => new AiHttpException(null, "timeout", "m"), 
			"http408" => new AiHttpException(408, "e", "m"), 
			"http429" => new AiHttpException(429, "e", "m"), 
			"http500" => new AiHttpException(500, "e", "m"), 
			"http503" => new AiHttpException(503, "e", "m"), 
			"http504" => new AiHttpException(504, "e", "m"), 
			"http400" => new AiHttpException(400, "e", "m"), 
			"http401" => new AiHttpException(401, "e", "m"), 
			"http403" => new AiHttpException(403, "e", "m"), 
			"http404" => new AiHttpException(404, "e", "m"), 
			"config" => new AiConfigurationException("ApiKey", "m"), 
			"cancelled" => new AiCancelledException(), 
			"generic" => new AiGenericException("e", "m"), 
			_ => throw new ArgumentOutOfRangeException("kind", kind, "未知异常类型"), 
		};
		if (1 == 0)
		{
		}
		return result;
	}

	[Fact]
	public async Task 调用成功_只执行一次不重试()
	{
		ExponentialBackoffRetryPolicy policy = CreatePolicy();
		int calls = 0;
		Assert.Equal(42, await policy.ExecuteAsync(() =>
		{
			calls++;
			return Task.FromResult(42);
		}));
		Assert.Equal(1, calls);
	}

	[Fact]
	public async Task 可重试错误_重试后成功_立即停止重试()
	{
		ExponentialBackoffRetryPolicy policy = CreatePolicy(5);
		int calls = 0;
		Assert.Equal("ok", await policy.ExecuteAsync(() =>
		{
			calls++;
			if (calls == 1)
			{
				throw new AiHttpException(503, "unavailable", "boom");
			}
			return Task.FromResult("ok");
		}));
		Assert.Equal(2, calls);
	}

	[Fact]
	public async Task 持续失败_尝试次数等于MaxRetries并抛出最后一次异常()
	{
		ExponentialBackoffRetryPolicy policy = CreatePolicy();
		int calls = 0;
		AiHttpException ex = await Assert.ThrowsAsync<AiHttpException>(() => policy.ExecuteAsync<int>(() =>
		{
			calls++;
			throw new AiHttpException(500, "server_error", $"boom-{calls}");
		}));
		Assert.Equal(3, calls);
		Assert.Equal("boom-3", ex.Message);
	}

	[Theory]
	[InlineData(new object[] { "rate_limit" })]
	[InlineData(new object[] { "response" })]
	[InlineData(new object[] { "http_none" })]
	[InlineData(new object[] { "http408" })]
	[InlineData(new object[] { "http429" })]
	[InlineData(new object[] { "http500" })]
	[InlineData(new object[] { "http503" })]
	[InlineData(new object[] { "http504" })]
	public async Task 可恢复错误_会发生重试(string kind)
	{
		ExponentialBackoffRetryPolicy policy = CreatePolicy();
		int calls = 0;
		await Assert.ThrowsAnyAsync<AiException>(() => policy.ExecuteAsync<int>(() =>
		{
			calls++;
			throw BuildException(kind);
		}));
		Assert.True(calls >= 2, $"可恢复错误应触发重试，实际调用 {calls} 次");
	}

	[Theory]
	[InlineData(new object[] { "timeout" })]
	[InlineData(new object[] { "config" })]
	[InlineData(new object[] { "cancelled" })]
	[InlineData(new object[] { "generic" })]
	[InlineData(new object[] { "http400" })]
	[InlineData(new object[] { "http401" })]
	[InlineData(new object[] { "http403" })]
	[InlineData(new object[] { "http404" })]
	public async Task 不可恢复错误_只尝试一次立即抛出(string kind)
	{
		ExponentialBackoffRetryPolicy policy = CreatePolicy();
		int calls = 0;
		await Assert.ThrowsAnyAsync<AiException>(() => policy.ExecuteAsync<int>(() =>
		{
			calls++;
			throw BuildException(kind);
		}));
		Assert.Equal(1, calls);
	}

	[Fact]
	public async Task 显式开启RetryOnTimeout_超时仍可重试()
	{
		ExponentialBackoffRetryPolicy policy = CreatePolicy(3, 1, 5, retryOnTimeout: true);
		int calls = 0;
		await Assert.ThrowsAnyAsync<AiException>(() => policy.ExecuteAsync<int>(() =>
		{
			calls++;
			throw new AiTimeoutException(60, 1L);
		}));
		Assert.Equal(3, calls);
	}

	[Fact]
	public async Task 用户取消_不重试直接抛出()
	{
		ExponentialBackoffRetryPolicy policy = CreatePolicy();
		int calls = 0;
		await Assert.ThrowsAsync<OperationCanceledException>(() => policy.ExecuteAsync<int>(() =>
		{
			calls++;
			throw new OperationCanceledException();
		}));
		Assert.Equal(1, calls);
	}

	[Fact]
	public async Task 令牌已取消_不执行操作即抛出()
	{
		ExponentialBackoffRetryPolicy policy = CreatePolicy();
		int calls = 0;
		CancellationTokenSource cts = new CancellationTokenSource();
		try
		{
			cts.Cancel();
			await Assert.ThrowsAsync<OperationCanceledException>(() => policy.ExecuteAsync(() =>
			{
				calls++;
				return Task.FromResult(1);
			}, "op", cts.Token));
			Assert.Equal(0, calls);
		}
		finally
		{
			if (cts != null)
			{
				((IDisposable)cts).Dispose();
			}
		}
	}

	[Fact]
	public async Task 非AI异常_不重试原样抛出()
	{
		ExponentialBackoffRetryPolicy policy = CreatePolicy();
		int calls = 0;
		await Assert.ThrowsAsync<InvalidOperationException>(() => policy.ExecuteAsync<int>(() =>
		{
			calls++;
			throw new InvalidOperationException("boom");
		}));
		Assert.Equal(1, calls);
	}

	[Fact]
	public async Task 无返回值重载_成功只执行一次()
	{
		ExponentialBackoffRetryPolicy policy = CreatePolicy();
		int calls = 0;
		await policy.ExecuteAsync(() =>
		{
			calls++;
			return Task.CompletedTask;
		});
		Assert.Equal(1, calls);
	}

	[Fact]
	public async Task 无返回值重载_可重试错误会重试()
	{
		ExponentialBackoffRetryPolicy policy = CreatePolicy();
		int calls = 0;
		await policy.ExecuteAsync(() =>
		{
			calls++;
			if (calls < 2)
			{
				throw new AiHttpException(503, "unavailable", "boom");
			}
			return Task.CompletedTask;
		});
		Assert.Equal(2, calls);
	}

	[Theory]
	[InlineData(new object[] { "timeout", false })]
	[InlineData(new object[] { "rate_limit", true })]
	[InlineData(new object[] { "response", true })]
	[InlineData(new object[] { "http_none", true })]
	[InlineData(new object[] { "http500", true })]
	[InlineData(new object[] { "http503", true })]
	[InlineData(new object[] { "http408", true })]
	[InlineData(new object[] { "http429", true })]
	[InlineData(new object[] { "config", false })]
	[InlineData(new object[] { "cancelled", false })]
	[InlineData(new object[] { "http400", false })]
	[InlineData(new object[] { "http401", false })]
	[InlineData(new object[] { "http404", false })]
	[InlineData(new object[] { "generic", false })]
	public void ShouldRetry_异常分类判定(string kind, bool expected)
	{
		AiException ex = BuildException(kind);
		Assert.Equal(expected, (bool)ShouldRetryMethod.Invoke(CreatePolicy(), new object[1] { ex }));
	}

	[Fact]
	public void 退避延迟_首次尝试为初始延迟并落在抖动区间内()
	{
		ExponentialBackoffRetryPolicy policy = CreatePolicy(3, 100, 30000);
		int actual = InvokeCalculateDelay(policy, new AiTimeoutException(60, 1L), 1);
		Assert.InRange(actual, 100, 125);
	}

	[Fact]
	public void 退避延迟_高尝试次数被最大延迟截断且仍在抖动区间内()
	{
		ExponentialBackoffRetryPolicy policy = CreatePolicy(3, 1000, 4000);
		int actual = InvokeCalculateDelay(policy, new AiTimeoutException(60, 1L), 10);
		Assert.InRange(actual, 3000, 5000);
	}

	[Fact]
	public void 退避延迟_限流带RetryAfter时优先使用响应头()
	{
		ExponentialBackoffRetryPolicy policy = CreatePolicy(3, 100, 30000);
		int actual = InvokeCalculateDelay(policy, new AiRateLimitException("限流", 5), 1);
		Assert.Equal(5000, actual);
	}

	[Fact]
	public void 退避延迟_RetryAfter超过上限时被截断()
	{
		ExponentialBackoffRetryPolicy policy = CreatePolicy(3, 100, 30000);
		int actual = InvokeCalculateDelay(policy, new AiRateLimitException("限流", 600), 1);
		Assert.Equal(30000, actual);
	}

	[Fact]
	public void 退避延迟_限流无RetryAfter时退化为指数退避()
	{
		ExponentialBackoffRetryPolicy policy = CreatePolicy(3, 100, 30000);
		int actual = InvokeCalculateDelay(policy, new AiRateLimitException("限流"), 1);
		Assert.InRange(actual, 100, 125);
	}

	[Fact]
	public async Task NoRetryPolicy_成功返回结果()
	{
		NoRetryPolicy policy = new NoRetryPolicy(Mock.Of<ILogger<NoRetryPolicy>>());
		Assert.Equal("ok", await policy.ExecuteAsync(() => Task.FromResult("ok")));
	}

	[Fact]
	public async Task NoRetryPolicy_失败也不重试()
	{
		NoRetryPolicy policy = new NoRetryPolicy(Mock.Of<ILogger<NoRetryPolicy>>());
		int calls = 0;
		await Assert.ThrowsAsync<AiTimeoutException>(() => policy.ExecuteAsync<int>(() =>
		{
			calls++;
			throw new AiTimeoutException(60, 1L);
		}));
		Assert.Equal(1, calls);
	}

	[Fact]
	public async Task NoRetryPolicy_无返回值重载_只执行一次()
	{
		NoRetryPolicy policy = new NoRetryPolicy(Mock.Of<ILogger<NoRetryPolicy>>());
		int calls = 0;
		await policy.ExecuteAsync(() =>
		{
			calls++;
			return Task.CompletedTask;
		});
		Assert.Equal(1, calls);
	}

	[Theory]
	[InlineData(new object[] { 0, 500, 30000 })]
	[InlineData(new object[] { -1, 500, 30000 })]
	[InlineData(new object[] { 3, 50, 30000 })]
	[InlineData(new object[] { 3, 500, 100 })]
	public void 重试配置校验_非法参数抛参数越界异常(int maxRetries, int initialDelayMs, int maxDelayMs)
	{
		ExponentialBackoffOptions options = new ExponentialBackoffOptions
		{
			MaxRetries = maxRetries,
			InitialDelayMs = initialDelayMs,
			MaxDelayMs = maxDelayMs
		};
		Assert.Throws<ArgumentOutOfRangeException>(() =>
		{
			options.Validate();
		});
	}

	[Fact]
	public void 重试配置校验_默认值与边界合法值不抛异常()
	{
		new ExponentialBackoffOptions().Validate();
		ExponentialBackoffOptions exponentialBackoffOptions = new ExponentialBackoffOptions();
		exponentialBackoffOptions.MaxRetries = 1;
		exponentialBackoffOptions.InitialDelayMs = 100;
		exponentialBackoffOptions.MaxDelayMs = 100;
		exponentialBackoffOptions.Validate();
	}
}
