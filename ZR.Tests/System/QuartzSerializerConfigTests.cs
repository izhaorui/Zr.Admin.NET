using System;
using System.Collections.Specialized;
using System.IO;
using System.Threading.Tasks;
using Microsoft.Extensions.Configuration;
using Quartz;
using Quartz.Impl;
using Xunit;

namespace ZR.Tests;

public class QuartzSerializerConfigTests
{
	[Fact]
	public void Quartz序列化器_不使用有歧义的json别名()
	{
		string text = LoadSerializerType();
		Assert.False(string.IsNullOrWhiteSpace(text), "quartz.serializer.type 未配置");
		Assert.False(string.Equals(text, "json", StringComparison.OrdinalIgnoreCase), "quartz.serializer.type 不应写 json：Quartz 3.18 起该值有歧义并会在启动时告警");
	}

	[Fact]
	public async Task Quartz序列化器_可被调度器实际加载()
	{
		NameValueCollection config = new NameValueCollection
		{
			["quartz.scheduler.instanceName"] = "zr-serializer-test-" + Guid.NewGuid().ToString("N"),
			["quartz.threadPool.threadCount"] = "1",
			["quartz.jobStore.type"] = "Quartz.Simpl.RAMJobStore, Quartz",
			["quartz.serializer.type"] = LoadSerializerType()
		};
		StdSchedulerFactory factory = new StdSchedulerFactory(config);
		IScheduler scheduler = await factory.GetScheduler();
		try
		{
			Assert.NotNull(scheduler);
		}
		finally
		{
			if (scheduler != null)
			{
				await scheduler.Shutdown(waitForJobsToComplete: false);
			}
		}
	}

	private static string LoadSerializerType()
	{
		string text = FindRepoFile(Path.Combine("ZR.Admin.WebApi", "appsettings.json"));
		Assert.False(string.IsNullOrWhiteSpace(text), "未找到 ZR.Admin.WebApi/appsettings.json");
		IConfigurationRoot configurationRoot = new ConfigurationBuilder().AddJsonFile(text, optional: false, reloadOnChange: false).Build();
		return configurationRoot["Quartz:quartz.serializer.type"];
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
