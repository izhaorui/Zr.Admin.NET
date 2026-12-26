using System;
using Infrastructure;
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
public class MallAfterSaleTests : IDisposable
{
	private const long MemberId = 1001L;

	private const long OtherMemberId = 1002L;

	private readonly WfTestDb _db = new WfTestDb();

	private readonly OMSAfterSaleService _afterSale;

	private readonly OMSOrderStateService _orderState;

	private static DateTime Now => DateTime.Now;

	public MallAfterSaleTests()
	{
		MallTestSupport.EnsureTables(_db.Db);
		MallTestSupport.Clean(_db.Db);
		_orderState = new OMSOrderStateService(new OMSPaymentService(), new OMSOrderLogService(), Mock.Of<ISmsCodeLogService>(), Mock.Of<IMemberService>());
		_afterSale = new OMSAfterSaleService(_orderState);
		SnowFlakeSingle.WorkId = 3;
	}

	public void Dispose()
	{
	}

	private long AddPaidOrder(string orderNo, OrderStatusEnum status = OrderStatusEnum.TobeShipped, decimal payAmount = 100m)
	{
		return MallTestSupport.AddOrder(_db.Db, orderNo, status, Now.AddDays(-1.0), 1001L, null, DeliveryStatusEnum.NotDelivered, 0, null, payAmount);
	}

	private static AfterSaleApplyDto ApplyDto(long orderId, AfterSaleTypeEnum type = AfterSaleTypeEnum.RefundOnly, decimal amount = 50m)
	{
		return new AfterSaleApplyDto
		{
			OrderId = orderId,
			Type = type,
			ApplyAmount = amount,
			Reason = "不想要了"
		};
	}

	private static AfterSaleAuditDto AuditDto(long id, bool approved, string remark = null)
	{
		return new AfterSaleAuditDto
		{
			Id = id,
			Approved = approved,
			AuditRemark = remark
		};
	}

	private OMSAfterSale Row(long id)
	{
		return _db.Db.Queryable<OMSAfterSale>().First((OMSAfterSale x) => x.Id == id);
	}

	private OMSOrder Order(long id)
	{
		return _db.Db.Queryable<OMSOrder>().First((OMSOrder x) => x.Id == id);
	}

	[Fact]
	public void 申请_别人的订单应被拒()
	{
		long orderId = AddPaidOrder("AS1");
		CustomException ex = Assert.Throws<CustomException>(() => _afterSale.Apply(1002L, ApplyDto(orderId)));
		Assert.Contains("无权限", ex.Message);
		Assert.Equal(0, _db.Db.Queryable<OMSAfterSale>().Count());
	}

	[Fact]
	public void 申请_未付款订单应被拒()
	{
		long orderId = AddPaidOrder("AS2", OrderStatusEnum.None);
		CustomException ex = Assert.Throws<CustomException>(() => _afterSale.Apply(1001L, ApplyDto(orderId)));
		Assert.Contains("不支持申请售后", ex.Message);
	}

	[Fact]
	public void 申请_未发货不能选退货退款()
	{
		long orderId = AddPaidOrder("AS3");
		CustomException ex = Assert.Throws<CustomException>(() => _afterSale.Apply(1001L, ApplyDto(orderId, AfterSaleTypeEnum.ReturnRefund)));
		Assert.Contains("尚未发货", ex.Message);
	}

	[Fact]
	public void 申请_金额超过可退余额应被拒()
	{
		long orderId = AddPaidOrder("AS4");
		CustomException ex = Assert.Throws<CustomException>(() => _afterSale.Apply(1001L, ApplyDto(orderId, AfterSaleTypeEnum.RefundOnly, 120m)));
		Assert.Contains("超过可退金额", ex.Message);
	}

	[Fact]
	public void 申请_同一订单不允许重复申请()
	{
		long orderId = AddPaidOrder("AS5");
		_afterSale.Apply(1001L, ApplyDto(orderId));
		CustomException ex = Assert.Throws<CustomException>(() => _afterSale.Apply(1001L, ApplyDto(orderId)));
		Assert.Contains("进行中的售后申请", ex.Message);
	}

	[Fact]
	public void 申请_非法售后类型应被拒()
	{
		long orderId = AddPaidOrder("AS19");
		AfterSaleApplyDto dto = ApplyDto(orderId);
		dto.Type = (AfterSaleTypeEnum)99;
		CustomException ex = Assert.Throws<CustomException>(() => _afterSale.Apply(1001L, dto));
		Assert.Contains("售后类型不正确", ex.Message);
		Assert.Equal(0, _db.Db.Queryable<OMSAfterSale>().Count());
	}

