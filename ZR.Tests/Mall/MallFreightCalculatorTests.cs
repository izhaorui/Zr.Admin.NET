using System.Collections.Generic;
using System.Linq;
using Xunit;
using ZR.Mall.Common;
using ZR.Mall.Model;
using ZR.Mall.Model.Dto;

namespace ZR.Tests;

public class MallFreightCalculatorTests
{
	private static FreightTemplate ByPiece(long id = 1L, string name = "按件", decimal first = 1m, decimal add = 1m, decimal freight = 10m, decimal free = 0m)
	{
		return new FreightTemplate
		{
			Id = id,
			TemplateName = name,
			ChargeType = 1,
			FirstPiece = first,
			AddPiece = add,
			FirstWeight = 1m,
			AddWeight = 1m,
			Freight = freight,
			FreeShippingThreshold = free
		};
	}

	private static FreightTemplate ByWeight(long id = 2L, string name = "按重", decimal first = 1m, decimal add = 1m, decimal freight = 20m, decimal free = 0m)
	{
		return new FreightTemplate
		{
			Id = id,
			TemplateName = name,
			ChargeType = 2,
			FirstPiece = 1m,
			AddPiece = 1m,
			FirstWeight = first,
			AddWeight = add,
			Freight = freight,
			FreeShippingThreshold = free
		};
	}

	private static FreightCalcItem Item(FreightTemplate t, int qty, decimal weight = 0m, params FreightTemplateExcludeRegion[] regions)
	{
		return new FreightCalcItem
		{
			SkuId = 1L,
			Quantity = qty,
			Weight = weight,
			Template = t,
			ExcludeRegions = regions.ToList()
		};
	}

	private static FreightCalcRequest Req(decimal goodsAmount, params FreightCalcItem[] items)
	{
		return new FreightCalcRequest
		{
			GoodsAmount = goodsAmount,
			Items = items.ToList(),
			ProvinceCode = "33",
			CityCode = "3301"
		};
	}

	[Fact]
	public void 按件_未超首件时只收一份运费()
	{
		FreightTemplate t = ByPiece(1L, "按件", 3m);
		Assert.Equal(10m, FreightCalculator.Calculate(Req(100m, Item(t, 1, 0m))).Freight);
		Assert.Equal(10m, FreightCalculator.Calculate(Req(100m, Item(t, 3, 0m))).Freight);
	}

	[Fact]
	public void 按件_超首件后按续件进位加价()
	{
		FreightTemplate t = ByPiece(1L);
		Assert.Equal(20m, FreightCalculator.Calculate(Req(100m, Item(t, 2, 0m))).Freight);
		Assert.Equal(40m, FreightCalculator.Calculate(Req(100m, Item(t, 4, 0m))).Freight);
	}

	[Fact]
	public void 按件_续件单位大于一时按单位进位()
	{
		FreightTemplate t = ByPiece(1L, "按件", 1m, 3m);
		Assert.Equal(20m, FreightCalculator.Calculate(Req(100m, Item(t, 4, 0m))).Freight);
		Assert.Equal(30m, FreightCalculator.Calculate(Req(100m, Item(t, 7, 0m))).Freight);
	}

	[Fact]
	public void 按件_同一模板的多行商品应合并成一个包裹()
	{
		FreightTemplate t = ByPiece(1L, "按件", 3m);
		FreightCalcResult freightCalcResult = FreightCalculator.Calculate(Req(100m, Item(t, 2, 0m), Item(t, 2, 0m)));
		Assert.Equal(20m, freightCalcResult.Freight);
		Assert.Single(freightCalcResult.Details);
		Assert.Equal(4, freightCalcResult.Details[0].TotalPiece);
	}

	[Fact]
	public void 按重_未超首重时只收一份运费()
	{
		FreightTemplate t = ByWeight(2L, "按重", 2m);
		Assert.Equal(20m, FreightCalculator.Calculate(Req(100m, Item(t, 1, 2m))).Freight);
	}

