using System;
using System.Collections.Generic;
using System.Reflection;
using System.Threading.Tasks;
using Infrastructure;
using Microsoft.Extensions.Configuration;
using Moq;
using SqlSugar;
using Xunit;
using ZR.Mall.Enum;
using ZR.Mall.Model;
using ZR.Mall.Model.Dto;
using ZR.Mall.Payment;
using ZR.Mall.Service;
using ZR.ServiceCore.Member;
using ZR.ServiceCore.Services;

namespace ZR.Tests;

[Collection("WfTests")]
public class MallOrderTests
{
	private readonly WfTestDb _db;

	private readonly OMSOrderStateService _state;

	private readonly OMSOrderService _order;

	public MallOrderTests(WfTestDb db)
	{
		_db = db;
		_db.Ensure();
		MallTestSupport.EnsureTables(_db.Db);
		MallTestSupport.Clean(_db.Db);
		OMSPaymentService paymentService = new OMSPaymentService();
		OMSOrderLogService orderLogService = new OMSOrderLogService();
		_state = new OMSOrderStateService(paymentService, orderLogService, Mock.Of<ISmsCodeLogService>(), Mock.Of<IMemberService>());
		_order = new OMSOrderService(_state);
	}

	private DateTime DbNow()
	{
		return _db.Db.GetDate();
	}

	[Fact]
	public void 概览统计_各状态计数与待发货未发货数_一次查询得出()
	{
		DateTime now = DateTime.Now;
		MallTestSupport.AddOrder(_db.Db, "OV-A", OrderStatusEnum.TobeShipped, now);
		MallTestSupport.AddOrder(_db.Db, "OV-B", OrderStatusEnum.TobeShipped, now, null, null, DeliveryStatusEnum.Delivering);
		MallTestSupport.AddOrder(_db.Db, "OV-C", OrderStatusEnum.Completed, now, null, null, DeliveryStatusEnum.Delivered);
		MallTestSupport.AddOrder(_db.Db, "OV-D", OrderStatusEnum.None, now);
		MallTestSupport.AddOrder(_db.Db, "OV-E", OrderStatusEnum.None, now, null, null, DeliveryStatusEnum.NotDelivered, 1);
		OrderOverviewDto orderOverview = _order.GetOrderOverview();
		Assert.Equal(2, orderOverview.StatusStats[1]);
		Assert.Equal(1, orderOverview.StatusStats[0]);
		Assert.Equal(1, orderOverview.StatusStats[3]);
		Assert.Equal(1, orderOverview.NotDelivered);
	}

	[Fact]
	public void 概览统计_无订单时返回空统计与零待发货()
	{
		OrderOverviewDto orderOverview = _order.GetOrderOverview();
		Assert.Empty(orderOverview.StatusStats);
		Assert.Equal(0, orderOverview.NotDelivered);
	}

	[Fact]
	public void 取消订单_回补可售库存并释放锁定库存()
	{
		long productId = MallTestSupport.AddProduct(_db.Db, "取消测试商品");
		long skuId = MallTestSupport.AddSku(_db.Db, productId, 10m, 7, 3);
		long orderId = MallTestSupport.AddOrder(_db.Db, "CXL-1", OrderStatusEnum.TobeShipped, DateTime.Now, 100001L);
		MallTestSupport.AddOrderItem(_db.Db, orderId, skuId, 3, 10m);
		int actual = _state.CancelOrder(orderId);
		Assert.Equal(1, actual);
		OMSOrder oMSOrder = _db.Db.Queryable<OMSOrder>().First((OMSOrder x) => x.Id == orderId);
		Assert.Equal(OrderStatusEnum.Cancel, oMSOrder.OrderStatus);
		Assert.Equal(RefundStatusEnum.Refunding, oMSOrder.RefundStatus);
		Skus skus = _db.Db.Queryable<Skus>().First((Skus x) => x.SkuId == skuId);
		Assert.Equal(10, skus.Stock);
		Assert.Equal(0, skus.LockStock);
	}