	[Fact]
	public void 申请_成功后应为待审核且带单号()
	{
		long num = AddPaidOrder("AS6");
		long id = _afterSale.Apply(1001L, ApplyDto(num, AfterSaleTypeEnum.RefundOnly, 30m));
		OMSAfterSale oMSAfterSale = Row(id);
		Assert.Equal(0, oMSAfterSale.Status);
		Assert.Equal(1, oMSAfterSale.Type);
		Assert.Equal(30m, oMSAfterSale.ApplyAmount);
		Assert.Equal(0m, oMSAfterSale.RefundAmount);
		Assert.False(string.IsNullOrWhiteSpace(oMSAfterSale.AfterSaleNo));
		Assert.Equal(num, oMSAfterSale.OrderId);
	}

	[Fact]
	public void 审核_驳回必须填原因()
	{
		long id = _afterSale.Apply(1001L, ApplyDto(AddPaidOrder("AS7")));
		CustomException ex = Assert.Throws<CustomException>(() => _afterSale.Audit(AuditDto(id, approved: false)));
		Assert.Contains("驳回时必须填写原因", ex.Message);
	}

	[Fact]
	public void 审核_仅退款通过后应进入待退款()
	{
		long id = _afterSale.Apply(1001L, ApplyDto(AddPaidOrder("AS8")));
		_afterSale.Audit(AuditDto(id, approved: true));
		Assert.Equal(4, Row(id).Status);
	}

	[Fact]
	public void 审核_退货退款通过后应进入待买家退货()
	{
		long id = _afterSale.Apply(1001L, ApplyDto(AddPaidOrder("AS9", OrderStatusEnum.Shipped), AfterSaleTypeEnum.ReturnRefund));
		_afterSale.Audit(AuditDto(id, approved: true));
		Assert.Equal(2, Row(id).Status);
	}

	[Fact]
	public void 审核_驳回后为终态且不可再登记退款()
	{
		long id = _afterSale.Apply(1001L, ApplyDto(AddPaidOrder("AS10")));
		_afterSale.Audit(AuditDto(id, approved: false, "不符合售后条件"));
		Assert.Equal(1, Row(id).Status);
		Assert.Throws<CustomException>(() => _afterSale.RegisterRefund(new AfterSaleRefundDto
		{
			Id = id,
			RefundAmount = 10m,
			RefundChannelNo = "WX1"
		}));
	}

	[Fact]
	public void 退货流程_填单号与商家收货应逐级推进()
	{
		long id = _afterSale.Apply(1001L, ApplyDto(AddPaidOrder("AS11", OrderStatusEnum.Shipped), AfterSaleTypeEnum.ReturnRefund));
		_afterSale.Audit(AuditDto(id, approved: true));
		_afterSale.FillReturnLogistics(1001L, new AfterSaleReturnDto
		{
			Id = id,
			ReturnCompany = "顺丰",
			ReturnNo = "SF123"
		});
		OMSAfterSale oMSAfterSale = Row(id);
		Assert.Equal(3, oMSAfterSale.Status);
		Assert.Equal("SF123", oMSAfterSale.ReturnNo);
		_afterSale.ConfirmReceive(id, "已收到，无破损");
		Assert.Equal(4, Row(id).Status);
	}

	[Fact]
	public void 退货流程_买家不能填别人的退货单号()
	{
		long id = _afterSale.Apply(1001L, ApplyDto(AddPaidOrder("AS12", OrderStatusEnum.Shipped), AfterSaleTypeEnum.ReturnRefund));
		_afterSale.Audit(AuditDto(id, approved: true));
		Assert.Throws<CustomException>(() => _afterSale.FillReturnLogistics(1002L, new AfterSaleReturnDto
		{
			Id = id,
			ReturnCompany = "顺丰",
			ReturnNo = "SF123"
		}));
	}

	[Fact]
	public void 撤销_待审核可撤销且之后不可再审核()
	{
		long id = _afterSale.Apply(1001L, ApplyDto(AddPaidOrder("AS13")));
		_afterSale.Cancel(id, 1001L);
		Assert.Equal(6, Row(id).Status);
		Assert.Throws<CustomException>(() => _afterSale.Audit(AuditDto(id, approved: true)));
	}

	[Fact]
	public void 登记退款_未审核的单应被拒()
	{
		long id = _afterSale.Apply(1001L, ApplyDto(AddPaidOrder("AS14")));
		CustomException ex = Assert.Throws<CustomException>(() => _afterSale.RegisterRefund(new AfterSaleRefundDto
		{
			Id = id,
			RefundAmount = 10m,
			RefundChannelNo = "WX1"
		}));
		Assert.Contains("仅「待退款」", ex.Message);
	}

