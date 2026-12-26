using System;
using Moq;
using SqlSugar;
using Xunit;
using ZR.Mall.Enum;
using ZR.Mall.Model;
using ZR.Mall.Service;
using ZR.ServiceCore.Member;
using ZR.ServiceCore.Services;

namespace ZR.Tests;

[Collection("WfTests")]
public class MallAutoConfirmReceiptTests : IDisposable
{
	private readonly WfTestDb _db = new WfTestDb();

	private readonly OMSOrderStateService _state;

	private static DateTime Now => DateTime.Now;

	public MallAutoConfirmReceiptTests()
	{
		MallTestSupport.EnsureTables(_db.Db);
		MallTestSupport.Clean(_db.Db);
		_state = new OMSOrderStateService(new OMSPaymentService(), new OMSOrderLogService(), Mock.Of<ISmsCodeLogService>(), Mock.Of<IMemberService>());
	}

	public void Dispose()
	{
	}

	[Fact]
	public void 自动确认_已发货超期应置为已完成并写日志()
	{
		ISqlSugarClient db = _db.Db;
		DateTime createTime = Now.AddDays(-30.0);
		DateTime? shipTime = Now.AddDays(-10.0);
		long id = MallTestSupport.AddOrder(db, "AUTO1", OrderStatusEnum.Shipped, createTime, null, null, DeliveryStatusEnum.NotDelivered, 0, null, 0m, null, 0m, 0m, 0m, 0m, shipTime);
		Assert.Equal(1, _state.AutoConfirmReceipt());
		OMSOrder oMSOrder = _db.Db.Queryable<OMSOrder>().First((OMSOrder x) => x.Id == id);
		Assert.Equal(OrderStatusEnum.Completed, oMSOrder.OrderStatus);
		Assert.NotNull(oMSOrder.ConfirmTime);
		Assert.True(_db.Db.Queryable<OMSOrderLog>().Any((OMSOrderLog x) => x.OrderId == id && x.OperType == "AUTO_CONFIRM" && x.Operator == "system"));
	}

	[Fact]
	public void 自动确认_未超期不应处理()
	{
		ISqlSugarClient db = _db.Db;
		DateTime createTime = Now.AddDays(-1.0);
		DateTime? shipTime = Now.AddDays(-1.0);
		long id = MallTestSupport.AddOrder(db, "AUTO2", OrderStatusEnum.Shipped, createTime, null, null, DeliveryStatusEnum.NotDelivered, 0, null, 0m, null, 0m, 0m, 0m, 0m, shipTime);
		Assert.Equal(0, _state.AutoConfirmReceipt());
		Assert.Equal(OrderStatusEnum.Shipped, _db.Db.Queryable<OMSOrder>().First((OMSOrder x) => x.Id == id).OrderStatus);
	}

	[Fact]
	public void 自动确认_非已发货状态不应被误改()
	{
		long pending = MallTestSupport.AddOrder(_db.Db, "AUTO3", OrderStatusEnum.None, Now.AddDays(-30.0));
		long toShip = MallTestSupport.AddOrder(_db.Db, "AUTO4", OrderStatusEnum.TobeShipped, Now.AddDays(-30.0));
		long completed = MallTestSupport.AddOrder(_db.Db, "AUTO5", OrderStatusEnum.Completed, Now.AddDays(-30.0));
		long cancelled = MallTestSupport.AddOrder(_db.Db, "AUTO6", OrderStatusEnum.Cancel, Now.AddDays(-30.0));
		long closed = MallTestSupport.AddOrder(_db.Db, "AUTO7", OrderStatusEnum.Closed, Now.AddDays(-30.0));
		Assert.Equal(0, _state.AutoConfirmReceipt());
		Assert.Equal(OrderStatusEnum.None, _db.Db.Queryable<OMSOrder>().First((OMSOrder x) => x.Id == pending).OrderStatus);
		Assert.Equal(OrderStatusEnum.TobeShipped, _db.Db.Queryable<OMSOrder>().First((OMSOrder x) => x.Id == toShip).OrderStatus);
		Assert.Equal(OrderStatusEnum.Completed, _db.Db.Queryable<OMSOrder>().First((OMSOrder x) => x.Id == completed).OrderStatus);
		Assert.Equal(OrderStatusEnum.Cancel, _db.Db.Queryable<OMSOrder>().First((OMSOrder x) => x.Id == cancelled).OrderStatus);
		Assert.Equal(OrderStatusEnum.Closed, _db.Db.Queryable<OMSOrder>().First((OMSOrder x) => x.Id == closed).OrderStatus);
	}

	[Fact]
	public void 自动确认_重复执行应幂等且只写一条日志()
	{
		ISqlSugarClient db = _db.Db;
		DateTime createTime = Now.AddDays(-30.0);
		DateTime? shipTime = Now.AddDays(-10.0);
		MallTestSupport.AddOrder(db, "AUTO8", OrderStatusEnum.Shipped, createTime, null, null, DeliveryStatusEnum.NotDelivered, 0, null, 0m, null, 0m, 0m, 0m, 0m, shipTime);
		Assert.Equal(1, _state.AutoConfirmReceipt());
		Assert.Equal(0, _state.AutoConfirmReceipt());
		Assert.Equal(1, _db.Db.Queryable<OMSOrderLog>().Count((OMSOrderLog x) => x.OperType == "AUTO_CONFIRM"));
	}

	[Fact]
	public void 自动确认_发货时间为空时按创建时间兜底()
	{
		long id = MallTestSupport.AddOrder(_db.Db, "AUTO9", OrderStatusEnum.Shipped, Now.AddDays(-30.0));
		Assert.Equal(1, _state.AutoConfirmReceipt());
		Assert.Equal(OrderStatusEnum.Completed, _db.Db.Queryable<OMSOrder>().First((OMSOrder x) => x.Id == id).OrderStatus);
	}

	[Fact]
	public void 自动确认_不应改动库存()
	{
		long productId = MallTestSupport.AddProduct(_db.Db, "自动确认商品");
		long skuId = MallTestSupport.AddSku(_db.Db, productId, 10m, 5, 0, null, 3);
		ISqlSugarClient db = _db.Db;
		DateTime createTime = Now.AddDays(-30.0);
		DateTime? shipTime = Now.AddDays(-10.0);
		long orderId = MallTestSupport.AddOrder(db, "AUTO10", OrderStatusEnum.Shipped, createTime, null, null, DeliveryStatusEnum.NotDelivered, 0, null, 0m, null, 0m, 0m, 0m, 0m, shipTime);
		MallTestSupport.AddOrderItem(_db.Db, orderId, skuId, 2, 10m);
		Assert.Equal(1, _state.AutoConfirmReceipt());
		Skus skus = _db.Db.Queryable<Skus>().First((Skus x) => x.SkuId == skuId);
		Assert.Equal(5, skus.Stock);
		Assert.Equal(0, skus.LockStock);
		Assert.Equal(3, skus.SalesVolume);
	}
}
