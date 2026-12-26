using System;
using System.Collections.Generic;
using System.Net;
using System.Text.Json;
using Infrastructure;
using Infrastructure.Model;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Configuration;
using Moq;
using Xunit;
using ZR.Admin.WebApi.Controllers;
using ZR.Model;
using ZR.Model.System;
using ZR.Model.System.Dto;
using ZR.Model.System.Enums;
using ZR.ServiceCore.Services;
using ZR.ServiceCore.SqlSugar;

namespace ZR.Tests;

[Collection("WfTests")]
public class SsoTests
{
	private const string RedirectUri = "https://client.example.com/sso/callback";

	private const string AppName = "测试接入系统";

	private readonly WfTestDb _db;

	public SsoTests(WfTestDb db)
	{
		_db = db;
		_db.Ensure();
		DbMigrationService.EnsureEntitySchemas(_db.Db, new Type[2]
		{
			typeof(SysSsoApp),
			typeof(SysDept)
		});
		_db.Clean();
		_db.Db.Deleteable<SysSsoApp>().ExecuteCommand();
		_db.Db.Deleteable<SysDept>().ExecuteCommand();
	}

	private (SysSsoAppService Apps, SsoService Sso, SsoAppSecretDto App) NewApp(string redirectUris = "https://client.example.com/sso/callback", string allowFields = null, int status = 0, DateTime? expireTime = null, string appName = "测试接入系统", bool tenantActive = true)
	{
		SysSsoAppService sysSsoAppService = new SysSsoAppService();
		SsoAppSecretDto item = sysSsoAppService.CreateApp(new SsoAppEditDto
		{
			AppName = appName,
			RedirectUris = redirectUris,
			AllowFields = allowFields,
			Status = status,
			ExpireTime = expireTime
		});
		return (Apps: sysSsoAppService, Sso: NewSso(sysSsoAppService, tenantActive), App: item);
	}

	private static SsoService NewSso(SysSsoAppService apps, bool tenantActive = true)
	{
		Mock<ISysTenantService> mock = new Mock<ISysTenantService>();
		mock.Setup((ISysTenantService x) => x.IsTenantActive(It.IsAny<string>())).Returns(tenantActive);
		return new SsoService(apps, mock.Object);
	}

	private long AddUser(string userName = "sso_user", int status = 0, DelFlagEnum delFlag = DelFlagEnum.Normal, long deptId = 0L, string avatar = "https://cdn.example.com/avatar.png", string email = "sso.user@example.com", string phone = "13800001111", string nickName = "SSO 用户")
	{
		return _db.Db.Insertable(new SysUser
		{
			UserName = userName,
			NickName = nickName,
			Password = "not-used",
			Status = status,
			DelFlag = delFlag,
			DeptId = deptId,
			Avatar = avatar,
			Email = email,
			Phonenumber = phone
		}).ExecuteReturnIdentity();
	}

	private long AddDept(string deptName)
	{
		return _db.Db.Insertable(new SysDept
		{
			DeptName = deptName,
			ParentId = 0L,
			OrderNum = 1
		}).ExecuteReturnIdentity();
	}

	private static string IssueCode(SsoService sso, SsoAppSecretDto app, long userId, string redirectUri = "https://client.example.com/sso/callback", string state = null)
	{
		return sso.IssueCode(userId, new SsoCodeRequestDto
		{
			AppId = app.AppId,
			RedirectUri = redirectUri,
			State = state
		}).Code;
	}

	private static SsoUserInfoDto Exchange(SsoService sso, SsoAppSecretDto app, string code, string appSecret = null, string ip = "127.0.0.1")
	{
		return sso.ExchangeCode(new SsoTokenRequestDto
		{
			AppId = app.AppId,
			AppSecret = (appSecret ?? app.AppSecret),
			Code = code
		}, ip);
	}

