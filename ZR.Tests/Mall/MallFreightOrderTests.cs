using System;
using System.Collections.Generic;
using Moq;
using SqlSugar;
using Xunit;
using ZR.Mall.Enum;
using ZR.Mall.Model;
using ZR.Mall.Model.Dto;
using ZR.Mall.Service;
using ZR.ServiceCore.Member;
using ZR.ServiceCore.Services;

namespace ZR.Tests;

[Collection("WfTests")]
public class MallFreightOrderTests : IDisposable
{
	private readonly WfTestDb _db = new WfTestDb();

	private readonly FrontOrderService _front;

	private readonly AreaService _area;

	public MallFreightOrderTests()
	{
		MallTestSupport.EnsureTables(_db.Db);
		MallTestSupport.EnsureMainDbTables(_db.Db);
		MallTestSupport.SeedAreas(_db.Db);
		MallTestSupport.Clean(_db.Db);
		_area = new AreaService();
		OMSPaymentService paymentService = new OMSPaymentService();
		OMSOrderLogService orderLogService = new OMSOrderLogService();
		OMSOrderStateService orderStateService = new OMSOrderStateService(paymentService, orderLogService, Mock.Of<ISmsCodeLogService>(), Mock.Of<IMemberService>());
		_front = new FrontOrderService(orderStateService, new FreightService(_area));
		SnowFlakeSingle.WorkId = 2;
	}

	public void Dispose()
	{
	}

	private static CreateOrderDto BuildDto(long skuId, int quantity, string requestId)
	{
		return new CreateOrderDto
		{
			RequestId = requestId,
			Items = new List<CreateOrderItemDto>
			{
				new CreateOrderItemDto
				{
					SkuId = skuId,
					Quantity = quantity
				}
			},
			Address = new AddressSnapshot
			{
				UserName = "张三",
				Phone = "13800000000",
				Province = "广东省",
				ProvinceCode = "44",
				City = "深圳市",
				CityCode = "4403",
				District = "南山区",
				DistrictCode = "440305",
				DetailAddress = "科技园 1 号"
			}
		};
	}

	private (long ProductId, long SkuId) AddProductWithTemplate(string name, decimal price, long? templateId, decimal weight = 0m)
	{
		long pid = MallTestSupport.AddProduct(_db.Db, name);
		(from x in _db.Db.Updateable<Product>().SetColumns((Product x) => x.FreightTemplateId == templateId)
			where x.ProductId == pid
			select x).ExecuteCommand();
		long skuId = MallTestSupport.AddSku(_db.Db, pid, price, 100);
		if (weight > 0m)
		{
			(from x in _db.Db.Updateable<Skus>().SetColumns((Skus x) => x.Weight == weight)
				where x.SkuId == skuId
				select x).ExecuteCommand();
		}
		return (ProductId: pid, SkuId: skuId);
	}

	[Fact]
	public void 下单_按件模板_运费与实付正确落库()
	{
		long value = MallTestSupport.AddFreightTemplate(_db.Db, "按件模板");
		long item = AddProductWithTemplate("按件商品", 12.5m, value).SkuId;
		OMSOrder order = _front.CreateOrder(BuildDto(item, 3, Guid.NewGuid().ToString("N")), 200001L);
		Assert.Equal(37.5m, order.TotalAmount);
		Assert.Equal(30m, order.FreightAmount);
		Assert.Equal(67.5m, order.PayAmount);
		OMSOrder oMSOrder = _db.Db.Queryable<OMSOrder>().First((OMSOrder x) => x.OrderNo == order.OrderNo);
		Assert.Equal(30m, oMSOrder.FreightAmount);
		Assert.Equal(67.5m, oMSOrder.PayAmount);
	}

	[Fact]
	public void 下单_按重模板_按SKU重量计运费()
	{
		long value = MallTestSupport.AddFreightTemplate(_db.Db, "按重模板", FreightChargeTypeEnum.ByWeight, 20m);
		long item = AddProductWithTemplate("按重商品", 10m, value, 2.5m).SkuId;
		OMSOrder oMSOrder = _front.CreateOrder(BuildDto(item, 2, Guid.NewGuid().ToString("N")), 200002L);
		Assert.Equal(20m, oMSOrder.TotalAmount);
		Assert.Equal(100m, oMSOrder.FreightAmount);
		Assert.Equal(120m, oMSOrder.PayAmount);
	}

	[Fact]
	public void 下单_商品总额达包邮门槛时运费为零()
	{
		long value = MallTestSupport.AddFreightTemplate(_db.Db, "包邮模板", FreightChargeTypeEnum.ByPiece, 10m, 1m, 1m, 1m, 1m, 50m);
		long item = AddProductWithTemplate("包邮商品", 12.5m, value).SkuId;
		OMSOrder oMSOrder = _front.CreateOrder(BuildDto(item, 4, Guid.NewGuid().ToString("N")), 200003L);
		Assert.Equal(50m, oMSOrder.TotalAmount);
		Assert.Equal(0m, oMSOrder.FreightAmount);
		Assert.Equal(50m, oMSOrder.PayAmount);
	}

	[Fact]
	public void 下单_未绑定模板且无默认模板时按零运费()
	{
		long item = AddProductWithTemplate("无模板商品", 10m, null).SkuId;
		OMSOrder oMSOrder = _front.CreateOrder(BuildDto(item, 2, Guid.NewGuid().ToString("N")), 200004L);
		Assert.Equal(0m, oMSOrder.FreightAmount);
		Assert.Equal(20m, oMSOrder.PayAmount);
	}

