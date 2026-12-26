using System;
using System.Collections.Generic;
using Microsoft.Extensions.Logging;
using Xunit;

namespace ZR.Tests;

public class AiLogInterpolationTests
{
	private sealed class CaptureLoggerProvider : ILoggerProvider, IDisposable
	{
		private sealed class CaptureLogger : ILogger
		{
			private readonly CaptureLoggerProvider _owner;

			public CaptureLogger(CaptureLoggerProvider owner)
			{
				_owner = owner;
			}

			public IDisposable BeginScope<TState>(TState state)
			{
				return null;
			}

			public bool IsEnabled(LogLevel logLevel)
			{
				return true;
			}

			public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception exception, Func<TState, Exception, string> formatter)
			{
				_owner.Messages.Add(formatter(state, exception));
			}
		}

		public readonly List<string> Messages = new List<string>();

		public ILogger CreateLogger(string categoryName)
		{
			return new CaptureLogger(this);
		}

		public void Dispose()
		{
		}
	}

	[Fact]
	public void 插值消息里的JSON花括号_无args时原样输出()
	{
		CaptureLoggerProvider sink = new CaptureLoggerProvider();
		ILogger logger = LoggerFactory.Create((ILoggingBuilder b) =>
		{
			b.AddProvider(sink);
		}).CreateLogger("probe");
		string text = "{\"error\":{\"message\":\"quota\"}}";
		string text2 = "{\"startDate\":\"2026-10-01\"}";
		logger.LogWarning("AI 请求失败 body=" + text + " model=gpt-4o-mini");
		logger.LogInformation("AI 工具调用请求 tool=query args=" + text2);
		Assert.Equal(2, sink.Messages.Count);
		Assert.Equal("AI 请求失败 body=" + text + " model=gpt-4o-mini", sink.Messages[0]);
		Assert.Equal("AI 工具调用请求 tool=query args=" + text2, sink.Messages[1]);
	}
}
