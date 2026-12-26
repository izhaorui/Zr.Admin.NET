using System;
using System.Collections.Generic;
using Infrastructure;
using Microsoft.Extensions.Configuration;
using SqlSugar;
using ZR.Mall.Enum;
using ZR.Mall.Model;
using ZR.Model.Enum;
using ZR.Model.Public;
using ZR.ServiceCore.SqlSugar;

namespace ZR.Tests;

internal static class MallTestSupport
{
	internal static readonly Type[] MallTypes = new Type[14]
	{
		typeof(Product),
		typeof(ProductSpec),
		typeof(Skus),
		typeof(Category),
		typeof(Brand),
		typeof(OMSOrder),
		typeof(OMSOrderItem),
		typeof(OMSOrderLog),
		typeof(OMSPayment),
		typeof(MMSUserAddress),
		typeof(SpecTemplate),
		typeof(FreightTemplate),
		typeof(FreightTemplateExcludeRegion),
		typeof(OMSAfterSale)
	};

	internal static readonly Type[] MainDbTypes = new Type[1] { typeof(Area) };

	internal static void SeedAreas(ISqlSugarClient db)
	{
		MainDbReferenceSeed.EnsureAreas(db);
	}

	internal static void EnsureConfig(string afterSaleDays = null)
	{
		Dictionary<string, string> dictionary = new Dictionary<string, string> { { "MallDb", "0" } };
		if (afterSaleDays != null)
		{
			dictionary["MallSettings:AfterSaleDays"] = afterSaleDays;
		}
		InternalApp.Configuration = new ConfigurationBuilder().AddInMemoryCollection(dictionary).Build();
	}

	internal static void EnsureTables(ISqlSugarClient db)
	{
		EnsureConfig();
		db.CodeFirst.InitTables(MallTypes);
	}

	internal static void EnsureMainDbTables(ISqlSugarClient db)
	{
		EnsureConfig();
		DbMigrationService.EnsureEntitySchemas(db, MainDbTypes);
	}

	internal static void Clean(ISqlSugarClient db)
	{
		db.Deleteable<OMSAfterSale>().ExecuteCommand();
		db.Deleteable<OMSOrderLog>().ExecuteCommand();
		db.Deleteable<OMSOrderItem>().ExecuteCommand();
		db.Deleteable<OMSPayment>().ExecuteCommand();
		db.Deleteable<OMSOrder>().ExecuteCommand();
		db.Deleteable<MMSUserAddress>().ExecuteCommand();
		db.Deleteable<Skus>().ExecuteCommand();
		db.Deleteable<ProductSpec>().ExecuteCommand();
		db.Deleteable<Product>().ExecuteCommand();
		db.Deleteable<Category>().ExecuteCommand();
		db.Deleteable<Brand>().ExecuteCommand();
		db.Deleteable<SpecTemplate>().ExecuteCommand();
		db.Deleteable<FreightTemplateExcludeRegion>().ExecuteCommand();
		db.Deleteable<FreightTemplate>().ExecuteCommand();
	}

	internal static long AddProduct(ISqlSugarClient db, string name, SaleStatus saleStatus = SaleStatus.OnSale, PurchaseLimit purchaseLimit = null, ProductTypeEnum productType = ProductTypeEnum.Physical)
	{
		return db.Insertable(new Product
		{
			ProductName = name,
			SaleStatus = saleStatus,
			ProductType = productType,
			IsDelete = 0,
			ImageUrls = string.Empty,
			MainImage = string.Empty,
			PurchaseLimit = (purchaseLimit ?? new PurchaseLimit()),
			AddTime = DateTime.Now
		}).ExecuteReturnBigIdentity();
	}

	internal static long AddSku(ISqlSugarClient db, long productId, decimal price, int stock, int lockStock = 0, string specCombination = null, int salesVolume = 0)
	{
		return db.Insertable(new Skus
		{
			ProductId = productId,
			Price = price,
			Stock = stock,
			LockStock = lockStock,
			SalesVolume = salesVolume,
			IsDelete = 0,
			SpecCombination = specCombination
		}).ExecuteReturnBigIdentity();
	}