	private static SsoAuthorizeController NewController(SsoService sso, string loginPageUrl = "https://admin.example.com/login")
	{
		Dictionary<string, string> dictionary = new Dictionary<string, string>();
		if (loginPageUrl != null)
		{
			dictionary["SsoSetting:LoginPageUrl"] = loginPageUrl;
		}
		SsoAuthorizeController ssoAuthorizeController = new SsoAuthorizeController(sso, new ConfigurationBuilder().AddInMemoryCollection(dictionary).Build());
		DefaultHttpContext defaultHttpContext = new DefaultHttpContext();
		defaultHttpContext.Connection.RemoteIpAddress = IPAddress.Loopback;
		ssoAuthorizeController.ControllerContext = new ControllerContext
		{
			HttpContext = defaultHttpContext
		};
		return ssoAuthorizeController;
	}

	private static JsonElement ReadData(IActionResult result)
	{
		ContentResult contentResult = Assert.IsType<ContentResult>(result);
		using JsonDocument jsonDocument = JsonDocument.Parse(contentResult.Content);
		return jsonDocument.RootElement.GetProperty("data").Clone();
	}

	[Fact]
	public void CreateApp_应生成应用标识与一次性密钥_库中只存哈希()
	{
		var (sysSsoAppService, _, ssoAppSecretDto) = NewApp();
		Assert.StartsWith("sso_", ssoAppSecretDto.AppId);
		Assert.Equal(48, ssoAppSecretDto.AppSecret.Length);
		Assert.True(ssoAppSecretDto.Id > 0);
		SysSsoApp byAppId = sysSsoAppService.GetByAppId(ssoAppSecretDto.AppId);
		Assert.NotNull(byAppId);
		Assert.Equal(sysSsoAppService.HashSecret(ssoAppSecretDto.AppId, ssoAppSecretDto.AppSecret), byAppId.AppSecretHash);
		Assert.NotEqual(ssoAppSecretDto.AppSecret, byAppId.AppSecretHash);
		Assert.DoesNotContain(ssoAppSecretDto.AppSecret, byAppId.AppSecretHash, StringComparison.OrdinalIgnoreCase);
	}

	[Theory]
	[InlineData(new object[] { null, "https://client.example.com/sso/callback" })]
	[InlineData(new object[] { " ", "https://client.example.com/sso/callback" })]
	[InlineData(new object[] { "测试接入系统", null })]
	[InlineData(new object[] { "测试接入系统", "  \r\n " })]
	public void CreateApp_应用名称或回调地址为空_应拒绝(string appName, string redirectUris)
	{
		SysSsoAppService apps = new SysSsoAppService();
		CustomException ex = Assert.Throws<CustomException>(() => apps.CreateApp(new SsoAppEditDto
		{
			AppName = appName,
			RedirectUris = redirectUris
		}));
		Assert.False(string.IsNullOrWhiteSpace(ex.Message));
	}

	[Theory]
	[InlineData(new object[] { "ftp://client.example.com/cb" })]
	[InlineData(new object[] { "/relative/cb" })]
	[InlineData(new object[] { "client.example.com/cb" })]
	[InlineData(new object[] { "https://client.example.com/cb#fragment" })]
	public void CreateApp_回调地址不是合法http绝对地址_应拒绝(string redirectUri)
	{
		SysSsoAppService apps = new SysSsoAppService();
		Assert.Throws<CustomException>(() => apps.CreateApp(new SsoAppEditDto
		{
			AppName = "测试接入系统",
			RedirectUris = redirectUri
		}));
	}

	[Fact]
	public void GetPageList_不应返回密钥哈希()
	{
		(SysSsoAppService Apps, SsoService Sso, SsoAppSecretDto App) tuple = NewApp();
		SysSsoAppService item = tuple.Apps;
		SsoAppSecretDto item2 = tuple.App;
		PagedInfo<SysSsoApp> pageList = item.GetPageList(new SsoAppQueryDto
		{
			AppId = item2.AppId,
			PageNum = 1,
			PageSize = 10
		});
		Assert.Equal(1, pageList.TotalNum);
		SysSsoApp sysSsoApp = Assert.Single(pageList.Result);
		Assert.Equal(item2.AppId, sysSsoApp.AppId);
		Assert.Null(sysSsoApp.AppSecretHash);
	}