	[Fact]
	public void 取消待付款_回补库存并冲减销量且不标退款()
	{
		long productId = MallTestSupport.AddProduct(_db.Db, "待付款取消商品");
		long skuId = MallTestSupport.AddSku(_db.Db, productId, 10m, 7, 3, null, 5);
		long orderId = MallTestSupport.AddOrder(_db.Db, "CXL-NONE", OrderStatusEnum.None, DateTime.Now, 100001L);
		MallTestSupport.AddOrderItem(_db.Db, orderId, skuId, 3, 10m);
		_state.CancelOrder(orderId);
		OMSOrder oMSOrder = _db.Db.Queryable<OMSOrder>().First((OMSOrder x) => x.Id == orderId);
		Assert.Equal(OrderStatusEnum.Cancel, oMSOrder.OrderStatus);
		Assert.Equal(RefundStatusEnum.None, oMSOrder.RefundStatus);
		Skus skus = _db.Db.Queryable<Skus>().First((Skus x) => x.SkuId == skuId);
		Assert.Equal(10, skus.Stock);
		Assert.Equal(0, skus.LockStock);
		Assert.Equal(2, skus.SalesVolume);
	}

	[Fact]
	public void 重复取消_第二次拒绝且不二次回补()
	{
		long productId = MallTestSupport.AddProduct(_db.Db, "重复取消商品");
		long skuId = MallTestSupport.AddSku(_db.Db, productId, 10m, 7, 3, null, 3);
		long orderId = MallTestSupport.AddOrder(_db.Db, "CXL-2", OrderStatusEnum.None, DateTime.Now, 100001L);
		MallTestSupport.AddOrderItem(_db.Db, orderId, skuId, 3, 10m);
		_state.CancelOrder(orderId);
		Assert.Throws<CustomException>(() => _state.CancelOrder(orderId));
		Skus skus = _db.Db.Queryable<Skus>().First((Skus x) => x.SkuId == skuId);
		Assert.Equal(10, skus.Stock);
		Assert.Equal(0, skus.SalesVolume);
	}

	[Fact]
	public void 已发货退款_不回补可售库存只冲减销量()
	{
		long productId = MallTestSupport.AddProduct(_db.Db, "已发货退款商品");
		long skuId = MallTestSupport.AddSku(_db.Db, productId, 10m, 4, 0, null, 6);
		long orderId = MallTestSupport.AddOrder(_db.Db, "RFD-SHIP", OrderStatusEnum.Shipped, DateTime.Now, 100001L, null, DeliveryStatusEnum.Delivering, 0, null, 20m);
		MallTestSupport.AddOrderItem(_db.Db, orderId, skuId, 2, 10m);
		_db.Db.Insertable(new OMSPayment
		{
			OrderNo = "RFD-SHIP",
			OrderId = orderId,
			PayType = 1,
			Amount = 20m,
			Status = 1,
			IsDelete = 0
		}).ExecuteCommand();
		_state.RefundOrder(new OMSOrder
		{
			OrderNo = "RFD-SHIP"
		});
		OMSOrder oMSOrder = _db.Db.Queryable<OMSOrder>().First((OMSOrder x) => x.Id == orderId);
		Assert.Equal(OrderStatusEnum.Closed, oMSOrder.OrderStatus);
		Assert.Equal(RefundStatusEnum.Refunded, oMSOrder.RefundStatus);
		Skus skus = _db.Db.Queryable<Skus>().First((Skus x) => x.SkuId == skuId);
		Assert.Equal(4, skus.Stock);
		Assert.Equal(4, skus.SalesVolume);
		Assert.Equal(3, _db.Db.Queryable<OMSPayment>().First((OMSPayment x) => x.OrderNo == "RFD-SHIP").Status);
		Assert.Throws<CustomException>(() => _state.RefundOrder(new OMSOrder
		{
			OrderNo = "RFD-SHIP"
		}));
		Assert.Equal(4, _db.Db.Queryable<Skus>().First((Skus x) => x.SkuId == skuId).Stock);
	}

