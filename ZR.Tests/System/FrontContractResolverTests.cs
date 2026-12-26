using System;
using Infrastructure;
using Infrastructure.Controllers;
using Microsoft.AspNetCore.Mvc;
using Newtonsoft.Json;
using Newtonsoft.Json.Serialization;
using Xunit;
using ZR.Mall.Model;
using ZR.Mall.Model.Dto;
using ZR.ServiceCore.Serialization;

namespace ZR.Tests;

public class FrontContractResolverTests
{
	private class TestController : BaseController
	{
		public IActionResult Success(object data)
		{
			return SUCCESS(data);
		}
	}

	private static string Serialize(object value)
	{
		return JsonConvert.SerializeObject(value, new JsonSerializerSettings
		{
			DateFormatString = "yyyy-MM-dd HH:mm:ss",
			ContractResolver = new FrontContractResolver()
		});
	}

	private static ProductDto SampleProduct()
	{
		return new ProductDto
		{
			ProductId = 1L,
			ProductName = "测试商品",
			Create_by = "creator",
			Create_time = new DateTime(2026, 9, 28, 20, 2, 41),
			Update_by = "updater",
			Update_time = new DateTime(2026, 10, 2, 19, 36, 6),
			Remark = "内部备注"
		};
	}

	[Fact]
	public void 应移除SysBase的审计字段()
	{
		string actualString = Serialize(SampleProduct());
		Assert.DoesNotContain("createBy", actualString);
		Assert.DoesNotContain("createTime", actualString);
		Assert.DoesNotContain("updateBy", actualString);
		Assert.DoesNotContain("updateTime", actualString);
		Assert.DoesNotContain("remark", actualString);
		Assert.DoesNotContain("creator", actualString);
		Assert.DoesNotContain("updater", actualString);
		Assert.Contains("\"productId\":1", actualString);
		Assert.Contains("测试商品", actualString);
	}

	[Fact]
	public void 应保留实体自己声明的同名字段()
	{
		OMSOrder value = new OMSOrder
		{
			OrderNo = "NO20261002001",
			CreateTime = new DateTime(2026, 10, 2, 10, 0, 0)
		};
		string actualString = Serialize(value);
		Assert.Contains("createTime", actualString);
		Assert.Contains("2026-10-02 10:00:00", actualString);
		Assert.Contains("NO20261002001", actualString);
	}

	[Fact]
	public void 应保持驼峰命名()
	{
		string actualString = Serialize(new ProductDto
		{
			ProductId = 7L,
			ProductName = "X"
		});
		Assert.Contains("\"productName\"", actualString);
		Assert.DoesNotContain("\"ProductName\"", actualString);
	}

	private static string ContentOf(IActionResult result)
	{
		return ((ContentResult)result).Content;
	}

	[Fact]
	public void SUCCESS响应的审计字段应由App上的契约解析器决定()
	{
		IContractResolver responseContractResolver = App.ResponseContractResolver;
		try
		{
			App.ResponseContractResolver = null;
			string actualString = ContentOf(new TestController().Success(SampleProduct()));
			Assert.Contains("createBy", actualString);
			Assert.Contains("updateTime", actualString);
			App.ResponseContractResolver = new FrontContractResolver();
			string actualString2 = ContentOf(new TestController().Success(SampleProduct()));
			Assert.DoesNotContain("createBy", actualString2);
			Assert.DoesNotContain("createTime", actualString2);
			Assert.DoesNotContain("updateTime", actualString2);
			Assert.DoesNotContain("remark", actualString2);
			Assert.Contains("productId", actualString2);
			Assert.Contains("测试商品", actualString2);
		}
		finally
		{
			App.ResponseContractResolver = responseContractResolver;
		}
	}
}