	[Fact]
	public void 下单_未绑定模板时回落到默认模板()
	{
		long value = MallTestSupport.AddFreightTemplate(_db.Db, "默认模板", FreightChargeTypeEnum.ByPiece, 8m, 1m, 1m, 1m, 1m, 0m, 1);
		long item = AddProductWithTemplate("走默认模板商品", 10m, null).SkuId;
		OMSOrder order = _front.CreateOrder(BuildDto(item, 1, Guid.NewGuid().ToString("N")), 200005L);
		Assert.Equal(8m, order.FreightAmount);
		Assert.Equal(18m, order.PayAmount);
		OMSOrderItem oMSOrderItem = _db.Db.Queryable<OMSOrderItem>().First((OMSOrderItem x) => x.OrderId == order.Id);
		Assert.Equal(value, oMSOrderItem.FreightTemplateId);
	}

	[Fact]
	public void 下单_订单项应盖上命中的运费模板快照()
	{
		long value = MallTestSupport.AddFreightTemplate(_db.Db, "快照模板");
		long item = AddProductWithTemplate("快照商品", 10m, value).SkuId;
		OMSOrder order = _front.CreateOrder(BuildDto(item, 1, Guid.NewGuid().ToString("N")), 200006L);
		OMSOrderItem oMSOrderItem = _db.Db.Queryable<OMSOrderItem>().First((OMSOrderItem x) => x.OrderId == order.Id);
		Assert.Equal(value, oMSOrderItem.FreightTemplateId);
		Assert.Equal("快照模板", oMSOrderItem.FreightTemplateName);
	}

	[Fact]
	public void 下单_未绑定模板的订单项模板快照应为空()
	{
		long item = AddProductWithTemplate("无快照商品", 10m, null).SkuId;
		OMSOrder order = _front.CreateOrder(BuildDto(item, 1, Guid.NewGuid().ToString("N")), 200007L);
		OMSOrderItem oMSOrderItem = _db.Db.Queryable<OMSOrderItem>().First((OMSOrderItem x) => x.OrderId == order.Id);
		Assert.Null(oMSOrderItem.FreightTemplateId);
		Assert.Null(oMSOrderItem.FreightTemplateName);
	}

	[Fact]
	public void 下单_收货地命中不配送地区_被拒且不扣库存()
	{
		long num = MallTestSupport.AddFreightTemplate(_db.Db, "限地区模板");
		MallTestSupport.AddExcludeRegion(_db.Db, num, "4403", "深圳市");
		long skuId = AddProductWithTemplate("限地区商品", 10m, num).SkuId;
		Exception ex = Assert.ThrowsAny<Exception>(() => _front.CreateOrder(BuildDto(skuId, 1, Guid.NewGuid().ToString("N")), 200008L));
		Assert.Contains("深圳市", ex.Message);
		Assert.Equal(0, _db.Db.Queryable<OMSOrder>().Count());
		Assert.Equal(100, _db.Db.Queryable<Skus>().First((Skus x) => x.SkuId == skuId).Stock);
	}

	[Fact]
	public void 下单_收货地未命中不配送地区_正常下单()
	{
		long num = MallTestSupport.AddFreightTemplate(_db.Db, "限地区模板2");
		MallTestSupport.AddExcludeRegion(_db.Db, num, "3201", "南京市");
		long item = AddProductWithTemplate("限地区商品2", 10m, num).SkuId;
		OMSOrder oMSOrder = _front.CreateOrder(BuildDto(item, 1, Guid.NewGuid().ToString("N")), 200009L);
		Assert.Equal(10m, oMSOrder.FreightAmount);
		Assert.Equal(1, _db.Db.Queryable<OMSOrder>().Count());
	}

	[Fact]
	public void 下单_历史地址无编码时按名称反查后仍能正确拦截()
	{
		long num = MallTestSupport.AddFreightTemplate(_db.Db, "限地区模板3");
		MallTestSupport.AddExcludeRegion(_db.Db, num, "4403", "深圳市");
		long item = AddProductWithTemplate("限地区商品3", 10m, num).SkuId;
		CreateOrderDto dto = BuildDto(item, 1, Guid.NewGuid().ToString("N"));
		dto.Address.ProvinceCode = null;
		dto.Address.CityCode = null;
		dto.Address.DistrictCode = null;
		Exception ex = Assert.ThrowsAny<Exception>(() => _front.CreateOrder(dto, 200010L));
		Assert.Contains("深圳市", ex.Message);
	}

	[Fact]
	public void 下单_地区完全查不到时按正常计费不阻断()
	{
		long value = MallTestSupport.AddFreightTemplate(_db.Db, "普通模板");
		long item = AddProductWithTemplate("普通商品", 10m, value).SkuId;
		CreateOrderDto createOrderDto = BuildDto(item, 1, Guid.NewGuid().ToString("N"));
		createOrderDto.Address.Province = "不存在的省";
		createOrderDto.Address.ProvinceCode = null;
		createOrderDto.Address.City = "不存在的市";
		createOrderDto.Address.CityCode = null;
		OMSOrder oMSOrder = _front.CreateOrder(createOrderDto, 200011L);
		Assert.Equal(10m, oMSOrder.FreightAmount);
		Assert.Equal(20m, oMSOrder.PayAmount);
	}
}