	[Fact]
	public void UpdateApp_必须保留回调地址_且不改动密钥()
	{
		var (apps, sso, app) = NewApp();
		Assert.Throws<CustomException>(() => apps.UpdateApp(new SsoAppEditDto
		{
			Id = app.Id,
			AppName = "改名字",
			RedirectUris = string.Empty
		}));
		int actual = apps.UpdateApp(new SsoAppEditDto
		{
			Id = app.Id,
			AppName = "改名后",
			RedirectUris = "https://client.example.com/sso/callback2",
			AllowFields = "email,unknown,password",
			Status = 0
		});
		Assert.Equal(1, actual);
		SysSsoApp byAppId = apps.GetByAppId(app.AppId);
		Assert.Equal("改名后", byAppId.AppName);
		Assert.Equal("https://client.example.com/sso/callback2", byAppId.RedirectUris);
		Assert.Equal("email", byAppId.AllowFields);
		Assert.Equal(apps.HashSecret(app.AppId, app.AppSecret), byAppId.AppSecretHash);
		Assert.Throws<CustomException>(() => sso.ValidateAuthorize(app.AppId, "https://client.example.com/sso/callback", null));
		Assert.NotNull(sso.ValidateAuthorize(app.AppId, "https://client.example.com/sso/callback2", null));
	}

	[Fact]
	public void ResetSecret_旧密钥立即失效_新密钥可兑换()
	{
		(SysSsoAppService, SsoService, SsoAppSecretDto) tuple = NewApp();
		SysSsoAppService item = tuple.Item1;
		SsoService sso = tuple.Item2;
		SsoAppSecretDto app = tuple.Item3;
		long num = AddUser("sso_user", 0, DelFlagEnum.Normal, 0L);
		SsoAppSecretDto ssoAppSecretDto = item.ResetSecret(app.Id);
		Assert.Equal(app.AppId, ssoAppSecretDto.AppId);
		Assert.NotEqual(app.AppSecret, ssoAppSecretDto.AppSecret);
		string code1 = IssueCode(sso, app, num);
		CustomException ex = Assert.Throws<CustomException>(() => Exchange(sso, app, code1, app.AppSecret));
		Assert.Equal("应用校验失败", ex.Message);
		Assert.Equal(1L, CacheService.GetSsoTokenFail(app.AppId));
		string code2 = IssueCode(sso, app, num);
		SsoUserInfoDto ssoUserInfoDto = Exchange(sso, app, code2, ssoAppSecretDto.AppSecret);
		Assert.Equal(num, ssoUserInfoDto.UserId);
	}

	[Fact]
	public void DeleteApp_删除后授权预校验应失败()
	{
		var (sysSsoAppService, sso, app) = NewApp();
		Assert.Equal(1, sysSsoAppService.Delete(app.Id));
		Assert.Null(sysSsoAppService.GetByAppId(app.AppId));
		Assert.Throws<CustomException>(() => sso.ValidateAuthorize(app.AppId, "https://client.example.com/sso/callback", null));
	}

	[Fact]
	public void ValidateAuthorize_应用有效且回调精确匹配_应返回应用信息()
	{
		(SysSsoAppService Apps, SsoService Sso, SsoAppSecretDto App) tuple = NewApp();
		SsoService item = tuple.Sso;
		SsoAppSecretDto item2 = tuple.App;
		SsoAuthorizeInfoDto ssoAuthorizeInfoDto = item.ValidateAuthorize(item2.AppId, "  " + "https://client.example.com/sso/callback".ToUpperInvariant() + "  ", "state-1");
		Assert.Equal(item2.AppId, ssoAuthorizeInfoDto.AppId);
		Assert.Equal("测试接入系统", ssoAuthorizeInfoDto.AppName);
		Assert.Equal("https://client.example.com/sso/callback".ToUpperInvariant(), ssoAuthorizeInfoDto.RedirectUri);
		Assert.Equal("state-1", ssoAuthorizeInfoDto.State);
	}

