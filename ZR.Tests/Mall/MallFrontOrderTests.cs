using System;
using System.Collections.Generic;
using Moq;
using SqlSugar;
using Xunit;
using ZR.Mall.Enum;
using ZR.Mall.Model;
using ZR.Mall.Model.Dto;
using ZR.Mall.Service;
using ZR.Mall.Service.IService;
using ZR.ServiceCore.Member;
using ZR.ServiceCore.Services;

namespace ZR.Tests;

[Collection("WfTests")]
public class MallFrontOrderTests
{
	private readonly WfTestDb _db;

	private readonly FrontOrderService _front;

	public MallFrontOrderTests(WfTestDb db)
	{
		_db = db;
		_db.Ensure();
		MallTestSupport.EnsureTables(_db.Db);
		MallTestSupport.Clean(_db.Db);
		OMSPaymentService paymentService = new OMSPaymentService();
		OMSOrderLogService orderLogService = new OMSOrderLogService();
		OMSOrderStateService orderStateService = new OMSOrderStateService(paymentService, orderLogService, Mock.Of<ISmsCodeLogService>(), Mock.Of<IMemberService>());
		Mock<IAreaService> mock = new Mock<IAreaService>();
		mock.Setup((IAreaService x) => x.ResolveCodes(It.IsAny<AreaQueryDto>())).Returns(new AreaCodesDto
		{
			ProvinceCode = "44",
			CityCode = "4403",
			DistrictCode = "440305"
		});
		_front = new FrontOrderService(orderStateService, new FreightService(mock.Object));
		SnowFlakeSingle.WorkId = 1;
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
				City = "深圳市",
				District = "南山区",
				DetailAddress = "科技园 1 号"
			}
		};
	}

	[Fact]
	public void 下单幂等_同一会员同一RequestId_复用同一订单()
	{
		long productId = MallTestSupport.AddProduct(_db.Db, "幂等商品A");
		long skuId = MallTestSupport.AddSku(_db.Db, productId, 10m, 100);
		CreateOrderDto dto = BuildDto(skuId, 1, Guid.NewGuid().ToString("N"));
		OMSOrder oMSOrder = _front.CreateOrder(dto, 100001L);
		OMSOrder oMSOrder2 = _front.CreateOrder(dto, 100001L);
		Assert.Equal(oMSOrder.Id, oMSOrder2.Id);
		Assert.Equal(oMSOrder.OrderNo, oMSOrder2.OrderNo);
		Assert.Equal(99, _db.Db.Queryable<Skus>().First((Skus x) => x.SkuId == skuId).Stock);
	}

	[Fact]
	public void 下单幂等_不同会员同一RequestId_各自建单不串单()
	{
		long productId = MallTestSupport.AddProduct(_db.Db, "幂等商品B");
		long skuId = MallTestSupport.AddSku(_db.Db, productId, 10m, 100);
		string requestId = Guid.NewGuid().ToString("N");
		OMSOrder oMSOrder = _front.CreateOrder(BuildDto(skuId, 1, requestId), 100001L);
		OMSOrder oMSOrder2 = _front.CreateOrder(BuildDto(skuId, 1, requestId), 100002L);
		Assert.NotEqual(oMSOrder.Id, oMSOrder2.Id);
		Assert.Equal(100001L, oMSOrder.MemberId.Value);
		Assert.Equal(100002L, oMSOrder2.MemberId.Value);
		Assert.Equal("13800000000", oMSOrder2.AddressSnapshot.Phone);
		Assert.Equal(98, _db.Db.Queryable<Skus>().First((Skus x) => x.SkuId == skuId).Stock);
	}

	[Fact]
	public void 下单_库存不足_整单回滚不产生订单()
	{
		long productId = MallTestSupport.AddProduct(_db.Db, "库存不足商品");
		long skuId = MallTestSupport.AddSku(_db.Db, productId, 10m, 2);
		Assert.ThrowsAny<Exception>(() => _front.CreateOrder(BuildDto(skuId, 5, Guid.NewGuid().ToString("N")), 100001L));
		Assert.Equal(0, _db.Db.Queryable<OMSOrder>().Count());
		Assert.Equal(2, _db.Db.Queryable<Skus>().First((Skus x) => x.SkuId == skuId).Stock);
	}

	[Fact]
	public void 下单_商品已下架_被拒绝()
	{
		long productId = MallTestSupport.AddProduct(_db.Db, "已下架商品", SaleStatus.TakeOff);
		long skuId = MallTestSupport.AddSku(_db.Db, productId, 10m, 10);
		Assert.ThrowsAny<Exception>(() => _front.CreateOrder(BuildDto(skuId, 1, Guid.NewGuid().ToString("N")), 100001L));
		Assert.Equal(0, _db.Db.Queryable<OMSOrder>().Count());
	}

	[Fact]
	public void 下单_金额模型一致_未配模板时运费为零且实付等于商品总额()
	{
		long productId = MallTestSupport.AddProduct(_db.Db, "金额模型商品");
		long skuId = MallTestSupport.AddSku(_db.Db, productId, 12.5m, 100);
		OMSOrder order = _front.CreateOrder(BuildDto(skuId, 3, Guid.NewGuid().ToString("N")), 100003L);
		Assert.Equal(37.5m, order.TotalAmount);
		Assert.Equal(0m, order.FreightAmount);
		Assert.Equal(0m, order.DiscountAmount);
		Assert.Equal(0m, order.IntegralAmount);
		Assert.Equal(0m, order.RefundAmount);
		Assert.Equal(order.TotalAmount + order.FreightAmount - order.DiscountAmount - order.IntegralAmount, order.PayAmount);
		OMSOrder oMSOrder = _db.Db.Queryable<OMSOrder>().First((OMSOrder x) => x.OrderNo == order.OrderNo);
		Assert.Equal(37.5m, oMSOrder.TotalAmount);
		Assert.Equal(37.5m, oMSOrder.PayAmount);
		Assert.Equal(0m, oMSOrder.FreightAmount);
		Assert.Equal(0m, oMSOrder.DiscountAmount);
		Assert.Equal(0m, oMSOrder.IntegralAmount);
		Assert.Equal(0m, oMSOrder.RefundAmount);
	}
}
