using System;
using System.Collections.Generic;
using System.Linq;
using Infrastructure;
using Infrastructure.Helper;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Localization;
using Moq;
using SqlSugar;
using Xunit;
using ZR.Model.System;
using ZR.Model.System.Dto;
using ZR.ServiceCore.Email;
using ZR.ServiceCore.Resources;
using ZR.ServiceCore.Services;
using ZR.ServiceCore.SqlSugar;

namespace ZR.Tests;

[Collection("WfTests")]
public class SysLoginServiceTests
{
	private readonly WfTestDb _db;

	public SysLoginServiceTests(WfTestDb db)
	{
		_db = db;
		_db.Ensure();
		TwoFactorTestSupport.EnsureTables(_db.Db);
		DbMigrationService.EnsureEntitySchemas(_db.Db, new Type[1] { typeof(SysLogininfor) });
		TwoFactorTestSupport.Clean(_db.Db);
		_db.Db.Deleteable<SysLogininfor>().ExecuteCommand();
	}

	private static (SysLoginService Login, SysTwoFactorService Tf, Mock<ISysUserMsgService> Msg) CreateServices(ISqlSugarClient db)
	{
		Mock<ISysUserMsgService> mock = new Mock<ISysUserMsgService>();
		ISysWebAuthnService webAuthnService = Mock.Of<ISysWebAuthnService>();
		SysTwoFactorService sysTwoFactorService = new SysTwoFactorService(TwoFactorTestSupport.FakeUserService(db), mock.Object, webAuthnService, Mock.Of<IEmailSendService>());
		DefaultHttpContext defaultHttpContext = new DefaultHttpContext();
		defaultHttpContext.Request.Headers["User-Agent"] = "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 Chrome/120.0 Safari/537.36";
		Mock<IHttpContextAccessor> mock2 = new Mock<IHttpContextAccessor>();
		mock2.SetupGet((IHttpContextAccessor a) => a.HttpContext).Returns(defaultHttpContext);
		Mock<IStringLocalizer<SharedResource>> mock3 = new Mock<IStringLocalizer<SharedResource>>();
		mock3.Setup((IStringLocalizer<SharedResource> l) => l[It.IsAny<string>()]).Returns((string key) => new LocalizedString(key, key));
		Mock<ISysRoleService> mock4 = new Mock<ISysRoleService>();
		mock4.Setup((ISysRoleService s) => s.SelectUserRoleListByUserId(It.IsAny<long>())).Returns(new List<SysRole>());
		Mock<ISysPermissionService> mock5 = new Mock<ISysPermissionService>();
		mock5.Setup((ISysPermissionService s) => s.GetMenuPermission(It.IsAny<SysUserDto>())).Returns(new List<string>());
		Mock<ISysConfigService> mock6 = new Mock<ISysConfigService>();
		mock6.Setup((ISysConfigService s) => s.GetSysConfigByKey(It.IsAny<string>())).Returns((SysConfig)null);
		SysLoginLockService loginLockService = new SysLoginLockService(mock6.Object, mock.Object);
		SysLoginAuditService loginAuditService = new SysLoginAuditService();
		SysLoginService item = new SysLoginService(TwoFactorTestSupport.FakeUserService(db), mock.Object, mock2.Object, mock3.Object, sysTwoFactorService, webAuthnService, mock4.Object, mock5.Object, loginLockService, loginAuditService);
		return (Login: item, Tf: sysTwoFactorService, Msg: mock);
	}

	private static (long Uid, string Secret) AddEnabledUser(ISqlSugarClient db, SysTwoFactorService tf, string userName)
	{
		long num = TwoFactorTestSupport.AddUser(db, userName);
		TwoFactorInitDto twoFactorInitDto = tf.Init(num, userName);
		tf.Enable(num, "Test@123456", TotpHelper.ComputeCurrentCode(twoFactorInitDto.Secret));
		return (Uid: num, Secret: twoFactorInitDto.Secret);
	}