	[Theory]
	[InlineData(new object[] { "https://client.example.com/sso/callback/extra" })]
	[InlineData(new object[] { "https://client.example.com.evil.com/sso/callback" })]
	[InlineData(new object[] { "https://client.example.com.evil.com/sso/callback?x=1" })]
	[InlineData(new object[] { "https://client.example.com:8443/sso/callback" })]
	[InlineData(new object[] { "http://client.example.com/sso/callback" })]
	[InlineData(new object[] { "https://client.example.com/sso/callbac" })]
	[InlineData(new object[] { "https://client.example.com/sso/callback?x=1" })]
	[InlineData(new object[] { "" })]
	[InlineData(null)]
	public void ValidateAuthorize_回调地址非精确匹配_应拒绝(string redirectUri)
	{
		(SysSsoAppService, SsoService, SsoAppSecretDto) tuple = NewApp();
		SsoService sso = tuple.Item2;
		SsoAppSecretDto app = tuple.Item3;
		CustomException ex = Assert.Throws<CustomException>(() => sso.ValidateAuthorize(app.AppId, redirectUri, null));
		Assert.Equal("回调地址未授权", ex.Message);
	}

	[Fact]
	public void ValidateAuthorize_应用不存在_应拒绝()
	{
		SsoService sso = NewApp().Sso;
		CustomException ex = Assert.Throws<CustomException>(() => sso.ValidateAuthorize("sso_missing", "https://client.example.com/sso/callback", null));
		Assert.Equal("应用不存在或已停用", ex.Message);
	}

	[Theory]
	[InlineData(new object[] { true })]
	[InlineData(new object[] { false })]
	public void ValidateAuthorize_应用停用或已过期_应拒绝(bool expired)
	{
		SsoService sso;
		SsoAppSecretDto app;
		if (!expired)
		{
			(SysSsoAppService, SsoService, SsoAppSecretDto) tuple = NewApp("https://client.example.com/sso/callback", null, 1);
			sso = tuple.Item2;
			app = tuple.Item3;
		}
		else
		{
			(SysSsoAppService, SsoService, SsoAppSecretDto) tuple = NewApp("https://client.example.com/sso/callback", null, 0, DateTime.Now.AddMinutes(-1.0));
			sso = tuple.Item2;
			app = tuple.Item3;
		}
		CustomException ex = Assert.Throws<CustomException>(() => sso.ValidateAuthorize(app.AppId, "https://client.example.com/sso/callback", null));
		Assert.Equal("应用不存在或已停用", ex.Message);
	}

	[Fact]
	public void IssueCode_未登录_应拒绝()
	{
		(SysSsoAppService, SsoService, SsoAppSecretDto) tuple = NewApp();
		SsoService sso = tuple.Item2;
		SsoAppSecretDto app = tuple.Item3;
		CustomException ex = Assert.Throws<CustomException>(() => sso.IssueCode(0L, new SsoCodeRequestDto
		{
			AppId = app.AppId,
			RedirectUri = "https://client.example.com/sso/callback"
		}));
		Assert.Equal("请先登录", ex.Message);
	}

	[Fact]
	public void IssueCode_回调地址未授权_应拒绝()
	{
		(SysSsoAppService, SsoService, SsoAppSecretDto) tuple = NewApp();
		SsoService sso = tuple.Item2;
		SsoAppSecretDto app = tuple.Item3;
		long uid = AddUser("sso_user", 0, DelFlagEnum.Normal, 0L);
		CustomException ex = Assert.Throws<CustomException>(() => sso.IssueCode(uid, new SsoCodeRequestDto
		{
			AppId = app.AppId,
			RedirectUri = "https://evil.example.com/cb"
		}));
		Assert.Equal("回调地址未授权", ex.Message);
	}

	[Fact]
	public void IssueCode_已登录_应签发60秒一次性码并拼好回跳地址()
	{
		(SysSsoAppService Apps, SsoService Sso, SsoAppSecretDto App) tuple = NewApp();
		SsoService item = tuple.Sso;
		SsoAppSecretDto item2 = tuple.App;
		long userId = AddUser("sso_user", 0, DelFlagEnum.Normal, 0L);
		SsoCodeResultDto ssoCodeResultDto = item.IssueCode(userId, new SsoCodeRequestDto
		{
			AppId = item2.AppId,
			RedirectUri = "https://client.example.com/sso/callback",
			State = "a b&c=d"
		});
		Assert.Equal(60, ssoCodeResultDto.ExpiresIn);
		Assert.Equal(32, ssoCodeResultDto.Code.Length);
		Assert.True(Guid.TryParseExact(ssoCodeResultDto.Code, "N", out var _));
		Assert.Equal("https://client.example.com/sso/callback?code=" + ssoCodeResultDto.Code + "&state=a%20b%26c%3Dd", ssoCodeResultDto.RedirectUri);
		Assert.Equal("a b&c=d", ssoCodeResultDto.State);
	}

