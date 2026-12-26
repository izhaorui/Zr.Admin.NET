using System;
using System.Collections.Generic;
using Infrastructure;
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
public class MallVirtualProductTests
{
	private const long MemberId = 1001L;

	private readonly WfTestDb _db = new WfTestDb();

	private readonly FrontOrderService _front;

	private readonly OMSOrderStateService _orderState;

	private readonly OMSAfterSaleService _afterSale;

	private readonly FreightService _freight;

	public MallVirtualProductTests()
	{
		MallTestSupport.EnsureTables(_db.Db);
		MallTestSupport.Clean(_db.Db);
		OMSPaymentService paymentService = new OMSPaymentService();
		OMSOrderLogService orderLogService = new OMSOrderLogService();
		_orderState = new OMSOrderStateService(paymentService, orderLogService, Mock.Of<ISmsCodeLogService>(), Mock.Of<IMemberService>());
		Mock<IAreaService> mock = new Mock<IAreaService>();
		mock.Setup((IAreaService x) => x.ResolveCodes(It.IsAny<AreaQueryDto>())).Returns(new AreaCodesDto
		{
			ProvinceCode = "44",
			CityCode = "4403",
			DistrictCode = "440305"
		});
		_freight = new FreightService(mock.Object);
		_front = new FrontOrderService(_orderState, _freight);
		_afterSale = new OMSAfterSaleService(_orderState);
		SnowFlakeSingle.WorkId = 2;
	}

	private static CreateOrderItemDto Item(long skuId, int quantity = 1)
	{
		return new CreateOrderItemDto
		{
			SkuId = skuId,
			Quantity = quantity
		};
	}

	private static CreateOrderDto OrderDto(List<CreateOrderItemDto> items, bool withAddress = true)
	{
		return new CreateOrderDto
		{
			RequestId = Guid.NewGuid().ToString("N"),
			Items = items,
			Address = (withAddress ? new AddressSnapshot
			{
				UserName = "张三",
				Phone = "13800000000",
				Province = "广东省",
				City = "深圳市",
				District = "南山区",
				DetailAddress = "科技园 1 号"
			} : null)
		};
	}

	private static AfterSaleApplyDto ApplyDto(long orderId, decimal amount = 10m)
	{
		return new AfterSaleApplyDto
		{
			OrderId = orderId,
			Type = AfterSaleTypeEnum.RefundOnly,
			ApplyAmount = amount,
			Reason = "不想要了"
		};
	}

	private long AddVirtualProduct(string name, decimal price = 10m, int stock = 10, int salesVolume = 0)
	{
		long productId = MallTestSupport.AddProduct(_db.Db, name, SaleStatus.OnSale, null, ProductTypeEnum.Virtual);
		return MallTestSupport.AddSku(_db.Db, productId, price, stock, 0, null, salesVolume);
	}

	private OMSOrder Order(long id)
	{
		return _db.Db.Queryable<OMSOrder>().First((OMSOrder x) => x.Id == id);
	}

	private Skus Sku(long skuId)
	{
		return _db.Db.Queryable<Skus>().First((Skus x) => x.SkuId == skuId);
	}

	[Fact]
	public void 下单_虚拟与实物混单应被拒且不产生任何副作用()
	{
		long productId = MallTestSupport.AddProduct(_db.Db, "实物商品");
		long physicalSku = MallTestSupport.AddSku(_db.Db, productId, 10m, 10);
		long virtualSku = AddVirtualProduct("虚拟商品");
		CustomException ex = Assert.Throws<CustomException>(() => _front.CreateOrder(OrderDto(new List<CreateOrderItemDto>
		{
			Item(physicalSku),
			Item(virtualSku)
		}), 1001L));
		Assert.Contains("分开结算", ex.Message);
		Assert.Equal(0, _db.Db.Queryable<OMSOrder>().Count());
		Assert.Equal(0, _db.Db.Queryable<OMSOrderItem>().Count());
		Assert.Equal(10, Sku(physicalSku).Stock);
		Assert.Equal(10, Sku(virtualSku).Stock);
	}

	[Fact]
	public void 下单_纯虚拟单不传地址也成功且免运费()
	{
		MallTestSupport.AddFreightTemplate(_db.Db, "默认模板", FreightChargeTypeEnum.ByPiece, 10m, 1m, 1m, 1m, 1m, 0m, 1);
		long skuId = AddVirtualProduct("虚拟商品2");
		OMSOrder oMSOrder = _front.CreateOrder(OrderDto(new List<CreateOrderItemDto> { Item(skuId, 2) }, withAddress: false), 1001L);
		Assert.Equal(ProductTypeEnum.Virtual, oMSOrder.OrderType);
		Assert.Equal(0m, oMSOrder.FreightAmount);
		Assert.Equal(20m, oMSOrder.TotalAmount);
		Assert.Equal(20m, oMSOrder.PayAmount);
		Assert.Null(oMSOrder.AddressSnapshot);
	}