	private static string NextStepCode(string secret)
	{
		return TotpHelper.ComputeCode(secret, DateTimeOffset.UtcNow.ToUnixTimeSeconds() + 30);
	}

	private static LoginResultDto StartTwoFactor(SysLoginService login, ISqlSugarClient db, long uid, string clientId = "client-A")
	{
		SysUser user = TwoFactorTestSupport.GetUser(db, uid);
		return login.BuildTwoFactorResult(user, "0", clientId, null, string.Empty, "本地", TwoFactorLoginSource.Account);
	}

	[Fact]
	public void VerifyTwoFactor_验证码正确_应签发并落审计日志与设备登记()
	{
		ISqlSugarClient db = _db.Db;
		(SysLoginService Login, SysTwoFactorService Tf, Mock<ISysUserMsgService> Msg) tuple = CreateServices(db);
		SysLoginService item = tuple.Login;
		SysTwoFactorService item2 = tuple.Tf;
		(long Uid, string Secret) tuple2 = AddEnabledUser(db, item2, "ls_ok");
		long item3 = tuple2.Uid;
		string item4 = tuple2.Secret;
		LoginResultDto loginResultDto = StartTwoFactor(item, db, item3);
		Assert.Equal(LoginResultStatus.TwoFactorRequired, loginResultDto.Status);
		Assert.True(string.IsNullOrEmpty(loginResultDto.Token));
		Assert.False(string.IsNullOrEmpty(loginResultDto.Ticket));
		Assert.Contains("totp", (IEnumerable<string>)loginResultDto.Methods);
		LoginResultDto loginResultDto2 = item.VerifyTwoFactor(new TwoFactorVerifyDto
		{
			Ticket = loginResultDto.Ticket,
			Code = NextStepCode(item4)
		});
		Assert.Equal(LoginResultStatus.Success, loginResultDto2.Status);
		Assert.False(string.IsNullOrEmpty(loginResultDto2.Token));
		SysLogininfor sysLogininfor = db.Queryable<SysLogininfor>().OrderBy((SysLogininfor it) => it.InfoId, OrderByType.Desc).First();
		Assert.Equal("0", sysLogininfor.Status);
		Assert.Equal("password", sysLogininfor.AuthType);
		Assert.Equal("totp", sysLogininfor.TwoFactorType);
		Assert.Equal("client-A", item2.GetDevices(item3).Single().DeviceId);
		LoginResultDto loginResultDto3 = item.VerifyTwoFactor(new TwoFactorVerifyDto
		{
			Ticket = loginResultDto.Ticket,
			Code = "123456"
		});
		Assert.Equal(LoginResultStatus.TicketExpired, loginResultDto3.Status);
	}

	[Fact]
	public void VerifyTwoFactor_验证码错误_应留痕并归还票据以便重试()
	{
		ISqlSugarClient db = _db.Db;
		(SysLoginService, SysTwoFactorService, Mock<ISysUserMsgService>) tuple = CreateServices(db);
		SysLoginService login = tuple.Item1;
		SysTwoFactorService item = tuple.Item2;
		(long, string) tuple2 = AddEnabledUser(db, item, "ls_retry");
		long item2 = tuple2.Item1;
		string secret = tuple2.Item2;
		LoginResultDto started = StartTwoFactor(login, db, item2);
		CustomException ex = Assert.Throws<CustomException>(() => login.VerifyTwoFactor(new TwoFactorVerifyDto
		{
			Ticket = started.Ticket,
			Code = TwoFactorTestSupport.WrongCode(secret)
		}));
		Assert.Contains("验证码", ex.Message);
		SysLogininfor sysLogininfor = (from it in db.Queryable<SysLogininfor>()
			where it.Status == "1"
			select it).First();
		Assert.Equal("双因子验证失败", sysLogininfor.Msg);
		LoginResultDto loginResultDto = login.VerifyTwoFactor(new TwoFactorVerifyDto
		{
			Ticket = started.Ticket,
			Code = NextStepCode(secret)
		});
		Assert.Equal(LoginResultStatus.Success, loginResultDto.Status);
	}