	[Fact]
	public void IssueCode_回调地址已带查询串_应以and拼接()
	{
		(SysSsoAppService Apps, SsoService Sso, SsoAppSecretDto App) tuple = NewApp("https://client.example.com/sso/callback?from=erp");
		SsoService item = tuple.Sso;
		SsoAppSecretDto item2 = tuple.App;
		long userId = AddUser("sso_user", 0, DelFlagEnum.Normal, 0L);
		SsoCodeResultDto ssoCodeResultDto = item.IssueCode(userId, new SsoCodeRequestDto
		{
			AppId = item2.AppId,
			RedirectUri = "https://client.example.com/sso/callback?from=erp"
		});
		Assert.StartsWith("https://client.example.com/sso/callback?from=erp&code=", ssoCodeResultDto.RedirectUri);
		Assert.DoesNotContain("state=", ssoCodeResultDto.RedirectUri);
	}

	[Fact]
	public void ExchangeCode_成功_只返回基础字段()
	{
		(SysSsoAppService Apps, SsoService Sso, SsoAppSecretDto App) tuple = NewApp();
		SsoService item = tuple.Sso;
		SsoAppSecretDto item2 = tuple.App;
		long deptId = AddDept("研发部");
		long num = AddUser("sso_basic", 0, DelFlagEnum.Normal, deptId);
		SsoUserInfoDto ssoUserInfoDto = Exchange(item, item2, IssueCode(item, item2, num));
		Assert.Equal(num, ssoUserInfoDto.UserId);
		Assert.Equal("sso_basic", ssoUserInfoDto.UserName);
		Assert.Equal("0", ssoUserInfoDto.TenantId);
		Assert.Null(ssoUserInfoDto.NickName);
		Assert.Null(ssoUserInfoDto.Avatar);
		Assert.Null(ssoUserInfoDto.Email);
		Assert.Null(ssoUserInfoDto.Phone);
		Assert.Null(ssoUserInfoDto.DeptId);
		Assert.Null(ssoUserInfoDto.DeptName);
	}

	[Fact]
	public void ExchangeCode_开启扩展字段_按白名单下发()
	{
		(SysSsoAppService Apps, SsoService Sso, SsoAppSecretDto App) tuple = NewApp("https://client.example.com/sso/callback", "profile, email;phone,avatar,dept,password,role");
		SysSsoAppService item = tuple.Apps;
		SsoService item2 = tuple.Sso;
		SsoAppSecretDto item3 = tuple.App;
		long num = AddDept("研发部");
		long userId = AddUser("sso_fields", 0, DelFlagEnum.Normal, num);
		SsoUserInfoDto ssoUserInfoDto = Exchange(item2, item3, IssueCode(item2, item3, userId));
		Assert.Equal("SSO 用户", ssoUserInfoDto.NickName);
		Assert.Equal("https://cdn.example.com/avatar.png", ssoUserInfoDto.Avatar);
		Assert.Equal(num, ssoUserInfoDto.DeptId);
		Assert.Equal("研发部", ssoUserInfoDto.DeptName);
		Assert.Equal("sso.user@example.com", ssoUserInfoDto.Email);
		Assert.Equal("13800001111", ssoUserInfoDto.Phone);
		Assert.Equal("profile,email,phone", item.GetByAppId(item3.AppId).AllowFields);
	}