	[Fact]
	public void 按重_超首重后按续重进位加价()
	{
		FreightTemplate t = ByWeight(2L);
		Assert.Equal(80m, FreightCalculator.Calculate(Req(100m, Item(t, 1, 3.5m))).Freight);
	}

	[Fact]
	public void 按重_重量按数量累计()
	{
		FreightTemplate t = ByWeight(2L, "按重", 5m, 5m);
		FreightCalcResult freightCalcResult = FreightCalculator.Calculate(Req(100m, Item(t, 1, 3m), Item(t, 1, 3m)));
		Assert.Equal(40m, freightCalcResult.Freight);
		Assert.Equal(6m, freightCalcResult.Details[0].TotalWeight);
	}

	[Fact]
	public void 按重_重量为零时仍收首重运费而非免运费()
	{
		FreightTemplate t = ByWeight(2L);
		Assert.Equal(20m, FreightCalculator.Calculate(Req(100m, Item(t, 2, 0m))).Freight);
	}

	[Fact]
	public void 按重_小数重量不应产生浮点误差()
	{
		FreightTemplate t = ByWeight(2L, "按重", 1m, 0.5m, 10m);
		Assert.Equal(40m, FreightCalculator.Calculate(Req(100m, Item(t, 1, 2.2m))).Freight);
	}

	[Fact]
	public void 包邮_商品总额达到门槛时该模板免运费()
	{
		FreightTemplate t = ByPiece(1L, "按件", 1m, 1m, 10m, 100m);
		FreightCalcResult freightCalcResult = FreightCalculator.Calculate(Req(100m, Item(t, 1, 0m)));
		Assert.Equal(0m, freightCalcResult.Freight);
		Assert.True(freightCalcResult.FreeShipping);
		Assert.True(freightCalcResult.Details[0].FreeShipping);
	}

	[Fact]
	public void 包邮_商品总额未达门槛时照常收费()
	{
		FreightTemplate t = ByPiece(1L, "按件", 1m, 1m, 10m, 100m);
		FreightCalcResult freightCalcResult = FreightCalculator.Calculate(Req(99.99m, Item(t, 1, 0m)));
		Assert.Equal(10m, freightCalcResult.Freight);
		Assert.False(freightCalcResult.FreeShipping);
	}

	[Fact]
	public void 包邮_门槛为零表示不包邮()
	{
		FreightTemplate t = ByPiece(1L);
		FreightCalcResult freightCalcResult = FreightCalculator.Calculate(Req(0m, Item(t, 1, 0m)));
		Assert.Equal(10m, freightCalcResult.Freight);
		Assert.False(freightCalcResult.FreeShipping);
	}

	[Fact]
	public void 包邮_门槛按整单商品总额判断而非单模板金额()
	{
		FreightTemplate t = ByPiece(1L, "A", 1m, 1m, 10m, 100m);
		FreightTemplate t2 = ByPiece(2L, "B", 1m, 1m, 10m, 100m);
		FreightCalcResult freightCalcResult = FreightCalculator.Calculate(Req(120m, Item(t, 1, 0m), Item(t2, 1, 0m)));
		Assert.Equal(0m, freightCalcResult.Freight);
		Assert.True(freightCalcResult.FreeShipping);
	}

	[Fact]
	public void 多模板_各模板分段计费后求和()
	{
		FreightTemplate t = ByPiece(1L, "A");
		FreightTemplate t2 = ByWeight(2L, "B");
		FreightCalcResult freightCalcResult = FreightCalculator.Calculate(Req(100m, Item(t, 2, 0m), Item(t2, 1, 3m)));
		Assert.Equal(80m, freightCalcResult.Freight);
		Assert.Equal(2, freightCalcResult.Details.Count);
	}