	[Fact]
	public void 待付款退款_被拒绝且不改变状态与库存()
	{
		long productId = MallTestSupport.AddProduct(_db.Db, "待付款退款商品");
		long skuId = MallTestSupport.AddSku(_db.Db, productId, 10m, 7, 3, null, 5);
		long orderId = MallTestSupport.AddOrder(_db.Db, "RFD-NONE", OrderStatusEnum.None, DateTime.Now, 100001L);
		MallTestSupport.AddOrderItem(_db.Db, orderId, skuId, 3, 10m);
		CustomException ex = Assert.Throws<CustomException>(() => _state.RefundOrder(new OMSOrder
		{
			OrderNo = "RFD-NONE"
		}));
		Assert.Contains("未付款", ex.Message);
		OMSOrder oMSOrder = _db.Db.Queryable<OMSOrder>().First((OMSOrder x) => x.Id == orderId);
		Assert.Equal(OrderStatusEnum.None, oMSOrder.OrderStatus);
		Assert.Equal(RefundStatusEnum.None, oMSOrder.RefundStatus);
		Skus skus = _db.Db.Queryable<Skus>().First((Skus x) => x.SkuId == skuId);
		Assert.Equal(7, skus.Stock);
		Assert.Equal(3, skus.LockStock);
		Assert.Equal(5, skus.SalesVolume);
	}

	[Fact]
	public void 待付款单走取消_得到Cancel而非退款入口的Closed()
	{
		long productId = MallTestSupport.AddProduct(_db.Db, "待付款取消终态商品");
		long skuId = MallTestSupport.AddSku(_db.Db, productId, 10m, 7, 3);
		long orderId = MallTestSupport.AddOrder(_db.Db, "CXL-ONLY", OrderStatusEnum.None, DateTime.Now, 100001L);
		MallTestSupport.AddOrderItem(_db.Db, orderId, skuId, 3, 10m);
		_state.CancelOrder(orderId);
		OMSOrder oMSOrder = _db.Db.Queryable<OMSOrder>().First((OMSOrder x) => x.Id == orderId);
		Assert.Equal(OrderStatusEnum.Cancel, oMSOrder.OrderStatus);
		Assert.NotEqual(OrderStatusEnum.Closed, oMSOrder.OrderStatus);
	}

	[Fact]
	public async Task 发货_同一SKU多行按合计释放锁定库存()
	{
		long skuId = MallTestSupport.AddSku(productId: MallTestSupport.AddProduct(_db.Db, "多行发货商品"), db: _db.Db, price: 10m, stock: 6, lockStock: 4);
		long orderId = MallTestSupport.AddOrder(_db.Db, "DLV-DUP", OrderStatusEnum.TobeShipped, DateTime.Now, 100001L);
		MallTestSupport.AddOrderItem(_db.Db, orderId, skuId, 2, 10m);
		MallTestSupport.AddOrderItem(_db.Db, orderId, skuId, 2, 10m);
		(from o in _db.Db.Updateable<OMSOrder>().SetColumns((OMSOrder o) => new OMSOrder
			{
				AddressSnapshot = new AddressSnapshot
				{
					UserName = "张三",
					Phone = "13800000000",
					Province = "浙江省",
					City = "杭州市",
					District = "西湖区",
					DetailAddress = "测试路 1 号"
				}
			})
			where o.Id == orderId
			select o).ExecuteCommand();
		OMSOrder order = _db.Db.Queryable<OMSOrder>().First((OMSOrder x) => x.Id == orderId);
		order.DeliveryCompany = "顺丰";
		order.DeliveryNo = "SF100";
		int result = _state.OrderDelivery(order);
		Assert.True(result > 0);
		Skus sku = _db.Db.Queryable<Skus>().First((Skus x) => x.SkuId == skuId);
		Assert.Equal(6, sku.Stock);
		Assert.Equal(0, sku.LockStock);
	}

