using Xunit;
using ZR.Mall.Common;
using ZR.Mall.Model;

namespace ZR.Tests;

public class DeliveryValidatorTests
{
	[Fact]
	public void 物流公司为空_应拒绝并提示选择()
	{
		Assert.Equal("请选择物流公司", DeliveryValidator.Validate(null, "SF123456"));
		Assert.Equal("请选择物流公司", DeliveryValidator.Validate("", "SF123456"));
		Assert.Equal("请选择物流公司", DeliveryValidator.Validate("   ", "SF123456"));
	}

	[Fact]
	public void 物流公司超长_应拒绝()
	{
		string deliveryCompany = new string('中', 51);
		Assert.Equal("物流公司名称过长", DeliveryValidator.Validate(deliveryCompany, "SF123456"));
	}

	[Fact]
	public void 物流公司恰好等于列宽上限_应通过()
	{
		string deliveryCompany = new string('A', 50);
		Assert.Null(DeliveryValidator.Validate(deliveryCompany, "SF123456"));
	}

	[Fact]
	public void 物流单号为空_应拒绝()
	{
		Assert.Equal("请输入物流单号", DeliveryValidator.Validate("顺丰速运", null));
		Assert.Equal("请输入物流单号", DeliveryValidator.Validate("顺丰速运", "  "));
	}

	[Theory]
	[InlineData(new object[] { "SF1234567890" })]
	[InlineData(new object[] { "YT-1234-5678-9012" })]
	[InlineData(new object[] { "123456" })]
	[InlineData(new object[] { "1234567890123456789012345678901234567890" })]
	public void 合法物流单号_应通过(string no)
	{
		Assert.Null(DeliveryValidator.Validate("顺丰速运", no));
	}

	[Fact]
	public void 物流单号短于下限_应拒绝()
	{
		Assert.Equal($"物流单号长度一般为 {6}-{40} 位", DeliveryValidator.Validate("顺丰速运", "12345"));
	}

	[Fact]
	public void 物流单号超长_应拒绝()
	{
		string deliveryNo = new string('1', 41);
		Assert.Equal($"物流单号长度一般为 {6}-{40} 位", DeliveryValidator.Validate("顺丰速运", deliveryNo));
	}

	[Theory]
	[InlineData(new object[] { "SF 123456" })]
	[InlineData(new object[] { "SF123456\n7890" })]
	[InlineData(new object[] { "顺丰123456" })]
	[InlineData(new object[] { "SF'123456" })]
	[InlineData(new object[] { "SF\"123456" })]
	[InlineData(new object[] { "SF_123456" })]
	public void 物流单号含非法字符_应拒绝(string no)
	{
		Assert.Equal("物流单号只能包含字母、数字和短横线", DeliveryValidator.Validate("顺丰速运", no));
	}

	[Fact]
	public void 公司与单号同时非法_应先报公司()
	{
		Assert.Equal("请选择物流公司", DeliveryValidator.Validate(null, "非法 单号"));
	}

	private static AddressSnapshot AddrMissing(string missing)
	{
		return new AddressSnapshot
		{
			UserName = ((missing == "userName") ? null : "张三"),
			Phone = ((missing == "phone") ? null : "13800000000"),
			Province = ((missing == "province") ? null : "广东省"),
			City = "深圳市",
			District = "南山区",
			DetailAddress = ((missing == "detail") ? null : "科技园路 1 号")
		};
	}

	[Fact]
	public void 收货信息完整_应通过()
	{
		Assert.True(DeliveryValidator.IsAddressComplete(AddrMissing(null)));
	}

	[Fact]
	public void 收货地址为null_应判定不完整()
	{
		Assert.False(DeliveryValidator.IsAddressComplete(null));
	}

	[Fact]
	public void 收货地址是字段全空的空对象_应判定不完整()
	{
		Assert.False(DeliveryValidator.IsAddressComplete(new AddressSnapshot()));
	}

	[Theory]
	[InlineData(new object[] { "userName" })]
	[InlineData(new object[] { "phone" })]
	[InlineData(new object[] { "province" })]
	[InlineData(new object[] { "detail" })]
	public void 收货信息缺任一必填项_应判定不完整(string missing)
	{
		Assert.False(DeliveryValidator.IsAddressComplete(AddrMissing(missing)));
	}

	[Fact]
	public void 收货信息含空白字符_应判定不完整()
	{
		AddressSnapshot addressSnapshot = AddrMissing(null);
		addressSnapshot.UserName = "   ";
		Assert.False(DeliveryValidator.IsAddressComplete(addressSnapshot));
	}

	[Fact]
	public void 收货信息缺少市与区县_仍算完整()
	{
		AddressSnapshot address = new AddressSnapshot
		{
			UserName = "张三",
			Phone = "13800000000",
			Province = "上海市",
			City = "上海市",
			District = null,
			DetailAddress = "浦东新区世纪大道 1 号"
		};
		Assert.True(DeliveryValidator.IsAddressComplete(address));
	}
}
