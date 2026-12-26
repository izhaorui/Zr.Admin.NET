using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Xunit;
using ZR.ServiceCore.Sms;
using ZR.Workflow.Service.Engine;

namespace ZR.Tests;

public class WfSmsNotifierTests
{
	private sealed class FakeSmsSender : ISmsSender
	{
		public List<SmsMessage> Messages { get; } = new List<SmsMessage>();

		public SmsSendResult Result { get; set; } = new SmsSendResult
		{
			Success = true
		};

		public Exception Exception { get; set; }

		public SmsSendResult Send(SmsMessage message)
		{
			Messages.Add(message);
			if (Exception != null)
			{
				throw Exception;
			}
			return Result;
		}

		public Task<SmsSendResult> SendAsync(SmsMessage message)
		{
			return Task.FromResult(Send(message));
		}
	}

	[Fact]
	public async Task SendAsync_TemplateConfigured_SendsMessageWithContent()
	{
		FakeSmsSender sender = new FakeSmsSender
		{
			Result = new SmsSendResult
			{
				Success = true
			}
		};
		WfSmsNotifier notifier = new WfSmsNotifier(sender);
		await notifier.SendAsync(1L, "13800000000", "SMS_001", "寰呭姙鎻愰啋");
		Assert.Single(sender.Messages);
		SmsMessage msg = sender.Messages[0];
		Assert.Equal("13800000000", msg.PhoneNum);
		Assert.Equal("SMS_001", msg.TemplateCode);
		Assert.Equal("寰呭姙鎻愰啋", msg.TemplateParams["content"]);
		Assert.Equal(6, msg.SendType);
	}

	[Fact]
	public async Task SendAsync_TemplateMissing_SkipsSending()
	{
		FakeSmsSender sender = new FakeSmsSender();
		WfSmsNotifier notifier = new WfSmsNotifier(sender);
		await notifier.SendAsync(1L, "13800000000", "  ", "寰呭姙鎻愰啋");
		Assert.Empty(sender.Messages);
	}

	[Fact]
	public async Task SendAsync_SenderThrows_DoesNotPropagate()
	{
		FakeSmsSender sender = new FakeSmsSender
		{
			Exception = new InvalidOperationException("boom")
		};
		WfSmsNotifier notifier = new WfSmsNotifier(sender);
		Assert.Null(await Record.ExceptionAsync(() => notifier.SendAsync(1L, "13800000000", "SMS_001", "寰呭姙鎻愰啋")));
		Assert.Single(sender.Messages);
	}

	[Fact]
	public async Task SendAsync_SenderReturnsFailure_DoesNotPropagate()
	{
		FakeSmsSender sender = new FakeSmsSender
		{
			Result = new SmsSendResult
			{
				Success = false,
				ErrorCode = "E1",
				ErrorMsg = "fail"
			}
		};
		WfSmsNotifier notifier = new WfSmsNotifier(sender);
		Assert.Null(await Record.ExceptionAsync(() => notifier.SendAsync(1L, "13800000000", "SMS_001", "寰呭姙鎻愰啋")));
		Assert.Single(sender.Messages);
	}

	[Fact]
	public async Task Enqueue_SenderThrows_BackgroundFailureIsContained()
	{
		FakeSmsSender sender = new FakeSmsSender
		{
			Exception = new InvalidOperationException("boom")
		};
		WfSmsNotifier notifier = new WfSmsNotifier(sender);
		notifier.Enqueue(1L, "13800000000", "SMS_001", "寰呭姙鎻愰啋");
		await WaitUntilAsync(() => sender.Messages.Count == 1);
		Assert.Single(sender.Messages);
	}

	[Fact]
	public async Task Enqueue_TemplateConfigured_SendsInBackground()
	{
		FakeSmsSender sender = new FakeSmsSender
		{
			Result = new SmsSendResult
			{
				Success = true
			}
		};
		WfSmsNotifier notifier = new WfSmsNotifier(sender);
		notifier.Enqueue(1L, "13800000000", "SMS_001", "寰呭姙鎻愰啋");
		await WaitUntilAsync(() => sender.Messages.Count == 1);
		Assert.Equal("SMS_001", sender.Messages[0].TemplateCode);
	}

	private static async Task WaitUntilAsync(Func<bool> condition, int timeoutMs = 3000)
	{
		DateTime deadline = DateTime.UtcNow.AddMilliseconds(timeoutMs);
		while (!condition() && DateTime.UtcNow < deadline)
		{
			await Task.Delay(10);
		}
	}
}