	[Fact]
	public void 删除待付款订单_先回补库存再软删()
	{
		long productId = MallTestSupport.AddProduct(_db.Db, "删除回补商品");
		long skuId = MallTestSupport.AddSku(_db.Db, productId, 10m, 7, 3, null, 3);
		long orderId = MallTestSupport.AddOrder(_db.Db, "DEL-1", OrderStatusEnum.None, DateTime.Now, 100001L);
		MallTestSupport.AddOrderItem(_db.Db, orderId, skuId, 3, 10m);
		int actual = _order.DeleteOrders(new long[1] { orderId });
		Assert.Equal(1, actual);
		OMSOrder oMSOrder = _db.Db.Queryable<OMSOrder>().First((OMSOrder x) => x.Id == orderId);
		Assert.Equal(1, oMSOrder.IsDelete);
		Assert.Equal(OrderStatusEnum.Cancel, oMSOrder.OrderStatus);
		Skus skus = _db.Db.Queryable<Skus>().First((Skus x) => x.SkuId == skuId);
		Assert.Equal(10, skus.Stock);
		Assert.Equal(0, skus.LockStock);
		Assert.Equal(0, skus.SalesVolume);
	}

	[Fact]
	public void 超时关单_关闭超时待付款单并回补库存且记EXPIRE日志()
	{
		long productId = MallTestSupport.AddProduct(_db.Db, "超时测试商品");
		long skuId = MallTestSupport.AddSku(_db.Db, productId, 10m, 7, 3);
		long orderId = MallTestSupport.AddOrder(_db.Db, "EXP-1", OrderStatusEnum.None, DbNow().AddMinutes(-60.0), 100001L);
		MallTestSupport.AddOrderItem(_db.Db, orderId, skuId, 3, 10m);
		int actual = _state.CloseExpiredPendingOrders();
		Assert.Equal(1, actual);
		Assert.Equal(OrderStatusEnum.Cancel, _db.Db.Queryable<OMSOrder>().First((OMSOrder x) => x.Id == orderId).OrderStatus);
		Skus skus = _db.Db.Queryable<Skus>().First((Skus x) => x.SkuId == skuId);
		Assert.Equal(10, skus.Stock);
		Assert.Equal(0, skus.LockStock);
		Assert.True(_db.Db.Queryable<OMSOrderLog>().Any((OMSOrderLog l) => l.OrderId == orderId && l.OperType == "EXPIRE"));
	}

	[Fact]
	public void 超时关单_不对同批次已被其它入口取消的订单重复回补()
	{
		long productId = MallTestSupport.AddProduct(_db.Db, "混合批次商品");
		long skuX = MallTestSupport.AddSku(_db.Db, productId, 10m, 7, 3);
		long orderX = MallTestSupport.AddOrder(_db.Db, "MIX-X", OrderStatusEnum.None, DbNow().AddMinutes(-60.0), 100001L);
		MallTestSupport.AddOrderItem(_db.Db, orderX, skuX, 3, 10m);
		long skuY = MallTestSupport.AddSku(_db.Db, productId, 10m, 10);
		long orderY = MallTestSupport.AddOrder(_db.Db, "MIX-Y", OrderStatusEnum.Cancel, DbNow().AddMinutes(-60.0), 100002L, null, DeliveryStatusEnum.NotDelivered, 0, DbNow());
		int actual = _state.CloseExpiredPendingOrders();
		Assert.Equal(1, actual);
		Assert.Equal(10, _db.Db.Queryable<Skus>().First((Skus x) => x.SkuId == skuX).Stock);
		Assert.Equal(10, _db.Db.Queryable<Skus>().First((Skus x) => x.SkuId == skuY).Stock);
		Assert.True(_db.Db.Queryable<OMSOrderLog>().Any((OMSOrderLog l) => l.OrderId == orderX && l.OperType == "EXPIRE"));
		Assert.False(_db.Db.Queryable<OMSOrderLog>().Any((OMSOrderLog l) => l.OrderId == orderY));
	}