	[Fact]
	public void 退款_仅退款未发货应关闭订单并回补可售库存()
	{
		long productId = MallTestSupport.AddProduct(_db.Db, "售后商品");
		long skuId = MallTestSupport.AddSku(_db.Db, productId, 50m, 5, 0, null, 2);
		long num = AddPaidOrder("AS15");
		MallTestSupport.AddOrderItem(_db.Db, num, skuId, 2, 50m);
		long id = _afterSale.Apply(1001L, ApplyDto(num, AfterSaleTypeEnum.RefundOnly, 100m));
		_afterSale.Audit(AuditDto(id, approved: true));
		_afterSale.RegisterRefund(new AfterSaleRefundDto
		{
			Id = id,
			RefundAmount = 100m,
			RefundChannelNo = "WX-REFUND-1"
		});
		OMSAfterSale oMSAfterSale = Row(id);
		Assert.Equal(5, oMSAfterSale.Status);
		Assert.Equal(100m, oMSAfterSale.RefundAmount);
		Assert.Equal("WX-REFUND-1", oMSAfterSale.RefundChannelNo);
		OMSOrder oMSOrder = Order(num);
		Assert.Equal(100m, oMSOrder.RefundAmount);
		Assert.Equal(RefundStatusEnum.Refunded, oMSOrder.RefundStatus);
		Assert.Equal(OrderStatusEnum.Closed, oMSOrder.OrderStatus);
		Skus skus = _db.Db.Queryable<Skus>().First((Skus x) => x.SkuId == skuId);
		Assert.Equal(7, skus.Stock);
		Assert.Equal(0, skus.SalesVolume);
	}

	[Fact]
	public void 退款_已发货仅退款不应回补库存且不改订单状态()
	{
		long productId = MallTestSupport.AddProduct(_db.Db, "售后商品2");
		long skuId = MallTestSupport.AddSku(_db.Db, productId, 50m, 5, 0, null, 2);
		long num = AddPaidOrder("AS16", OrderStatusEnum.Shipped);
		MallTestSupport.AddOrderItem(_db.Db, num, skuId, 2, 50m);
		long id = _afterSale.Apply(1001L, ApplyDto(num, AfterSaleTypeEnum.RefundOnly, 100m));
		_afterSale.Audit(AuditDto(id, approved: true));
		_afterSale.RegisterRefund(new AfterSaleRefundDto
		{
			Id = id,
			RefundAmount = 100m,
			RefundChannelNo = "WX2"
		});
		OMSOrder oMSOrder = Order(num);
		Assert.Equal(RefundStatusEnum.Refunded, oMSOrder.RefundStatus);
		Assert.Equal(OrderStatusEnum.Shipped, oMSOrder.OrderStatus);
		Skus skus = _db.Db.Queryable<Skus>().First((Skus x) => x.SkuId == skuId);
		Assert.Equal(5, skus.Stock);
		Assert.Equal(0, skus.SalesVolume);
	}

	[Fact]
	public void 退款_退货退款商家收货后应回补可售库存()
	{
		long productId = MallTestSupport.AddProduct(_db.Db, "售后商品3");
		long skuId = MallTestSupport.AddSku(_db.Db, productId, 50m, 5, 0, null, 2);
		long num = AddPaidOrder("AS17", OrderStatusEnum.Completed);
		MallTestSupport.AddOrderItem(_db.Db, num, skuId, 2, 50m);
		long id = _afterSale.Apply(1001L, ApplyDto(num, AfterSaleTypeEnum.ReturnRefund, 100m));
		_afterSale.Audit(AuditDto(id, approved: true));
		_afterSale.FillReturnLogistics(1001L, new AfterSaleReturnDto
		{
			Id = id,
			ReturnCompany = "顺丰",
			ReturnNo = "SF9"
		});
		_afterSale.ConfirmReceive(id, null);
		_afterSale.RegisterRefund(new AfterSaleRefundDto
		{
			Id = id,
			RefundAmount = 100m,
			RefundChannelNo = "WX3"
		});
		OMSOrder oMSOrder = Order(num);
		Assert.Equal(OrderStatusEnum.Completed, oMSOrder.OrderStatus);
		Assert.Equal(100m, oMSOrder.RefundAmount);
		Skus skus = _db.Db.Queryable<Skus>().First((Skus x) => x.SkuId == skuId);
		Assert.Equal(7, skus.Stock);
	}

	[Fact]
	public void 退款_累计退款额不得超过订单实付()
	{
		long num = AddPaidOrder("AS18", OrderStatusEnum.Shipped);
		long id = _afterSale.Apply(1001L, ApplyDto(num, AfterSaleTypeEnum.RefundOnly, 60m));
		_afterSale.Audit(AuditDto(id, approved: true));
		_afterSale.RegisterRefund(new AfterSaleRefundDto
		{
			Id = id,
			RefundAmount = 60m,
			RefundChannelNo = "WX4"
		});
		Assert.Equal(60m, Order(num).RefundAmount);
		long second = _afterSale.Apply(1001L, ApplyDto(num, AfterSaleTypeEnum.RefundOnly, 40m));
		_afterSale.Audit(AuditDto(second, approved: true));
		CustomException ex = Assert.Throws<CustomException>(() => _afterSale.RegisterRefund(new AfterSaleRefundDto
		{
			Id = second,
			RefundAmount = 50m,
			RefundChannelNo = "WX5"
		}));
		Assert.Contains("超过订单实付金额", ex.Message);
		Assert.Equal(60m, Order(num).RefundAmount);
		Assert.Equal(4, Row(second).Status);
	}
}