	[Fact]
	public void 多模板_仅其中一个包邮时另一个仍收费()
	{
		FreightTemplate t = ByPiece(1L, "A", 1m, 1m, 10m, 50m);
		FreightTemplate t2 = ByPiece(2L, "B", 1m, 1m, 20m);
		FreightCalcResult freightCalcResult = FreightCalculator.Calculate(Req(120m, Item(t, 1, 0m), Item(t2, 1, 0m)));
		Assert.Equal(20m, freightCalcResult.Freight);
		Assert.True(freightCalcResult.FreeShipping);
	}

	[Fact]
	public void 不配送地区_命中时收集地区名称()
	{
		FreightTemplate t = ByPiece(1L);
		FreightTemplateExcludeRegion freightTemplateExcludeRegion = new FreightTemplateExcludeRegion
		{
			AreaCode = "3301",
			AreaName = "杭州市"
		};
		FreightCalcResult freightCalcResult = FreightCalculator.Calculate(Req(100m, Item(t, 1, 0m, freightTemplateExcludeRegion)));
		Assert.Equal("杭州市", freightCalcResult.UndeliverableRegionNames.Single());
	}

	[Fact]
	public void 不配送地区_同一地区只记一次()
	{
		FreightTemplate t = ByPiece(1L);
		FreightTemplateExcludeRegion freightTemplateExcludeRegion = new FreightTemplateExcludeRegion
		{
			AreaCode = "3301",
			AreaName = "杭州市"
		};
		FreightTemplateExcludeRegion freightTemplateExcludeRegion2 = new FreightTemplateExcludeRegion
		{
			AreaCode = "3301",
			AreaName = "杭州市"
		};
		FreightCalcResult freightCalcResult = FreightCalculator.Calculate(Req(100m, Item(t, 1, 0m, freightTemplateExcludeRegion), Item(t, 1, 0m, freightTemplateExcludeRegion2)));
		Assert.Equal("杭州市", freightCalcResult.UndeliverableRegionNames.Single());
	}

	[Fact]
	public void 不配送地区_多个模板命中时应全部收集()
	{
		FreightTemplate t = ByPiece(1L, "A");
		FreightTemplate t2 = ByPiece(2L, "B");
		FreightTemplateExcludeRegion freightTemplateExcludeRegion = new FreightTemplateExcludeRegion
		{
			AreaCode = "33",
			AreaName = "浙江省"
		};
		FreightTemplateExcludeRegion freightTemplateExcludeRegion2 = new FreightTemplateExcludeRegion
		{
			AreaCode = "3301",
			AreaName = "杭州市"
		};
		FreightCalcResult freightCalcResult = FreightCalculator.Calculate(Req(100m, Item(t, 1, 0m, freightTemplateExcludeRegion), Item(t2, 1, 0m, freightTemplateExcludeRegion2)));
		Assert.Equal(2, freightCalcResult.UndeliverableRegionNames.Count);
		Assert.Contains("浙江省", (IEnumerable<string>)freightCalcResult.UndeliverableRegionNames);
		Assert.Contains("杭州市", (IEnumerable<string>)freightCalcResult.UndeliverableRegionNames);
	}

	[Fact]
	public void 不配送地区_排除行编码与收货编码不同时不算命中()
	{
		FreightTemplate t = ByPiece(1L);
		FreightTemplateExcludeRegion freightTemplateExcludeRegion = new FreightTemplateExcludeRegion
		{
			AreaCode = "3201",
			AreaName = "南京市"
		};
		FreightCalcResult freightCalcResult = FreightCalculator.Calculate(Req(100m, Item(t, 1, 0m, freightTemplateExcludeRegion)));
		Assert.Empty(freightCalcResult.UndeliverableRegionNames);
		Assert.Equal(10m, freightCalcResult.Freight);
	}