	[Fact]
	public void VerifyTwoFactor_连续失败达到上限_不再归还票据()
	{
		ISqlSugarClient db = _db.Db;
		(SysLoginService, SysTwoFactorService, Mock<ISysUserMsgService>) tuple = CreateServices(db);
		SysLoginService login = tuple.Item1;
		SysTwoFactorService item = tuple.Item2;
		(long Uid, string Secret) tuple2 = AddEnabledUser(db, item, "ls_lock");
		long item2 = tuple2.Uid;
		string item3 = tuple2.Secret;
		LoginResultDto started = StartTwoFactor(login, db, item2);
		string wrong = TwoFactorTestSupport.WrongCode(item3);
		for (int i = 0; i < 5; i++)
		{
			Assert.Throws<CustomException>(() => login.VerifyTwoFactor(new TwoFactorVerifyDto
			{
				Ticket = started.Ticket,
				Code = wrong
			}));
		}
		LoginResultDto loginResultDto = login.VerifyTwoFactor(new TwoFactorVerifyDto
		{
			Ticket = started.Ticket,
			Code = NextStepCode(item3)
		});
		Assert.Equal(LoginResultStatus.TicketExpired, loginResultDto.Status);
	}

	[Fact]
	public void VerifyTwoFactor_票据不存在或伪造_应返回超时状态且不抛异常()
	{
		ISqlSugarClient db = _db.Db;
		SysLoginService item = CreateServices(db).Login;
		LoginResultDto loginResultDto = item.VerifyTwoFactor(new TwoFactorVerifyDto
		{
			Ticket = Guid.NewGuid().ToString("N"),
			Code = "123456"
		});
		Assert.Equal(LoginResultStatus.TicketExpired, loginResultDto.Status);
	}

	[Fact]
	public void VerifyTwoFactor_账号已禁用_应返回账号不可用且不签发()
	{
		ISqlSugarClient db = _db.Db;
		(SysLoginService Login, SysTwoFactorService Tf, Mock<ISysUserMsgService> Msg) tuple = CreateServices(db);
		SysLoginService item = tuple.Login;
		SysTwoFactorService item2 = tuple.Tf;
		(long, string) tuple2 = AddEnabledUser(db, item2, "ls_disabled");
		long uid = tuple2.Item1;
		string item3 = tuple2.Item2;
		LoginResultDto loginResultDto = StartTwoFactor(item, db, uid);
		(from it in db.Updateable<SysUser>().SetColumns((SysUser it) => it.Status == 1)
			where it.UserId == uid
			select it).ExecuteCommand();
		LoginResultDto loginResultDto2 = item.VerifyTwoFactor(new TwoFactorVerifyDto
		{
			Ticket = loginResultDto.Ticket,
			Code = NextStepCode(item3)
		});
		Assert.Equal(LoginResultStatus.AccountUnavailable, loginResultDto2.Status);
		Assert.True(string.IsNullOrEmpty(loginResultDto2.Token));
	}

	[Fact]
	public void RecordLoginFailure_达到阈值_CheckLockUser应拒绝登录()
	{
		SysLoginService login = CreateServices(_db.Db).Login;
		string userName = "lock_" + Guid.NewGuid().ToString("N");
		for (int i = 0; i < 4; i++)
		{
			login.RecordLoginFailure(userName);
		}
		login.CheckLockUser(userName);
		login.RecordLoginFailure(userName);
		CustomException ex = Assert.Throws<CustomException>(() =>
		{
			login.CheckLockUser(userName);
		});
		Assert.Contains("锁", ex.Message);
	}

	[Fact]
	public void ClearLoginFailure_成功后清零_不会误锁()
	{
		SysLoginService item = CreateServices(_db.Db).Login;
		string text = "unlock_" + Guid.NewGuid().ToString("N");
		for (int i = 0; i < 4; i++)
		{
			item.RecordLoginFailure(text);
		}
		item.ClearLoginFailure(text);
		for (int j = 0; j < 4; j++)
		{
			item.RecordLoginFailure(text);
		}
		item.CheckLockUser(text);
	}
}
