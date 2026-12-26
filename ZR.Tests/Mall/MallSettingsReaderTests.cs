using System.Collections.Generic;
using Infrastructure;
using Microsoft.Extensions.Configuration;
using Xunit;
using ZR.Mall.Common;

namespace ZR.Tests;

[Collection("WfTests")]
public class MallSettingsReaderTests
{
	private static void SetConfig(Dictionary<string, string> settings)
	{
		InternalApp.Configuration = new ConfigurationBuilder().AddInMemoryCollection(settings ?? new Dictionary<string, string>()).Build();
	}

	[Fact]
	public void 模拟支付开关_未配置时默认关闭()
	{
		SetConfig(null);
		Assert.False(MallSettingsReader.AllowMockPay());
	}

	[Fact]
	public void 模拟支付开关_显式开启时放行()
	{
		SetConfig(new Dictionary<string, string> { { "MallSettings:AllowMockPay", "True" } });
		Assert.True(MallSettingsReader.AllowMockPay());
	}

	[Fact]
	public void 模拟支付开关_非法值一律视为关闭()
	{
		string[] array = new string[5] { "1", "yes", "abc", "", " " };
		foreach (string value in array)
		{
			SetConfig(new Dictionary<string, string> { { "MallSettings:AllowMockPay", value } });
			Assert.False(MallSettingsReader.AllowMockPay());
		}
	}

	[Fact]
	public void 超时关单分钟数_未配置或非法时按30()
	{
		SetConfig(null);
		Assert.Equal(30, MallSettingsReader.ClosePendingMinutes());
		string[] array = new string[4] { "0", "-5", "abc", "" };
		foreach (string value in array)
		{
			SetConfig(new Dictionary<string, string> { { "MallSettings:ClosePendingMinutes", value } });
			Assert.Equal(30, MallSettingsReader.ClosePendingMinutes());
		}
	}

	[Fact]
	public void 超时关单分钟数_配置正数时生效()
	{
		SetConfig(new Dictionary<string, string> { { "MallSettings:ClosePendingMinutes", "15" } });
		Assert.Equal(15, MallSettingsReader.ClosePendingMinutes());
	}

	[Fact]
	public void 超时关单批量大小_未配置或非法时按500()
	{
		SetConfig(null);
		Assert.Equal(500, MallSettingsReader.ClosePendingBatchSize());
		string[] array = new string[3] { "0", "-1", "abc" };
		foreach (string value in array)
		{
			SetConfig(new Dictionary<string, string> { { "MallSettings:ClosePendingBatchSize", value } });
			Assert.Equal(500, MallSettingsReader.ClosePendingBatchSize());
		}
	}

	[Fact]
	public void 超时关单批量大小_配置正数时生效()
	{
		SetConfig(new Dictionary<string, string> { { "MallSettings:ClosePendingBatchSize", "2" } });
		Assert.Equal(2, MallSettingsReader.ClosePendingBatchSize());
	}

	[Fact]
	public void 待发货导出上限_未配置或非法时按50000()
	{
		SetConfig(null);
		Assert.Equal(50000, MallSettingsReader.WaitDeliveryExportLimit());
		string[] array = new string[3] { "0", "-100", "abc" };
		foreach (string value in array)
		{
			SetConfig(new Dictionary<string, string> { { "MallSettings:WaitDeliveryExportLimit", value } });
			Assert.Equal(50000, MallSettingsReader.WaitDeliveryExportLimit());
		}
	}

	[Fact]
	public void 待发货导出上限_配置正数时生效()
	{
		SetConfig(new Dictionary<string, string> { { "MallSettings:WaitDeliveryExportLimit", "100" } });
		Assert.Equal(100, MallSettingsReader.WaitDeliveryExportLimit());
	}
}