	[Fact]
	public void ExchangeCode_授权码只能使用一次()
	{
		(SysSsoAppService, SsoService, SsoAppSecretDto) tuple = NewApp();
		SsoService sso = tuple.Item2;
		SsoAppSecretDto app = tuple.Item3;
		long num = AddUser("sso_user", 0, DelFlagEnum.Normal, 0L);
		string code = IssueCode(sso, app, num);
		SsoUserInfoDto ssoUserInfoDto = Exchange(sso, app, code);
		Assert.Equal(num, ssoUserInfoDto.UserId);
		CustomException ex = Assert.Throws<CustomException>(() => Exchange(sso, app, code));
		Assert.Equal("授权码无效或已过期", ex.Message);
	}

	[Fact]
	public void ExchangeCode_授权码不能跨应用兑换()
	{
		(SysSsoAppService, SsoService, SsoAppSecretDto) tuple = NewApp();
		SsoService sso = tuple.Item2;
		SsoAppSecretDto item = tuple.Item3;
		SsoAppSecretDto appB = NewApp("https://client.example.com/sso/callback", null, 0, null, "另一个接入系统").App;
		long userId = AddUser("sso_user", 0, DelFlagEnum.Normal, 0L);
		string code = IssueCode(sso, item, userId);
		CustomException ex = Assert.Throws<CustomException>(() => Exchange(sso, appB, code));
		Assert.Equal("授权码无效或已过期", ex.Message);
	}

	[Fact]
	public void ExchangeCode_参数不完整_应拒绝()
	{
		(SysSsoAppService, SsoService, SsoAppSecretDto) tuple = NewApp();
		SsoService sso = tuple.Item2;
		SsoAppSecretDto app = tuple.Item3;
		Assert.Throws<CustomException>(() => sso.ExchangeCode(new SsoTokenRequestDto
		{
			AppId = app.AppId,
			AppSecret = app.AppSecret
		}, "127.0.0.1"));
	}

	[Fact]
	public void ExchangeCode_授权码不存在_应拒绝()
	{
		(SysSsoAppService, SsoService, SsoAppSecretDto) tuple = NewApp();
		SsoService sso = tuple.Item2;
		SsoAppSecretDto app = tuple.Item3;
		CustomException ex = Assert.Throws<CustomException>(() => Exchange(sso, app, Guid.NewGuid().ToString("N")));
		Assert.Equal("授权码无效或已过期", ex.Message);
	}

	[Fact]
	public void ExchangeCode_密钥错误应累计失败次数_成功后清零()
	{
		(SysSsoAppService, SsoService, SsoAppSecretDto) tuple = NewApp();
		SsoService sso = tuple.Item2;
		SsoAppSecretDto app = tuple.Item3;
		long num = AddUser("sso_user", 0, DelFlagEnum.Normal, 0L);
		string code = IssueCode(sso, app, num);
		CustomException ex = Assert.Throws<CustomException>(() => Exchange(sso, app, code, "WRONG-SECRET"));
		Assert.Equal("应用校验失败", ex.Message);
		Assert.Equal(1L, CacheService.GetSsoTokenFail(app.AppId));
		SsoUserInfoDto ssoUserInfoDto = Exchange(sso, app, code);
		Assert.Equal(num, ssoUserInfoDto.UserId);
		Assert.Equal(0L, CacheService.GetSsoTokenFail(app.AppId));
	}

	[Fact]
	public void ExchangeCode_连续失败达到上限_应限流()
	{
		(SysSsoAppService, SsoService, SsoAppSecretDto) tuple = NewApp();
		SsoService sso = tuple.Item2;
		SsoAppSecretDto app = tuple.Item3;
		long userId = AddUser("sso_user", 0, DelFlagEnum.Normal, 0L);
		string code = IssueCode(sso, app, userId);
		for (int i = 0; i < 20; i++)
		{
			Assert.Throws<CustomException>(() => Exchange(sso, app, code, "WRONG-SECRET"));
		}
		Assert.True(CacheService.GetSsoTokenFail(app.AppId) >= 20);
		CustomException ex = Assert.Throws<CustomException>(() => Exchange(sso, app, code));
		Assert.Equal("请求过于频繁，请稍后再试", ex.Message);
	}