	[Fact]
	public void 不配送地区_收货地区无编码时不应拦单()
	{
		FreightTemplate t = ByPiece(1L);
		FreightTemplateExcludeRegion freightTemplateExcludeRegion = new FreightTemplateExcludeRegion
		{
			AreaCode = "3301",
			AreaName = "杭州市"
		};
		FreightCalcRequest freightCalcRequest = Req(100m, Item(t, 1, 0m, freightTemplateExcludeRegion));
		freightCalcRequest.ProvinceCode = null;
		freightCalcRequest.CityCode = null;
		freightCalcRequest.DistrictCode = null;
		FreightCalcResult freightCalcResult = FreightCalculator.Calculate(freightCalcRequest);
		Assert.Empty(freightCalcResult.UndeliverableRegionNames);
		Assert.Equal(10m, freightCalcResult.Freight);
	}

	[Fact]
	public void 不配送地区_未命中时不影响计费()
	{
		FreightTemplate t = ByPiece(1L);
		FreightTemplateExcludeRegion freightTemplateExcludeRegion = new FreightTemplateExcludeRegion
		{
			AreaCode = "3201",
			AreaName = "南京市"
		};
		FreightCalcResult freightCalcResult = FreightCalculator.Calculate(Req(100m, Item(t, 1, 0m, freightTemplateExcludeRegion)));
		Assert.Empty(freightCalcResult.UndeliverableRegionNames);
		Assert.Equal(10m, freightCalcResult.Freight);
	}

	[Fact]
	public void 不配送地区_缺少名称时应回退用编码便于排查()
	{
		FreightTemplate t = ByPiece(1L);
		FreightTemplateExcludeRegion freightTemplateExcludeRegion = new FreightTemplateExcludeRegion
		{
			AreaCode = "3301",
			AreaName = null
		};
		FreightCalcResult freightCalcResult = FreightCalculator.Calculate(Req(100m, Item(t, 1, 0m, freightTemplateExcludeRegion)));
		Assert.Equal("3301", freightCalcResult.UndeliverableRegionNames.Single());
	}

	[Fact]
	public void 兜底_未绑定模板时计零运费并留痕()
	{
		FreightCalcResult freightCalcResult = FreightCalculator.Calculate(Req(100m, Item(null, 3, 0m)));
		Assert.Equal(0m, freightCalcResult.Freight);
		Assert.Equal(3, freightCalcResult.NoTemplate);
		Assert.True(freightCalcResult.Details.Single().NoTemplate);
	}

	[Fact]
	public void 兜底_未绑定模板与已绑定模板混合时只对绑定部分计费()
	{
		FreightTemplate t = ByPiece(1L);
		FreightCalcResult freightCalcResult = FreightCalculator.Calculate(Req(100m, Item(t, 1, 0m), Item(null, 2, 0m)));
		Assert.Equal(10m, freightCalcResult.Freight);
		Assert.Equal(2, freightCalcResult.NoTemplate);
	}

	[Fact]
	public void 边界_入参为空应返回零运费()
	{
		Assert.Equal(0m, FreightCalculator.Calculate(null).Freight);
		Assert.Equal(0m, FreightCalculator.Calculate(new FreightCalcRequest()).Freight);
		Assert.Equal(0m, FreightCalculator.Calculate(new FreightCalcRequest
		{
			Items = new List<FreightCalcItem>()
		}).Freight);
	}

	[Fact]
	public void 边界_数量为零或负数时该行不计运费()
	{
		FreightTemplate t = ByPiece(1L);
		Assert.Equal(0m, FreightCalculator.Calculate(Req(100m, Item(t, 0, 0m))).Freight);
		Assert.Equal(0m, FreightCalculator.Calculate(Req(100m, Item(t, -1, 0m))).Freight);
	}

	[Fact]
	public void 边界_负重量按零处理不得产生负运费()
	{
		FreightTemplate t = ByWeight(2L);
		FreightCalcResult freightCalcResult = FreightCalculator.Calculate(Req(100m, Item(t, 2, -5m)));
		Assert.Equal(20m, freightCalcResult.Freight);
		Assert.True(freightCalcResult.Freight >= 0m);
	}