	[Fact]
	public void 超时关单_未超时的待付款单不受影响()
	{
		long productId = MallTestSupport.AddProduct(_db.Db, "未超时商品");
		long skuId = MallTestSupport.AddSku(_db.Db, productId, 10m, 5);
		long orderId = MallTestSupport.AddOrder(_db.Db, "NOEXP-1", OrderStatusEnum.None, DbNow().AddMinutes(-5.0), 100001L);
		int actual = _state.CloseExpiredPendingOrders();
		Assert.Equal(0, actual);
		Assert.Equal(OrderStatusEnum.None, _db.Db.Queryable<OMSOrder>().First((OMSOrder x) => x.Id == orderId).OrderStatus);
		Assert.Equal(5, _db.Db.Queryable<Skus>().First((Skus x) => x.SkuId == skuId).Stock);
	}

	[Fact]
	public void 超时关单_候选超过每批上限时连续分批处理完()
	{
		SetMallConfig("MallSettings:ClosePendingBatchSize", "2");
		long productId = MallTestSupport.AddProduct(_db.Db, "分批关单商品");
		long skuId = MallTestSupport.AddSku(_db.Db, productId, 10m, 0, 9, null, 9);
		for (int i = 1; i <= 3; i++)
		{
			long orderId = MallTestSupport.AddOrder(_db.Db, $"BATCH-{i}", OrderStatusEnum.None, DbNow().AddMinutes(-60.0), 100001 + i);
			MallTestSupport.AddOrderItem(_db.Db, orderId, skuId, 3, 10m);
		}
		int actual = _state.CloseExpiredPendingOrders();
		Assert.Equal(3, actual);
		Assert.Equal(0, _db.Db.Queryable<OMSOrder>().Count((OMSOrder x) => (int)x.OrderStatus == 0));
		Assert.Equal(3, _db.Db.Queryable<OMSOrderLog>().Count((OMSOrderLog l) => l.OperType == "EXPIRE"));
		Skus skus = _db.Db.Queryable<Skus>().First((Skus x) => x.SkuId == skuId);
		Assert.Equal(9, skus.Stock);
		Assert.Equal(0, skus.LockStock);
		Assert.Equal(0, skus.SalesVolume);
	}

	[Fact]
	public void 超时关单_非正数分钟数时回落到配置值()
	{
		SetMallConfig("MallSettings:ClosePendingMinutes", "30");
		long orderId = MallTestSupport.AddOrder(_db.Db, "CFGMIN-1", OrderStatusEnum.None, DbNow().AddMinutes(-60.0), 100001L);
		int actual = _state.CloseExpiredPendingOrders(0);
		Assert.Equal(1, actual);
		Assert.Equal(OrderStatusEnum.Cancel, _db.Db.Queryable<OMSOrder>().First((OMSOrder x) => x.Id == orderId).OrderStatus);
	}

