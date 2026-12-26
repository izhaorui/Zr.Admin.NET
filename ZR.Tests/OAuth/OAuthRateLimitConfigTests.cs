using System;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using AspNetCoreRateLimit;
using Microsoft.Extensions.Configuration;
using Xunit;

namespace ZR.Tests;

public class OAuthRateLimitConfigTests
{
	[Theory]
	[InlineData(new object[] { "*:/oauth/authorize", "get:/oauth/authorize" })]
	[InlineData(new object[] { "*:/oauth/bind/authorize", "get:/oauth/bind/authorize" })]
	[InlineData(new object[] { "*:/oauth/state", "post:/oauth/state" })]
	[InlineData(new object[] { "*:/oauth/callback", "get:/oauth/callback" })]
	public void OAuth匿名入口_都配置了端点级限流(string expectedEndpoint, string requestEndpoint)
	{
		ClientRateLimitOptions clientRateLimitOptions = LoadClientRateLimitOptions();
		Assert.True(clientRateLimitOptions.EnableEndpointRateLimiting, "未开启端点级限流时 GeneralRules 不会生效");
		RateLimitRule rateLimitRule = clientRateLimitOptions.GeneralRules.FirstOrDefault((RateLimitRule x) => x.Endpoint == expectedEndpoint);
		Assert.NotNull(rateLimitRule);
		Assert.True(rateLimitRule.Limit > 0.0, expectedEndpoint + " 的 Limit 必须为正数");
		Assert.False(string.IsNullOrWhiteSpace(rateLimitRule.Period), expectedEndpoint + " 的 Period 未配置");
		Assert.Matches(new Regex(rateLimitRule.Endpoint.Replace("*", ".*")), requestEndpoint);
	}

	[Fact]
	public void 预发state_限流额度与网页授权一致()
	{
		ClientRateLimitOptions clientRateLimitOptions = LoadClientRateLimitOptions();
		RateLimitRule rateLimitRule = clientRateLimitOptions.GeneralRules.Single((RateLimitRule x) => x.Endpoint == "*:/oauth/state");
		RateLimitRule rateLimitRule2 = clientRateLimitOptions.GeneralRules.Single((RateLimitRule x) => x.Endpoint == "*:/oauth/authorize");
		Assert.Equal(rateLimitRule2.Period, rateLimitRule.Period);
		Assert.Equal(rateLimitRule2.Limit, rateLimitRule.Limit);
	}

	private static ClientRateLimitOptions LoadClientRateLimitOptions()
	{
		string text = FindRepoFile(Path.Combine("ZR.Admin.WebApi", "iprate.json"));
		Assert.False(string.IsNullOrWhiteSpace(text), "未找到 ZR.Admin.WebApi/iprate.json");
		IConfigurationRoot configurationRoot = new ConfigurationBuilder().AddJsonFile(text, optional: false, reloadOnChange: false).Build();
		ClientRateLimitOptions clientRateLimitOptions = new ClientRateLimitOptions();
		configurationRoot.GetSection("ClientRateLimiting").Bind(clientRateLimitOptions);
		return clientRateLimitOptions;
	}

	private static string FindRepoFile(string relativePath)
	{
		for (DirectoryInfo directoryInfo = new DirectoryInfo(AppContext.BaseDirectory); directoryInfo != null; directoryInfo = directoryInfo.Parent)
		{
			string text = Path.Combine(directoryInfo.FullName, relativePath);
			if (File.Exists(text))
			{
				return text;
			}
		}
		return null;
	}
}
