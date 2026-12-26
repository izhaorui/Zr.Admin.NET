using System.Collections.Generic;
using Xunit;
using ZR.Mall.Common;
using ZR.Mall.Model;

namespace ZR.Tests;

public class OrderFormValueHelperTests
{
	[Fact]
	public void 手机号类型_应打码中间四位()
	{
		Assert.Equal("138****8000", OrderFormValueHelper.MaskAll("phone", "13800008000"));
	}

	[Fact]
	public void 邮箱类型_应打码()
	{
		string actualString = OrderFormValueHelper.MaskAll("email", "zhangsan@example.com");
		Assert.DoesNotContain("zhangsan", actualString);
		Assert.Contains("@", actualString);
	}

	[Fact]
	public void 文本类型里的身份证_应打码()
	{
		string actualString = OrderFormValueHelper.MaskAll("text", "身份证110101199001011234");
		Assert.DoesNotContain("110101199001011234", actualString);
		Assert.Contains("*", actualString);
	}

	[Fact]
	public void 文本类型里的银行卡_应打码()
	{
		string actualString = OrderFormValueHelper.MaskAll("textarea", "6222021234567890123");
		Assert.DoesNotContain("6222021234567890123", actualString);
		Assert.Contains("*", actualString);
	}

	[Theory]
	[InlineData(new object[] { "text", "充值 100元" })]
	[InlineData(new object[] { "textarea", "预约金额 200元" })]
	[InlineData(new object[] { "number", "500" })]
	[InlineData(new object[] { "text", "订单备注：麻烦尽快发货，谢谢" })]
	public void 金额与普通文本_应原样保留(string type, string value)
	{
		Assert.Equal(value, OrderFormValueHelper.MaskAll(type, value));
	}

	[Fact]
	public void 类型未收录_按文本处理且不报错()
	{
		Assert.Equal("正常内容", OrderFormValueHelper.MaskAll("brandNewType", "正常内容"));
	}

	[Fact]
	public void 空值与空白_应原样返回不抛异常()
	{
		Assert.Null(OrderFormValueHelper.MaskAll("phone", null));
		Assert.Equal("", OrderFormValueHelper.MaskAll("phone", ""));
		Assert.Equal("   ", OrderFormValueHelper.MaskAll("text", "   "));
	}

	[Fact]
	public void 敏感字段_展示时打码()
	{
		List<OMSOrderItem> list = new List<OMSOrderItem>
		{
			new OMSOrderItem
			{
				OrderId = 1L,
				FormValues = new List<OrderFormValue>
				{
					new OrderFormValue
					{
						Field = "phone",
						Label = "接收手机号",
						Type = "phone",
						Sensitive = true,
						Value = "13800008000"
					}
				}
			}
		};
		OrderFormValueHelper.ApplyDisplayPolicy(list);
		Assert.Equal("138****8000", list[0].FormValues[0].Value);
	}

	[Fact]
	public void 非敏感字段_展示时原样保留()
	{
		List<OMSOrderItem> list = new List<OMSOrderItem>
		{
			new OMSOrderItem
			{
				OrderId = 1L,
				FormValues = new List<OrderFormValue>
				{
					new OrderFormValue
					{
						Field = "account",
						Label = "接收账号",
						Type = "text",
						Sensitive = false,
						Value = "zhangsan_abc"
					}
				}
			}
		};
		OrderFormValueHelper.ApplyDisplayPolicy(list);
		Assert.Equal("zhangsan_abc", list[0].FormValues[0].Value);
	}

	[Fact]
	public void 非敏感字段但值像身份证_仍打码()
	{
		List<OMSOrderItem> list = new List<OMSOrderItem>
		{
			new OMSOrderItem
			{
				OrderId = 1L,
				FormValues = new List<OrderFormValue>
				{
					new OrderFormValue
					{
						Field = "idcard",
						Label = "身份证",
						Type = "text",
						Sensitive = false,
						Value = "110101199001011234"
					}
				}
			}
		};
		OrderFormValueHelper.ApplyDisplayPolicy(list);
		Assert.DoesNotContain("110101199001011234", list[0].FormValues[0].Value);
	}

	[Fact]
	public void 列表清空_应把表单值置空但保留订单项()
	{
		List<OMSOrderItem> list = new List<OMSOrderItem>
		{
			new OMSOrderItem
			{
				OrderId = 1L,
				FormValues = new List<OrderFormValue>
				{
					new OrderFormValue
					{
						Field = "phone",
						Value = "13800008000"
					}
				}
			}
		};
		OrderFormValueHelper.ClearItems(list);
		Assert.Single(list);
		Assert.Empty(list[0].FormValues);
	}

	[Fact]
	public void 列表清空_传入null不抛异常()
	{
		OrderFormValueHelper.ClearItems((IEnumerable<OMSOrderItem>)null);
		OrderFormValueHelper.ApplyDisplayPolicy(null);
	}

	[Fact]
	public void 揭示敏感字段_只返回敏感项且为明文()
	{
		List<OrderFormValue> values = new List<OrderFormValue>
		{
			new OrderFormValue
			{
				Field = "phone",
				Label = "接收手机号",
				Type = "phone",
				Sensitive = true,
				Value = "13800008000"
			},
			new OrderFormValue
			{
				Field = "account",
				Label = "接收账号",
				Type = "text",
				Sensitive = false,
				Value = "zhangsan_abc"
			}
		};
		List<OrderFormValue> list = OrderFormValueHelper.RevealSensitive(values);
		Assert.Single(list);
		Assert.Equal("接收手机号", list[0].Label);
		Assert.Equal("13800008000", list[0].Value);
	}

	[Fact]
	public void 文本化_应拼成一行且按敏感打码()
	{
		List<OrderFormValue> values = new List<OrderFormValue>
		{
			new OrderFormValue
			{
				Field = "phone",
				Label = "接收手机号",
				Type = "phone",
				Sensitive = true,
				Value = "13800008000"
			},
			new OrderFormValue
			{
				Field = "account",
				Label = "接收账号",
				Type = "text",
				Sensitive = false,
				Value = "zhangsan_abc"
			}
		};
		string actual = OrderFormValueHelper.ToText(values);
		Assert.Equal("接收手机号：138****8000；接收账号：zhangsan_abc", actual);
	}

	[Fact]
	public void 文本化_无可导出值时返回null()
	{
		Assert.Null(OrderFormValueHelper.ToText(new List<OrderFormValue>()));
		Assert.Null(OrderFormValueHelper.ToText(new List<OrderFormValue>
		{
			new OrderFormValue
			{
				Field = "a",
				Label = "A",
				Value = "  "
			}
		}));
		Assert.Null(OrderFormValueHelper.ToText(null));
	}
}