	[Theory]
	[InlineData(new object[]
	{
		1,
		DelFlagEnum.Normal
	})]
	[InlineData(new object[]
	{
		0,
		DelFlagEnum.Deleted
	})]
	public void ExchangeCode_用户停用或已删除_应拒绝(int status, DelFlagEnum delFlag)
	{
		(SysSsoAppService, SsoService, SsoAppSecretDto) tuple = NewApp();
		SsoService sso = tuple.Item2;
		SsoAppSecretDto app = tuple.Item3;
		long userId = AddUser("sso_user", status, delFlag, 0L);
		string code = IssueCode(sso, app, userId);
		CustomException ex = Assert.Throws<CustomException>(() => Exchange(sso, app, code));
		Assert.Equal("用户不存在或已停用", ex.Message);
	}

	[Fact]
	public void ExchangeCode_授权码签发后应用被停用_应拒绝()
	{
		(SysSsoAppService, SsoService, SsoAppSecretDto) tuple = NewApp();
		SysSsoAppService item = tuple.Item1;
		SsoService sso = tuple.Item2;
		SsoAppSecretDto app = tuple.Item3;
		long userId = AddUser("sso_user", 0, DelFlagEnum.Normal, 0L);
		string code = IssueCode(sso, app, userId);
		item.UpdateApp(new SsoAppEditDto
		{
			Id = app.Id,
			AppName = "测试接入系统",
			RedirectUris = "https://client.example.com/sso/callback",
			Status = 1
		});
		CustomException ex = Assert.Throws<CustomException>(() => Exchange(sso, app, code));
		Assert.Equal("应用校验失败", ex.Message);
	}

	[Fact]
	public void ExchangeCode_租户不可用_应拒绝()
	{
		(SysSsoAppService, SsoService, SsoAppSecretDto) tuple = NewApp("https://client.example.com/sso/callback", null, 0, null, "测试接入系统", tenantActive: false);
		SsoService sso = tuple.Item2;
		SsoAppSecretDto app = tuple.Item3;
		long userId = AddUser("sso_user", 0, DelFlagEnum.Normal, 0L);
		string code = IssueCode(sso, app, userId);
		CustomException ex = Assert.Throws<CustomException>(() => Exchange(sso, app, code));
		Assert.Equal("所属租户不可用", ex.Message);
	}

	[Fact]
	public void Authorize_配置了登录页_应带应用参数跳转登录页()
	{
		(SysSsoAppService Apps, SsoService Sso, SsoAppSecretDto App) tuple = NewApp();
		SsoService item = tuple.Sso;
		SsoAppSecretDto item2 = tuple.App;
		SsoAuthorizeController ssoAuthorizeController = NewController(item, "https://admin.example.com/login?lang=zh");
		RedirectResult redirectResult = Assert.IsType<RedirectResult>(ssoAuthorizeController.Authorize(item2.AppId, "https://client.example.com/sso/callback", "s t&x"));
		string expected = "https://admin.example.com/login?lang=zh&ssoAppId=" + Uri.EscapeDataString(item2.AppId) + "&ssoAppName=" + Uri.EscapeDataString("测试接入系统") + "&ssoRedirectUri=" + Uri.EscapeDataString("https://client.example.com/sso/callback") + "&state=" + Uri.EscapeDataString("s t&x");
		Assert.Equal(expected, redirectResult.Url);
	}

	[Fact]
	public void Authorize_未配置登录页_应提示配置缺失()
	{
		(SysSsoAppService, SsoService, SsoAppSecretDto) tuple = NewApp();
		SsoService item = tuple.Item2;
		SsoAppSecretDto app = tuple.Item3;
		SsoAuthorizeController controller = NewController(item, null);
		CustomException ex = Assert.Throws<CustomException>(() => controller.Authorize(app.AppId, "https://client.example.com/sso/callback", null));
		Assert.Contains("SsoSetting:LoginPageUrl", ex.Message);
	}

	[Fact]
	public void Authorize_回调地址未授权_应拒绝()
	{
		(SysSsoAppService, SsoService, SsoAppSecretDto) tuple = NewApp();
		SsoService item = tuple.Item2;
		SsoAppSecretDto app = tuple.Item3;
		SsoAuthorizeController controller = NewController(item);
		Assert.Throws<CustomException>(() => controller.Authorize(app.AppId, "https://evil.example.com/cb", null));
	}