	[Fact]
	public void 边界_续件为零的非法模板不得除零崩溃()
	{
		FreightTemplate t = ByPiece(1L, "按件", 1m, 0m);
		Assert.Equal(30m, FreightCalculator.Calculate(Req(100m, Item(t, 3, 0m))).Freight);
	}

	[Fact]
	public void 边界_续重为零的非法模板不得除零崩溃()
	{
		FreightTemplate t = ByWeight(2L, "按重", 1m, 0m);
		Assert.Equal(40m, FreightCalculator.Calculate(Req(100m, Item(t, 1, 5m))).Freight);
	}

	[Fact]
	public void 边界_负首件应被当作零处理不得产生负运费()
	{
		FreightTemplate t = ByPiece(1L, "按件", -5m);
		Assert.Equal(10m, FreightCalculator.Calculate(Req(100m, Item(t, 1, 0m))).Freight);
	}

	[Fact]
	public void 明细_应按模板Id稳定排序便于对账()
	{
		FreightTemplate t = ByPiece(3L, "C");
		FreightTemplate t2 = ByPiece(1L, "A");
		FreightTemplate t3 = ByPiece(2L, "B");
		FreightCalcResult freightCalcResult = FreightCalculator.Calculate(Req(1000m, Item(t, 1, 0m), Item(t2, 1, 0m), Item(t3, 1, 0m)));
		Assert.Equal(new long[3] { 1L, 2L, 3L }, freightCalcResult.Details.Select((FreightTemplateHit x) => x.TemplateId).ToArray());
	}

	[Fact]
	public void 明细_应回显商品总额便于调用方直接展示()
	{
		FreightTemplate t = ByPiece(1L);
		FreightCalcResult freightCalcResult = FreightCalculator.Calculate(Req(88.88m, Item(t, 1, 0m)));
		Assert.Equal(88.88m, freightCalcResult.GoodsAmount);
		Assert.Equal(10m, freightCalcResult.Freight);
	}

	[Fact]
	public void 标签_无模板时应为无条件包邮()
	{
		FrontFreightInfoDto frontFreightInfoDto = FreightCalculator.BuildFreightInfo(null);
		Assert.True(frontFreightInfoDto.FreeShipping);
		Assert.Equal(0m, frontFreightInfoDto.FreeShippingThreshold);
	}

	[Fact]
	public void 标签_运费为零时应为无条件包邮且不带门槛()
	{
		FrontFreightInfoDto frontFreightInfoDto = FreightCalculator.BuildFreightInfo(ByPiece(1L, "按件", 1m, 1m, 0m, 99m));
		Assert.True(frontFreightInfoDto.FreeShipping);
		Assert.Equal(0m, frontFreightInfoDto.FreeShippingThreshold);
	}

	[Fact]
	public void 标签_有包邮门槛时应回传门槛金额()
	{
		FrontFreightInfoDto frontFreightInfoDto = FreightCalculator.BuildFreightInfo(ByPiece(1L, "按件", 1m, 1m, 10m, 99m));
		Assert.True(frontFreightInfoDto.FreeShipping);
		Assert.Equal(99m, frontFreightInfoDto.FreeShippingThreshold);
	}

	[Fact]
	public void 标签_无门槛且收运费时应为不包邮()
	{
		FrontFreightInfoDto frontFreightInfoDto = FreightCalculator.BuildFreightInfo(ByPiece(1L));
		Assert.False(frontFreightInfoDto.FreeShipping);
		Assert.Equal(0m, frontFreightInfoDto.FreeShippingThreshold);
	}

