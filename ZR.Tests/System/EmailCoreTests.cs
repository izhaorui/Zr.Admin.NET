using System.Collections.Generic;
using System.Threading.Tasks;
using Infrastructure.Model;
using Microsoft.Extensions.Options;
using Xunit;
using ZR.Common.Email;
using ZR.ServiceCore.Email;

namespace ZR.Tests;

public class EmailCoreTests
{
	[Fact]
	public void 模板渲染_替换占位符并编码HTML()
	{
		string actualString = EmailTemplateRenderer.RenderHtml("<p>{{name}}</p>{{missing}}", new Dictionary<string, object> { ["name"] = "<b>张三</b>\n第二行" });
		Assert.Contains("&lt;b&gt;张三&lt;/b&gt;", actualString);
		Assert.Contains("<br/>", actualString);
		Assert.Contains("{{missing}}", actualString);
	}

	[Fact]
	public void 模板渲染_主题不做HTML编码()
	{
		string actual = EmailTemplateRenderer.Render("{{subject}}", new Dictionary<string, object> { ["subject"] = "A & B" }, htmlEncode: false);
		Assert.Equal("A & B", actual);
	}

	[Fact]
	public void 地址工具_拆分去重并按逗号合并()
	{
		List<string> list = EmailTextUtil.SplitList("a@b.com, A@B.com; c@d.com");
		Assert.Equal(2, list.Count);
		Assert.Contains("a@b.com", (IEnumerable<string>)list);
		Assert.Contains("c@d.com", (IEnumerable<string>)list);
		Assert.Equal("a@b.com,c@d.com", EmailTextUtil.JoinList(list));
	}

	[Fact]
	public void 发件配置_按名称匹配并回退第一条()
	{
		List<MailOptions> options = new List<MailOptions>
		{
			new MailOptions
			{
				FromName = "system",
				FromEmail = "a@b.com",
				MaxRetryCount = 2
			},
			new MailOptions
			{
				FromName = "alert",
				FromEmail = "c@d.com",
				MaxRetryCount = 5
			}
		};
		Assert.Equal("c@d.com", EmailOptionsResolver.Resolve(options, " ALERT ")?.FromEmail);
		Assert.Equal("a@b.com", EmailOptionsResolver.Resolve(options, "unknown")?.FromEmail);
		Assert.Equal(5, EmailOptionsResolver.ResolveMaxRetry(options, "alert"));
		Assert.Equal(5, EmailOptionsResolver.ResolveGlobalMaxRetry(options));
	}

	[Fact]
	public async Task 发送器_未启用真实发送_返回模拟成功()
	{
		SmtpEmailSender sender = CreateSender(new MailOptions
		{
			FromName = "system",
			FromEmail = "from@test.com",
			Enabled = false
		});
		EmailSendResult result = await sender.SendAsync(new EmailMessage
		{
			To = new List<string> { "to@test.com" },
			Subject = "subject",
			TextBody = "body"
		});
		Assert.True(result.Success);
		Assert.True(result.Simulated);
	}

	[Fact]
	public async Task 发送器_未配置发件邮箱_返回NO_CONFIG()
	{
		SmtpEmailSender sender = new SmtpEmailSender(Options.Create(new OptionsSetting
		{
			MailOptions = new List<MailOptions>()
		}));
		EmailSendResult result = await sender.SendAsync(new EmailMessage
		{
			To = new List<string> { "to@test.com" },
			Subject = "subject",
			TextBody = "body"
		});
		Assert.False(result.Success);
		Assert.Equal("NO_CONFIG", result.ErrorCode);
	}

	[Fact]
	public async Task 发送器_非法收件人_返回INVALID_ADDRESS()
	{
		SmtpEmailSender sender = CreateSender(new MailOptions
		{
			FromName = "system",
			FromEmail = "from@test.com",
			Enabled = false
		});
		EmailSendResult result = await sender.SendAsync(new EmailMessage
		{
			To = new List<string> { "not-an-email" },
			Subject = "subject",
			TextBody = "body"
		});
		Assert.False(result.Success);
		Assert.Equal("INVALID_ADDRESS", result.ErrorCode);
	}

	private static SmtpEmailSender CreateSender(MailOptions mailOptions)
	{
		return new SmtpEmailSender(Options.Create(new OptionsSetting
		{
			MailOptions = new List<MailOptions> { mailOptions }
		}));
	}
}
