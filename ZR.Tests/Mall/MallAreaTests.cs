using System;
using System.Collections.Generic;
using System.Linq;
using Xunit;
using ZR.Mall.Model.Dto;
using ZR.Mall.Service;
using ZR.Model.Public;
using ZR.ServiceCore.SqlSugar;

namespace ZR.Tests;

[Collection("WfTests")]
public class MallAreaTests : IDisposable
{
	private readonly WfTestDb _db = new WfTestDb();

	private readonly AreaService _area;

	public MallAreaTests()
	{
		MallTestSupport.EnsureTables(_db.Db);
		MallTestSupport.EnsureMainDbTables(_db.Db);
		MallTestSupport.SeedAreas(_db.Db);
		_area = new AreaService();
	}

	public void Dispose()
	{
	}

	[Fact]
	public void 种子灌数_应写入三级全量数据()
	{
		int actual = _db.Db.Queryable<Area>().Count((Area x) => x.Level == 1);
		int actual2 = _db.Db.Queryable<Area>().Count((Area x) => x.Level == 2);
		int num = _db.Db.Queryable<Area>().Count((Area x) => x.Level == 3);
		Assert.Equal(31, actual);
		Assert.Equal(341, actual2);
		Assert.True(num > 3000, $"区县数异常：{num}");
	}

	[Fact]
	public void 种子灌数_应逐级回填父级Id()
	{
		Area area = _db.Db.Queryable<Area>().First((Area x) => x.AreaCode == "33");
		Area area2 = _db.Db.Queryable<Area>().First((Area x) => x.AreaCode == "3301");
		Area area3 = _db.Db.Queryable<Area>().First((Area x) => x.AreaCode == "330106");
		Assert.Equal("浙江省", area.Name);
		Assert.Equal(0L, area.ParentId);
		Assert.Equal(area.Id, area2.ParentId);
		Assert.Equal(area2.Id, area3.ParentId);
	}

	[Fact]
	public void 种子灌数_直辖市应替换占位名()
	{
		Area area = _db.Db.Queryable<Area>().First((Area x) => x.AreaCode == "11");
		Area area2 = _db.Db.Queryable<Area>().First((Area x) => x.AreaCode == "1101");
		Assert.Equal("北京市", area.Name);
		Assert.Equal("北京市", area2.Name);
		Assert.Equal(area.Id, area2.ParentId);
	}

	[Fact]
	public void 种子灌数_重庆同名市级应合并为一条且取较小编码()
	{
		Area area = _db.Db.Queryable<Area>().First((Area x) => x.AreaCode == "50");
		Area area2 = _db.Db.Queryable<Area>().First((Area x) => x.AreaCode == "5001");
		Assert.Equal("重庆市", area2.Name);
		Assert.Equal(area.Id, area2.ParentId);
		Assert.Equal(1, _db.Db.Queryable<Area>().Count((Area x) => x.Level == 2 && x.ParentCode == "50" && x.Name == "重庆市"));
		Assert.True(_db.Db.Queryable<Area>().Count((Area x) => x.ParentCode == "5001") >= 38);
	}

	[Fact]
	public void 种子灌数_不设区地级市应保留九位街道编码()
	{
		Area area = _db.Db.Queryable<Area>().First((Area x) => x.AreaCode == "4419");
		Area area2 = _db.Db.Queryable<Area>().First((Area x) => x.AreaCode == "441900003");
		Assert.Equal("东莞市", area.Name);
		Assert.Equal(3, area2.Level);
		Assert.Equal(area.Id, area2.ParentId);
	}

	[Fact]
	public void 灌数_重复执行应幂等跳过()
	{
		int expected = _db.Db.Queryable<Area>().Count();
		bool condition = MainDbReferenceSeed.EnsureAreas(_db.Db);
		Assert.False(condition);
		Assert.Equal(expected, _db.Db.Queryable<Area>().Count());
	}

	[Fact]
	public void 解析_编码齐全时直接命中并回填标准名()
	{
		AreaCodesDto areaCodesDto = _area.ResolveCodes(new AreaQueryDto
		{
			Province = "浙江省",
			ProvinceCode = "33",
			City = "杭州市",
			CityCode = "3301",
			District = "西湖区",
			DistrictCode = "330106"
		});
		Assert.Equal("33", areaCodesDto.ProvinceCode);
		Assert.Equal("3301", areaCodesDto.CityCode);
		Assert.Equal("330106", areaCodesDto.DistrictCode);
		Assert.Equal("浙江省", areaCodesDto.ProvinceName);
		Assert.Equal("杭州市", areaCodesDto.CityName);
		Assert.Equal("西湖区", areaCodesDto.DistrictName);
		Assert.True(areaCodesDto.DistrictId > 0);
	}

	[Fact]
	public void 解析_无编码时按名称逐级反查()
	{
		AreaCodesDto areaCodesDto = _area.ResolveCodes(new AreaQueryDto
		{
			Province = "浙江省",
			City = "杭州市",
			District = "西湖区"
		});
		Assert.Equal("33", areaCodesDto.ProvinceCode);
		Assert.Equal("3301", areaCodesDto.CityCode);
		Assert.Equal("330106", areaCodesDto.DistrictCode);
	}

	[Fact]
	public void 解析_重名区县应按父级限定避免归错省份()
	{
		AreaCodesDto areaCodesDto = _area.ResolveCodes(new AreaQueryDto
		{
			Province = "甘肃省",
			City = "兰州市",
			District = "城关区"
		});
		AreaCodesDto areaCodesDto2 = _area.ResolveCodes(new AreaQueryDto
		{
			Province = "江苏省",
			City = "南京市",
			District = "鼓楼区"
		});
		Assert.Equal("620102", areaCodesDto.DistrictCode);
		Assert.Equal("320106", areaCodesDto2.DistrictCode);
		Assert.NotEqual(areaCodesDto.ProvinceCode, areaCodesDto2.ProvinceCode);
	}