	internal static long AddOrder(ISqlSugarClient db, string orderNo, OrderStatusEnum status, DateTime createTime, long? memberId = null, string phone = null, DeliveryStatusEnum delivery = DeliveryStatusEnum.NotDelivered, int isDelete = 0, DateTime? cancelTime = null, decimal payAmount = 0m, decimal? totalAmount = null, decimal freightAmount = 0m, decimal discountAmount = 0m, decimal integralAmount = 0m, decimal refundAmount = 0m, DateTime? shipTime = null, ProductTypeEnum orderType = ProductTypeEnum.Physical, DateTime? confirmTime = null)
	{
		return db.Insertable(new OMSOrder
		{
			OrderNo = orderNo,
			OrderStatus = status,
			DeliveryStatus = delivery,
			RefundStatus = RefundStatusEnum.None,
			OrderType = orderType,
			CreateTime = createTime,
			CancelTime = cancelTime,
			ShipTime = shipTime,
			ConfirmTime = confirmTime,
			MemberId = memberId,
			GuestPhone = phone,
			TotalAmount = (totalAmount ?? payAmount),
			FreightAmount = freightAmount,
			DiscountAmount = discountAmount,
			IntegralAmount = integralAmount,
			PayAmount = payAmount,
			RefundAmount = refundAmount,
			IsDelete = isDelete
		}).ExecuteReturnBigIdentity();
	}

	internal static void AddOrderItem(ISqlSugarClient db, long orderId, long skuId, int quantity, decimal unitPrice)
	{
		db.Insertable(new OMSOrderItem
		{
			OrderId = orderId,
			SkuId = skuId,
			ProductId = 0L,
			ProductName = "测试商品",
			Quantity = quantity,
			UnitPrice = unitPrice,
			TotalPrice = unitPrice * (decimal)quantity,
			AddTime = DateTime.Now
		}).ExecuteCommand();
	}

	internal static long AddPayment(ISqlSugarClient db, string orderNo, long orderId, PayTypeEnum payType, decimal amount, PaymentStatusEnum status)
	{
		DateTime date = db.GetDate();
		return db.Insertable(new OMSPayment
		{
			OrderNo = orderNo,
			OrderId = orderId,
			PayType = (int)payType,
			Amount = amount,
			Status = (int)status,
			CreateTime = date,
			PayTime = ((status == PaymentStatusEnum.Paid) ? new DateTime?(date) : ((DateTime?)null))
		}).ExecuteReturnBigIdentity();
	}

	internal static long AddFreightTemplate(ISqlSugarClient db, string name, FreightChargeTypeEnum chargeType = FreightChargeTypeEnum.ByPiece, decimal freight = 10m, decimal firstPiece = 1m, decimal addPiece = 1m, decimal firstWeight = 1m, decimal addWeight = 1m, decimal freeShippingThreshold = 0m, int isDefault = 0)
	{
		return db.Insertable(new FreightTemplate
		{
			TemplateName = name,
			ChargeType = (int)chargeType,
			FirstPiece = firstPiece,
			AddPiece = addPiece,
			FirstWeight = firstWeight,
			AddWeight = addWeight,
			Freight = freight,
			FreeShippingThreshold = freeShippingThreshold,
			IsDefault = isDefault
		}).ExecuteReturnBigIdentity();
	}

	internal static void AddExcludeRegion(ISqlSugarClient db, long templateId, string areaCode, string areaName, AreaLevelEnum level = AreaLevelEnum.City)
	{
		db.Insertable(new FreightTemplateExcludeRegion
		{
			TemplateId = templateId,
			AreaCode = areaCode,
			AreaName = areaName,
			Level = (int)level
		}).ExecuteCommand();
	}
}
