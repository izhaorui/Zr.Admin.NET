using System.Collections.Generic;
using Xunit;
using ZR.Mall.Model;
using ZR.Mall.Model.Dto;
using ZR.Mall.Service;
using ZR.Model;

namespace ZR.Tests;

[Collection("WfTests")]
public class MallCatalogTests
{
	private readonly WfTestDb _db;

	public MallCatalogTests(WfTestDb db)
	{
		_db = db;
		_db.Ensure();
		MallTestSupport.EnsureTables(_db.Db);
		MallTestSupport.Clean(_db.Db);
	}

	[Fact]
	public void 商品编辑_字段白名单_请求体越权字段不被写入()
	{
		long pid = MallTestSupport.AddProduct(_db.Db, "白名单商品");
		long skuId = MallTestSupport.AddSku(_db.Db, pid, 10m, 5, salesVolume: 5);
		ProductService productService = new ProductService(new SkusService(), new ProductSpecService());
		ProductDto dto = new ProductDto
		{
			ProductId = pid,
			ProductName = "白名单商品-改名",
			IsDelete = 1,
			TotalSalesVolume = 999,
			Skus = new List<SkusDto>
			{
				new SkusDto
				{
					SkuId = skuId,
					ProductId = pid,
					Price = 10m,
					Stock = 5,
					Specs = new List<ProductSpecGroup>()
				}
			},
			Spec = new List<ProductSpecDto>()
		};
		productService.UpdateShoppingProduct(dto);
		Product product = _db.Db.Queryable<Product>().First((Product p) => p.ProductId == pid);
		Assert.Equal("白名单商品-改名", product.ProductName);
		Assert.Equal(0, product.IsDelete);
		Assert.Equal(5, product.TotalSalesVolume);
	}

	[Fact]
	public void 品牌列表_按名称模糊匹配()
	{
		_db.Db.Insertable(new Brand
		{
			Name = "小米科技"
		}).ExecuteCommand();
		_db.Db.Insertable(new Brand
		{
			Name = "华为技术"
		}).ExecuteCommand();
		BrandService brandService = new BrandService();
		PagedInfo<BrandDto> list = brandService.GetList(new ShopBrandQueryDto
		{
			Name = "小米",
			PageNum = 1,
			PageSize = 10
		});
		Assert.Single(list.Result);
		Assert.Equal("小米科技", list.Result[0].Name);
	}

	[Fact]
	public void 品牌列表_名称精确片段仍可命中多条()
	{
		_db.Db.Insertable(new Brand
		{
			Name = "测试品牌甲"
		}).ExecuteCommand();
		_db.Db.Insertable(new Brand
		{
			Name = "测试品牌乙"
		}).ExecuteCommand();
		BrandService brandService = new BrandService();
		PagedInfo<BrandDto> list = brandService.GetList(new ShopBrandQueryDto
		{
			Name = "测试品牌",
			PageNum = 1,
			PageSize = 10
		});
		Assert.Equal(2, list.Result.Count);
	}
}