	[Fact]
	public void 标签_与实收一致_门槛未达标时仍收运费()
	{
		FreightTemplate freightTemplate = ByPiece(1L, "按件", 1m, 1m, 10m, 99m);
		FrontFreightInfoDto frontFreightInfoDto = FreightCalculator.BuildFreightInfo(freightTemplate);
		FreightCalcResult freightCalcResult = FreightCalculator.Calculate(Req(50m, Item(freightTemplate, 1, 0m)));
		Assert.True(frontFreightInfoDto.FreeShipping);
		Assert.Equal(99m, frontFreightInfoDto.FreeShippingThreshold);
		Assert.Equal(10m, freightCalcResult.Freight);
	}

	[Fact]
	public void 标签_与实收一致_门槛达标时必须真免()
	{
		FreightTemplate freightTemplate = ByPiece(1L, "按件", 1m, 1m, 10m, 99m);
		FrontFreightInfoDto frontFreightInfoDto = FreightCalculator.BuildFreightInfo(freightTemplate);
		FreightCalcResult freightCalcResult = FreightCalculator.Calculate(Req(99m, Item(freightTemplate, 1, 0m)));
		Assert.True(frontFreightInfoDto.FreeShipping);
		Assert.Equal(0m, freightCalcResult.Freight);
	}

	[Fact]
	public void 标签_与实收一致_运费为零时任意金额都免()
	{
		FreightTemplate freightTemplate = ByPiece(1L, "按件", 1m, 1m, 0m);
		FrontFreightInfoDto frontFreightInfoDto = FreightCalculator.BuildFreightInfo(freightTemplate);
		Assert.True(frontFreightInfoDto.FreeShipping);
		Assert.Equal(0m, FreightCalculator.Calculate(Req(0.01m, Item(freightTemplate, 5, 0m))).Freight);
		Assert.Equal(0m, FreightCalculator.Calculate(Req(9999m, Item(freightTemplate, 5, 0m))).Freight);
	}

	[Fact]
	public void 标签_按件模板应回传按件的计费参数()
	{
		FrontFreightInfoDto frontFreightInfoDto = FreightCalculator.BuildFreightInfo(ByPiece(1L, "按件", 2m, 3m, 8m));
		Assert.Equal(1, frontFreightInfoDto.ChargeType);
		Assert.Equal(2m, frontFreightInfoDto.FirstUnit);
		Assert.Equal(3m, frontFreightInfoDto.AddUnit);
		Assert.Equal(8m, frontFreightInfoDto.Freight);
	}

	[Fact]
	public void 标签_按重模板应回传按重的计费参数()
	{
		FrontFreightInfoDto frontFreightInfoDto = FreightCalculator.BuildFreightInfo(ByWeight(2L, "按重", 1.5m, 0.5m, 12m));
		Assert.Equal(2, frontFreightInfoDto.ChargeType);
		Assert.Equal(1.5m, frontFreightInfoDto.FirstUnit);
		Assert.Equal(0.5m, frontFreightInfoDto.AddUnit);
		Assert.Equal(12m, frontFreightInfoDto.Freight);
	}

	[Fact]
	public void 标签_无条件包邮时不回传计费参数()
	{
		FrontFreightInfoDto frontFreightInfoDto = FreightCalculator.BuildFreightInfo(ByPiece(1L, "按件", 1m, 1m, 0m));
		Assert.True(frontFreightInfoDto.FreeShipping);
		Assert.Equal(0, frontFreightInfoDto.ChargeType);
	}

	[Fact]
	public void 回落_应优先用商品绑定的模板()
	{
		FreightTemplate freightTemplate = ByPiece(1L, "绑定");
		FreightTemplate fallback = ByPiece(2L, "默认");
		Assert.Same(freightTemplate, FreightCalculator.PickTemplate(freightTemplate, fallback));
	}

	[Fact]
	public void 回落_未绑定时应用默认模板()
	{
		FreightTemplate freightTemplate = ByPiece(2L, "默认");
		Assert.Same(freightTemplate, FreightCalculator.PickTemplate(null, freightTemplate));
	}

	[Fact]
	public void 回落_绑定与默认都没有时应为空()
	{
		Assert.Null(FreightCalculator.PickTemplate(null, null));
	}
}