	[Fact]
	public void GetAppInfo_应返回应用信息且不含密钥()
	{
		(SysSsoAppService Apps, SsoService Sso, SsoAppSecretDto App) tuple = NewApp();
		SsoService item = tuple.Sso;
		SsoAppSecretDto item2 = tuple.App;
		SsoAuthorizeController ssoAuthorizeController = NewController(item);
		ContentResult contentResult = Assert.IsType<ContentResult>(ssoAuthorizeController.GetAppInfo(item2.AppId, "https://client.example.com/sso/callback", "st"));
		JsonElement jsonElement = ReadData(contentResult);
		Assert.Equal(item2.AppId, jsonElement.GetProperty("appId").GetString());
		Assert.Equal("测试接入系统", jsonElement.GetProperty("appName").GetString());
		Assert.Equal("https://client.example.com/sso/callback", jsonElement.GetProperty("redirectUri").GetString());
		Assert.Equal("st", jsonElement.GetProperty("state").GetString());
		Assert.DoesNotContain("secret", contentResult.Content, StringComparison.OrdinalIgnoreCase);
	}

	[Fact]
	public void IssueCode_未携带登录信息_应拒绝()
	{
		(SysSsoAppService, SsoService, SsoAppSecretDto) tuple = NewApp();
		SsoService item = tuple.Item2;
		SsoAppSecretDto app = tuple.Item3;
		SsoAuthorizeController controller = NewController(item);
		CustomException ex = Assert.Throws<CustomException>(() => controller.IssueCode(new SsoCodeRequestDto
		{
			AppId = app.AppId,
			RedirectUri = "https://client.example.com/sso/callback"
		}));
		Assert.Equal("请先登录", ex.Message);
	}

	[Fact]
	public void IssueCode_已登录_应返回一次性授权码与回跳地址()
	{
		(SysSsoAppService Apps, SsoService Sso, SsoAppSecretDto App) tuple = NewApp();
		SsoService item = tuple.Sso;
		SsoAppSecretDto item2 = tuple.App;
		long userId = AddUser("sso_user", 0, DelFlagEnum.Normal, 0L);
		SsoAuthorizeController ssoAuthorizeController = NewController(item);
		ssoAuthorizeController.HttpContext.Items["__CurrentUser"] = new LoginUser
		{
			UserId = userId,
			UserName = "sso_user"
		};
		JsonElement jsonElement = ReadData(ssoAuthorizeController.IssueCode(new SsoCodeRequestDto
		{
			AppId = item2.AppId,
			RedirectUri = "https://client.example.com/sso/callback",
			State = "st"
		}));
		Assert.Equal(60, jsonElement.GetProperty("expiresIn").GetInt32());
		Assert.Equal("st", jsonElement.GetProperty("state").GetString());
		Assert.StartsWith("https://client.example.com/sso/callback?code=", jsonElement.GetProperty("redirectUri").GetString());
	}

	[Fact]
	public void Token_应使用客户端IP兑换用户信息()
	{
		(SysSsoAppService Apps, SsoService Sso, SsoAppSecretDto App) tuple = NewApp("https://client.example.com/sso/callback", "profile");
		SsoService item = tuple.Sso;
		SsoAppSecretDto item2 = tuple.App;
		long num = AddUser("sso_token", 0, DelFlagEnum.Normal, 0L);
		string code = IssueCode(item, item2, num);
		SsoAuthorizeController ssoAuthorizeController = NewController(item);
		JsonElement jsonElement = ReadData(ssoAuthorizeController.Token(new SsoTokenRequestDto
		{
			AppId = item2.AppId,
			AppSecret = item2.AppSecret,
			Code = code
		}));
		Assert.Equal(num, jsonElement.GetProperty("userId").GetInt64());
		Assert.Equal("sso_token", jsonElement.GetProperty("userName").GetString());
		Assert.Equal("SSO 用户", jsonElement.GetProperty("nickName").GetString());
		Assert.Equal("0", jsonElement.GetProperty("tenantId").GetString());
	}
}
