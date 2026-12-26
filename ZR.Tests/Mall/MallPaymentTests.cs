using System.Collections.Generic;
using Xunit;
using ZR.Mall.Enum;
using ZR.Mall.Model;
using ZR.Mall.Service;

namespace ZR.Tests;

[Collection("WfTests")]
public class MallPaymentTests
{
	private readonly WfTestDb _db;

	private readonly OMSPaymentService _payment;

	public MallPaymentTests(WfTestDb db)
	{
		_db = db;
		_db.Ensure();
		MallTestSupport.EnsureTables(_db.Db);
		MallTestSupport.Clean(_db.Db);
		_payment = new OMSPaymentService();
	}

	[Fact]
	public void 预支付_同一订单同渠道重复调用_只保留一条并更新凭证()
	{
		OMSOrder order = new OMSOrder
		{
			Id = 1L,
			OrderNo = "PRE-1",
			PayAmount = 12.5m
		};
		OMSPayment oMSPayment = _payment.CreatePrepay(order, PayTypeEnum.Wechat, "https://pay/1");
		OMSPayment oMSPayment2 = _payment.CreatePrepay(order, PayTypeEnum.Wechat, "https://pay/2");
		List<OMSPayment> list = (from x in _db.Db.Queryable<OMSPayment>()
			where x.OrderNo == "PRE-1" && x.IsDelete == 0
			select x).ToList();
		Assert.Single(list);
		Assert.Equal(oMSPayment.Id, oMSPayment2.Id);
		Assert.Equal("https://pay/2", list[0].PrepayData);
		Assert.Equal(0, list[0].Status);
	}

	[Fact]
	public void 预支付_同一订单不同渠道_各自保留一条()
	{
		OMSOrder order = new OMSOrder
		{
			Id = 1L,
			OrderNo = "PRE-2",
			PayAmount = 8m
		};
		_payment.CreatePrepay(order, PayTypeEnum.Wechat, "w");
		_payment.CreatePrepay(order, PayTypeEnum.Alipay, "a");
		Assert.Equal(2, (from x in _db.Db.Queryable<OMSPayment>()
			where x.OrderNo == "PRE-2" && x.IsDelete == 0
			select x).Count());
	}

	[Fact]
	public void 预支付_订单主表快照为空时也能按订单号与渠道定位()
	{
		OMSOrder order = new OMSOrder
		{
			Id = 0L,
			OrderNo = "PRE-3",
			PayAmount = 1m
		};
		_payment.CreatePrepay(order, PayTypeEnum.Mock, "m");
		OMSPayment oMSPayment = _db.Db.Queryable<OMSPayment>().First((OMSPayment x) => x.OrderNo == "PRE-3");
		Assert.NotNull(oMSPayment);
		Assert.Equal(0, oMSPayment.PayType);
		Assert.Equal(1m, oMSPayment.Amount);
	}
}