	[Fact]
	public void 下单_实物单不传地址仍被拒()
	{
		long productId = MallTestSupport.AddProduct(_db.Db, "实物商品2");
		long skuId = MallTestSupport.AddSku(_db.Db, productId, 10m, 10);
		CustomException ex = Assert.Throws<CustomException>(() => _front.CreateOrder(OrderDto(new List<CreateOrderItemDto> { Item(skuId) }, withAddress: false), 1001L));
		Assert.Contains("收货信息不能为空", ex.Message);
		Assert.Equal(0, _db.Db.Queryable<OMSOrder>().Count());
		Assert.Equal(10, Sku(skuId).Stock);
	}

	[Fact]
	public void 运费_虚拟商品不计费且不参与不配送地区判定()
	{
		long templateId = MallTestSupport.AddFreightTemplate(_db.Db, "默认模板", FreightChargeTypeEnum.ByPiece, 10m, 1m, 1m, 1m, 1m, 0m, 1);
		MallTestSupport.AddExcludeRegion(_db.Db, templateId, "4403", "深圳市");
		long skuId = AddVirtualProduct("虚拟商品3");
		FreightCalcResult freightCalcResult = _freight.CalculateForCheckout(new List<FreightCheckoutItem>
		{
			new FreightCheckoutItem
			{
				SkuId = skuId,
				Quantity = 3
			}
		}, 30m, new AreaQueryDto
		{
			Province = "广东省",
			City = "深圳市"
		});
		Assert.Equal(0m, freightCalcResult.Freight);
		Assert.Empty(freightCalcResult.UndeliverableRegionNames);
	}

	[Fact]
	public void 支付_虚拟单付款后直接完成而实物单仍待发货()
	{
		long skuId = AddVirtualProduct("虚拟商品4");
		OMSOrder oMSOrder = _front.CreateOrder(OrderDto(new List<CreateOrderItemDto> { Item(skuId) }, withAddress: false), 1001L);
		Assert.Equal(OrderStatusEnum.Completed, _orderState.PayOrderByOrderNo(oMSOrder.OrderNo).OrderStatus);
		Assert.Equal(OrderStatusEnum.Completed, Order(oMSOrder.Id).OrderStatus);
		long productId = MallTestSupport.AddProduct(_db.Db, "实物商品3");
		long skuId2 = MallTestSupport.AddSku(_db.Db, productId, 10m, 10);
		OMSOrder oMSOrder2 = _front.CreateOrder(OrderDto(new List<CreateOrderItemDto> { Item(skuId2) }), 1001L);
		Assert.Equal(OrderStatusEnum.TobeShipped, _orderState.PayOrderByOrderNo(oMSOrder2.OrderNo).OrderStatus);
	}

	[Fact]
	public void 支付_虚拟单重复回调命中幂等()
	{
		long skuId = AddVirtualProduct("虚拟商品5");
		OMSOrder order = _front.CreateOrder(OrderDto(new List<CreateOrderItemDto> { Item(skuId) }, withAddress: false), 1001L);
		_orderState.PayOrderByOrderNo(order.OrderNo);
		OMSOrder oMSOrder = _orderState.PayOrderByOrderNo(order.OrderNo);
		Assert.Equal(OrderStatusEnum.Completed, oMSOrder.OrderStatus);
		Assert.Equal(1, _db.Db.Queryable<OMSOrderLog>().Count((OMSOrderLog x) => x.OrderId == order.Id && x.OperType == "PAY"));
	}

	[Fact]
	public void 退款_虚拟单已完成后退款应关闭订单并回补可售库存()
	{
		long skuId = AddVirtualProduct("虚拟商品6", 10m, 5);
		OMSOrder oMSOrder = _front.CreateOrder(OrderDto(new List<CreateOrderItemDto> { Item(skuId, 2) }, withAddress: false), 1001L);
		_orderState.PayOrderByOrderNo(oMSOrder.OrderNo);
		Assert.Equal(3, Sku(skuId).Stock);
		_orderState.RefundOrder(new OMSOrder
		{
			OrderNo = oMSOrder.OrderNo
		});
		OMSOrder oMSOrder2 = Order(oMSOrder.Id);
		Assert.Equal(OrderStatusEnum.Closed, oMSOrder2.OrderStatus);
		Assert.Equal(RefundStatusEnum.Refunded, oMSOrder2.RefundStatus);
		Assert.Equal(5, Sku(skuId).Stock);
		Assert.Equal(0, Sku(skuId).SalesVolume);
	}