	private static void SetMallConfig(string key, string value)
	{
		InternalApp.Configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string>
		{
			{ "MallDb", "0" },
			{ key, value }
		}).Build();
	}

	[Fact]
	public async Task 销售总额_空表返回零_不因SUM为NULL出错()
	{
		SalesTotalDto result = await _order.GetTotalSales(new OMSOrderQueryDto());
		Assert.NotNull(result);
		Assert.Equal(0m, result.TotalSales);
		Assert.Equal(0, result.OrderCount);
	}

	[Fact]
	public async Task 销售总额_按商品口径统计_不含运费()
	{
		ISqlSugarClient db = _db.Db;
		DateTime createTime = DbNow();
		long? memberId = 100001L;
		decimal? totalAmount = 20m;
		long orderId = MallTestSupport.AddOrder(db, "SALES-1", OrderStatusEnum.TobeShipped, createTime, memberId, null, DeliveryStatusEnum.NotDelivered, 0, null, 30m, totalAmount, 10m);
		(from o in _db.Db.Updateable<OMSOrder>().SetColumns((OMSOrder o) => new OMSOrder
			{
				PayTime = DbNow()
			})
			where o.Id == orderId
			select o).ExecuteCommand();
		SalesTotalDto result = await _order.GetTotalSales(new OMSOrderQueryDto());
		Assert.Equal(20m, result.TotalSales);
		Assert.Equal(1, result.OrderCount);
	}

	[Fact]
	public void 支付成功_流转为待发货并写入支付流水()
	{
		long productId = MallTestSupport.AddProduct(_db.Db, "支付测试商品");
		long num = MallTestSupport.AddSku(_db.Db, productId, 10m, 5, 2);
		long num2 = MallTestSupport.AddOrder(_db.Db, "PAY-OK-1", OrderStatusEnum.None, DateTime.Now, 100001L, null, DeliveryStatusEnum.NotDelivered, 0, null, 20m);
		OMSOrder oMSOrder = _state.PayOrderByOrderNo("PAY-OK-1", PayTypeEnum.Wechat, "wx-trade-1", null, 2000L);
		Assert.Equal(OrderStatusEnum.TobeShipped, oMSOrder.OrderStatus);
		Assert.Equal("wx-trade-1", oMSOrder.TransactionId);
		OMSPayment oMSPayment = _db.Db.Queryable<OMSPayment>().First((OMSPayment x) => x.OrderNo == "PAY-OK-1");
		Assert.NotNull(oMSPayment);
		Assert.Equal(1, oMSPayment.Status);
		Assert.Equal("wx-trade-1", oMSPayment.ChannelTradeNo);
	}

	[Fact]
	public void 支付回调金额不符_拒绝支付且订单保持待付款()
	{
		long productId = MallTestSupport.AddProduct(_db.Db, "金额校验商品");
		long num = MallTestSupport.AddSku(_db.Db, productId, 10m, 5, 2);
		long orderId = MallTestSupport.AddOrder(_db.Db, "PAY-BAD-1", OrderStatusEnum.None, DateTime.Now, 100001L, null, DeliveryStatusEnum.NotDelivered, 0, null, 20m);
		Assert.Throws<CustomException>(() => _state.PayOrderByOrderNo("PAY-BAD-1", PayTypeEnum.Wechat, "wx-trade-bad", null, 1L));
		Assert.Equal(OrderStatusEnum.None, _db.Db.Queryable<OMSOrder>().First((OMSOrder x) => x.Id == orderId).OrderStatus);
		Assert.False(_db.Db.Queryable<OMSPayment>().Any((OMSPayment x) => x.OrderNo == "PAY-BAD-1"));
	}

	[Fact]
	public void 取消已支付订单_退款状态为退款中且支付流水保持已支付()
	{
		long productId = MallTestSupport.AddProduct(_db.Db, "取消退款状态商品");
		long skuId = MallTestSupport.AddSku(_db.Db, productId, 10m, 7, 3);
		long orderId = MallTestSupport.AddOrder(_db.Db, "CXL-PAID-1", OrderStatusEnum.TobeShipped, DbNow(), 100001L, null, DeliveryStatusEnum.NotDelivered, 0, null, 30m);
		MallTestSupport.AddOrderItem(_db.Db, orderId, skuId, 3, 10m);
		long paymentId = MallTestSupport.AddPayment(_db.Db, "CXL-PAID-1", orderId, PayTypeEnum.Wechat, 30m, PaymentStatusEnum.Paid);
		_state.CancelOrder(orderId);
		OMSOrder oMSOrder = _db.Db.Queryable<OMSOrder>().First((OMSOrder x) => x.Id == orderId);
		Assert.Equal(OrderStatusEnum.Cancel, oMSOrder.OrderStatus);
		Assert.Equal(RefundStatusEnum.Refunding, oMSOrder.RefundStatus);
		Assert.Equal(1, _db.Db.Queryable<OMSPayment>().First((OMSPayment x) => x.Id == paymentId).Status);
	}

	[Fact]
	public void 确认退款完成_退款状态与支付流水置为已退款且不再变动库存()
	{
		long productId = MallTestSupport.AddProduct(_db.Db, "确认退款商品");
		long skuId = MallTestSupport.AddSku(_db.Db, productId, 10m, 7, 3);
		long orderId = MallTestSupport.AddOrder(_db.Db, "CFM-1", OrderStatusEnum.TobeShipped, DbNow(), 100001L, null, DeliveryStatusEnum.NotDelivered, 0, null, 30m);
		MallTestSupport.AddOrderItem(_db.Db, orderId, skuId, 3, 10m);
		MallTestSupport.AddPayment(_db.Db, "CFM-1", orderId, PayTypeEnum.Wechat, 30m, PaymentStatusEnum.Paid);
		_state.CancelOrder(orderId);
		Assert.Equal(10, _db.Db.Queryable<Skus>().First((Skus x) => x.SkuId == skuId).Stock);
		int actual = _state.RefundOrder(new OMSOrder
		{
			OrderNo = "CFM-1"
		});
		Assert.Equal(1, actual);
		OMSOrder oMSOrder = _db.Db.Queryable<OMSOrder>().First((OMSOrder x) => x.Id == orderId);
		Assert.Equal(RefundStatusEnum.Refunded, oMSOrder.RefundStatus);
		Assert.Equal(OrderStatusEnum.Cancel, oMSOrder.OrderStatus);
		Assert.Equal(3, _db.Db.Queryable<OMSPayment>().First((OMSPayment x) => x.OrderNo == "CFM-1").Status);
		Skus skus = _db.Db.Queryable<Skus>().First((Skus x) => x.SkuId == skuId);
		Assert.Equal(10, skus.Stock);
		Assert.Equal(0, skus.LockStock);
	}

	[Fact]
	public void 确认退款完成_重复调用被拒且流水不重复推进()
	{
		long productId = MallTestSupport.AddProduct(_db.Db, "重复确认商品");
		long skuId = MallTestSupport.AddSku(_db.Db, productId, 10m, 3, 2);
		long num = MallTestSupport.AddOrder(_db.Db, "CFM-2", OrderStatusEnum.TobeShipped, DbNow(), 100001L, null, DeliveryStatusEnum.NotDelivered, 0, null, 20m);
		MallTestSupport.AddOrderItem(_db.Db, num, skuId, 2, 10m);
		MallTestSupport.AddPayment(_db.Db, "CFM-2", num, PayTypeEnum.Wechat, 20m, PaymentStatusEnum.Paid);
		_state.CancelOrder(num);
		_state.RefundOrder(new OMSOrder
		{
			OrderNo = "CFM-2"
		});
		Assert.Throws<CustomException>(() => _state.RefundOrder(new OMSOrder
		{
			OrderNo = "CFM-2"
		}));
		Assert.Equal(5, _db.Db.Queryable<Skus>().First((Skus x) => x.SkuId == skuId).Stock);
	}

	[Fact]
	public void 支付回调路由_只认领纯数字订单号()
	{
		MallWechatPayHandler mallWechatPayHandler = new MallWechatPayHandler(_state);
		Assert.True(mallWechatPayHandler.CanHandle("123456789012345678"));
		Assert.False(mallWechatPayHandler.CanHandle("TO20261001001"));
		Assert.False(mallWechatPayHandler.CanHandle("AB123"));
		Assert.False(mallWechatPayHandler.CanHandle(null));
		Assert.False(mallWechatPayHandler.CanHandle(""));
	}

	[Fact]
	public void 超时关单_同时关闭预支付流水()
	{
		long productId = MallTestSupport.AddProduct(_db.Db, "超时关单流水商品");
		long skuId = MallTestSupport.AddSku(_db.Db, productId, 10m, 7, 3);
		long orderId = MallTestSupport.AddOrder(_db.Db, "EXPPAY-1", OrderStatusEnum.None, DbNow().AddMinutes(-60.0), 100001L, null, DeliveryStatusEnum.NotDelivered, 0, null, 30m);
		MallTestSupport.AddOrderItem(_db.Db, orderId, skuId, 3, 10m);
		long paymentId = MallTestSupport.AddPayment(_db.Db, "EXPPAY-1", orderId, PayTypeEnum.Wechat, 30m, PaymentStatusEnum.Prepay);
		int actual = _state.CloseExpiredPendingOrders();
		Assert.Equal(1, actual);
		Assert.Equal(2, _db.Db.Queryable<OMSPayment>().First((OMSPayment x) => x.Id == paymentId).Status);
	}

	[Fact]
	public void 删除订单_待发货先取消回补再软删_且不因无效Id中断()
	{
		long productId = MallTestSupport.AddProduct(_db.Db, "删除测试商品");
		long skuId = MallTestSupport.AddSku(_db.Db, productId, 10m, 7, 3);
		long orderId = MallTestSupport.AddOrder(_db.Db, "DEL-1", OrderStatusEnum.TobeShipped, DbNow(), 100001L, null, DeliveryStatusEnum.NotDelivered, 0, null, 30m);
		MallTestSupport.AddOrderItem(_db.Db, orderId, skuId, 3, 10m);
		int actual = _order.DeleteOrders(new long[2] { orderId, 999999L });
		Assert.Equal(1, actual);
		OMSOrder oMSOrder = _db.Db.Queryable<OMSOrder>().First((OMSOrder x) => x.Id == orderId);
		Assert.Equal(1, oMSOrder.IsDelete);
		Assert.Equal(OrderStatusEnum.Cancel, oMSOrder.OrderStatus);
		Assert.Equal(RefundStatusEnum.Refunding, oMSOrder.RefundStatus);
		Skus skus = _db.Db.Queryable<Skus>().First((Skus x) => x.SkuId == skuId);
		Assert.Equal(10, skus.Stock);
		Assert.Equal(0, skus.LockStock);
	}

	[Fact]
	public async Task 销售统计_按商品口径聚合_运费不计入GMV()
	{
		DateTime now = DbNow();
		ISqlSugarClient db = _db.Db;
		DateTime createTime = now;
		long? memberId = 100001L;
		decimal? totalAmount = 100m;
		MallTestSupport.AddOrder(db, "STAT-1", OrderStatusEnum.Completed, createTime, memberId, null, DeliveryStatusEnum.NotDelivered, 0, null, 110m, totalAmount, 10m);
		ISqlSugarClient db2 = _db.Db;
		DateTime createTime2 = now;
		long? memberId2 = 100002L;
		totalAmount = 100m;
		MallTestSupport.AddOrder(db2, "STAT-2", OrderStatusEnum.Completed, createTime2, memberId2, null, DeliveryStatusEnum.NotDelivered, 0, null, 110m, totalAmount, 10m);
		(from it in _db.Db.Updateable<OMSOrder>().SetColumns((OMSOrder it) => new OMSOrder
			{
				PayTime = now,
				PayAmount = 110m,
				TotalAmount = 100m,
				FreightAmount = 10m
			})
			where it.OrderNo == "STAT-1" || it.OrderNo == "STAT-2"
			select it).ExecuteCommand();
		OMSOrderQueryDto query = new OMSOrderQueryDto
		{
			BeginCreateTime = now.AddDays(-1.0),
			EndCreateTime = now.AddDays(1.0)
		};
		SalesTotalDto total = await _order.GetTotalSales(query);
		Assert.Equal(200m, ReadDecimal(total, "TotalSales"));
		Assert.Equal(2, ReadInt(total, "OrderCount"));
		dynamic trend = await _order.GetSaleTreandByDay(query);
		int days = 0;
		decimal trendSales = 0m;
		foreach (object row in trend)
		{
			trendSales += ReadDecimal(row, "TotalSales");
			days++;
		}
		Assert.Equal(1, days);
		Assert.Equal(200m, trendSales);
	}

	private static decimal ReadDecimal(object source, string propertyName)
	{
		PropertyInfo propertyInfo = source?.GetType().GetProperty(propertyName);
		Assert.NotNull(propertyInfo);
		return Convert.ToDecimal(propertyInfo.GetValue(source));
	}

	private static int ReadInt(object source, string propertyName)
	{
		PropertyInfo propertyInfo = source?.GetType().GetProperty(propertyName);
		Assert.NotNull(propertyInfo);
		return Convert.ToInt32(propertyInfo.GetValue(source));
	}
}