	[Fact]
	public void 解析_编码层级不符时应退回按名称反查()
	{
		AreaCodesDto areaCodesDto = _area.ResolveCodes(new AreaQueryDto
		{
			Province = "浙江省",
			ProvinceCode = "33",
			City = "杭州市",
			CityCode = "33"
		});
		Assert.Equal("33", areaCodesDto.ProvinceCode);
		Assert.Equal("3301", areaCodesDto.CityCode);
		Assert.Equal("杭州市", areaCodesDto.CityName);
	}

	[Fact]
	public void 解析_编码可用但与名称矛盾时应以编码为准并自愈上级()
	{
		AreaCodesDto areaCodesDto = _area.ResolveCodes(new AreaQueryDto
		{
			Province = "浙江省",
			ProvinceCode = "33",
			City = "南京市",
			CityCode = "3201"
		});
		Assert.Equal("3201", areaCodesDto.CityCode);
		Assert.Equal("南京市", areaCodesDto.CityName);
		Assert.Equal("32", areaCodesDto.ProvinceCode);
		Assert.Equal("江苏省", areaCodesDto.ProvinceName);
	}

	[Fact]
	public void 解析_区码应优先于冲突的市码与省码()
	{
		AreaCodesDto areaCodesDto = _area.ResolveCodes(new AreaQueryDto
		{
			Province = "江苏省",
			ProvinceCode = "32",
			City = "苏州市",
			CityCode = "3205",
			District = "姑苏区",
			DistrictCode = "320508"
		});
		Assert.Equal("320508", areaCodesDto.DistrictCode);
		Assert.Equal("3205", areaCodesDto.CityCode);
		Assert.Equal("苏州市", areaCodesDto.CityName);
		Assert.Equal("32", areaCodesDto.ProvinceCode);
		Assert.Equal("江苏省", areaCodesDto.ProvinceName);
	}

	[Fact]
	public void 解析_市名与所属省不符时不应被误挂到该省()
	{
		AreaCodesDto areaCodesDto = _area.ResolveCodes(new AreaQueryDto
		{
			Province = "浙江省",
			ProvinceCode = "33",
			City = "南京市"
		});
		Assert.Equal("33", areaCodesDto.ProvinceCode);
		Assert.Null(areaCodesDto.CityCode);
		Assert.Equal(0L, areaCodesDto.CityId);
	}

	[Fact]
	public void 解析_省级查不到时应放弃下级而非报错()
	{
		AreaCodesDto areaCodesDto = _area.ResolveCodes(new AreaQueryDto
		{
			Province = "不存在的省",
			City = "不存在的市",
			District = "不存在的区"
		});
		Assert.Null(areaCodesDto.ProvinceCode);
		Assert.Null(areaCodesDto.CityCode);
		Assert.Null(areaCodesDto.DistrictCode);
		Assert.Equal(0L, areaCodesDto.ProvinceId);
	}

	[Fact]
	public void 解析_区查不到时应保留省市编码()
	{
		AreaCodesDto areaCodesDto = _area.ResolveCodes(new AreaQueryDto
		{
			Province = "浙江省",
			City = "杭州市",
			District = "已撤销的某某区"
		});
		Assert.Equal("33", areaCodesDto.ProvinceCode);
		Assert.Equal("3301", areaCodesDto.CityCode);
		Assert.Null(areaCodesDto.DistrictCode);
	}

	[Fact]
	public void 地区树_应按父级懒加载并标记是否有下级()
	{
		List<AreaTreeDto> children = _area.GetChildren(0L);
		Assert.Equal(31, children.Count);
		Assert.All(children, (AreaTreeDto p) =>
		{
			Assert.True(p.HasChildren);
		});
		AreaTreeDto areaTreeDto = children.First((AreaTreeDto x) => x.AreaCode == "33");
		List<AreaTreeDto> children2 = _area.GetChildren(areaTreeDto.Id);
		Assert.NotEmpty(children2);
		Assert.All(children2, (AreaTreeDto c) =>
		{
			Assert.True(c.HasChildren);
		});
		AreaTreeDto areaTreeDto2 = children2.First((AreaTreeDto x) => x.AreaCode == "3301");
		List<AreaTreeDto> children3 = _area.GetChildren(areaTreeDto2.Id);
		Assert.NotEmpty(children3);
		Assert.All(children3, (AreaTreeDto d) =>
		{
			Assert.False(d.HasChildren);
		});
	}

	[Fact]
	public void 地区树_不存在的父级应返回空列表()
	{
		Assert.Empty(_area.GetChildren(999999L));
	}

	[Fact]
	public void 批量按编码查询_应返回编码到节点的映射()
	{
		Dictionary<string, Area> byCodes = _area.GetByCodes(new string[4] { "33", "3301", "330106", "不存在的编码" });
		Assert.Equal(3, byCodes.Count);
		Assert.Equal("浙江省", byCodes["33"].Name);
		Assert.Equal("杭州市", byCodes["3301"].Name);
		Assert.Equal("西湖区", byCodes["330106"].Name);
	}

	[Fact]
	public void 批量按编码查询_入参为空应返回空字典()
	{
		Assert.Empty(_area.GetByCodes(null));
		Assert.Empty(_area.GetByCodes(new string[0]));
	}

	[Fact]
	public void 按编码取单条_空值与未命中应返回null()
	{
		Assert.Null(_area.GetByCode(null));
		Assert.Null(_area.GetByCode("  "));
		Assert.Null(_area.GetByCode("999999"));
	}
}