	[Fact]
	public void 退款_实物单已完成后退款仍不回补可售库存()
	{
		long productId = MallTestSupport.AddProduct(_db.Db, "实物商品4");
		long skuId = MallTestSupport.AddSku(_db.Db, productId, 10m, 5, 0, null, 2);
		ISqlSugarClient db = _db.Db;
		DateTime now = DateTime.Now;
		long? memberId = 1001L;
		DateTime? shipTime = DateTime.Now.AddDays(-3.0);
		DateTime? confirmTime = DateTime.Now.AddDays(-1.0);
		long orderId = MallTestSupport.AddOrder(db, "VPHY1", OrderStatusEnum.Completed, now, memberId, null, DeliveryStatusEnum.NotDelivered, 0, null, 20m, null, 0m, 0m, 0m, 0m, shipTime, ProductTypeEnum.Physical, confirmTime);
		MallTestSupport.AddOrderItem(_db.Db, orderId, skuId, 2, 10m);
		_orderState.RefundOrder(new OMSOrder
		{
			OrderNo = "VPHY1"
		});
		Assert.Equal(5, Sku(skuId).Stock);
	}

	[Fact]
	public void 售后_虚拟单买家申请应被拒()
	{
		long skuId = AddVirtualProduct("虚拟商品7");
		OMSOrder order = _front.CreateOrder(OrderDto(new List<CreateOrderItemDto> { Item(skuId) }, withAddress: false), 1001L);
		_orderState.PayOrderByOrderNo(order.OrderNo);
		CustomException ex = Assert.Throws<CustomException>(() => _afterSale.Apply(1001L, ApplyDto(order.Id)));
		Assert.Contains("虚拟商品不支持售后", ex.Message);
		Assert.Equal(0, _db.Db.Queryable<OMSAfterSale>().Count());
	}

	[Fact]
	public void 售后时效_超过确认收货后约定天数应被拒()
	{
		MallTestSupport.EnsureConfig("15");
		long orderId = AddCompletedPhysicalOrder("VTIME1", DateTime.Now.AddDays(-20.0));
		CustomException ex = Assert.Throws<CustomException>(() => _afterSale.Apply(1001L, ApplyDto(orderId)));
		Assert.Contains("超过售后申请期限", ex.Message);
		Assert.Equal(0, _db.Db.Queryable<OMSAfterSale>().Count());
	}

	[Fact]
	public void 售后时效_配置为零表示不限()
	{
		MallTestSupport.EnsureConfig("0");
		long orderId = AddCompletedPhysicalOrder("VTIME2", DateTime.Now.AddDays(-365.0));
		long num = _afterSale.Apply(1001L, ApplyDto(orderId));
		Assert.True(num > 0);
	}

	[Fact]
	public void 售后时效_已发货未签收不受限()
	{
		MallTestSupport.EnsureConfig("1");
		long productId = MallTestSupport.AddProduct(_db.Db, "实物商品5");
		long skuId = MallTestSupport.AddSku(_db.Db, productId, 10m, 10);
		ISqlSugarClient db = _db.Db;
		DateTime createTime = DateTime.Now.AddDays(-30.0);
		long? memberId = 1001L;
		DateTime? shipTime = DateTime.Now.AddDays(-10.0);
		long orderId = MallTestSupport.AddOrder(db, "VTIME3", OrderStatusEnum.Shipped, createTime, memberId, null, DeliveryStatusEnum.NotDelivered, 0, null, 50m, null, 0m, 0m, 0m, 0m, shipTime);
		MallTestSupport.AddOrderItem(_db.Db, orderId, skuId, 1, 10m);
		long num = _afterSale.Apply(1001L, ApplyDto(orderId));
		Assert.True(num > 0);
	}

	private long AddCompletedPhysicalOrder(string orderNo, DateTime confirmTime)
	{
		long productId = MallTestSupport.AddProduct(_db.Db, "实物商品-" + orderNo);
		long skuId = MallTestSupport.AddSku(_db.Db, productId, 10m, 10);
		ISqlSugarClient db = _db.Db;
		DateTime createTime = DateTime.Now.AddDays(-30.0);
		long? memberId = 1001L;
		DateTime? shipTime = DateTime.Now.AddDays(-25.0);
		long num = MallTestSupport.AddOrder(confirmTime: confirmTime, db: db, orderNo: orderNo, status: OrderStatusEnum.Completed, createTime: createTime, memberId: memberId, phone: null, delivery: DeliveryStatusEnum.NotDelivered, isDelete: 0, cancelTime: null, payAmount: 50m, totalAmount: null, freightAmount: 0m, discountAmount: 0m, integralAmount: 0m, refundAmount: 0m, shipTime: shipTime);
		MallTestSupport.AddOrderItem(_db.Db, num, skuId, 1, 10m);
		return num;
	}

	[Fact]
	public void 后台保存_改分类与形态都应落库()
	{
		long productId = MallTestSupport.AddProduct(_db.Db, "待改商品");
		ProductService productService = new ProductService(Mock.Of<ISkusService>(), Mock.Of<IProductSpecService>());
		productService.UpdateInfo(new ProductDto
		{
			ProductId = productId,
			ProductName = "待改商品",
			CategoryId = 33,
			ProductType = ProductTypeEnum.Virtual
		});
		Product product = _db.Db.Queryable<Product>().First((Product x) => x.ProductId == productId);
		Assert.Equal(ProductTypeEnum.Virtual, product.ProductType);
		Assert.Equal(33, product.CategoryId);
	}
}
