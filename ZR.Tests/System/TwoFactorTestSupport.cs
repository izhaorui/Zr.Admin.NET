using System;
using System.Collections.Generic;
using Infrastructure;
using Infrastructure.Helper;
using Microsoft.Extensions.Configuration;
using Moq;
using SqlSugar;
using ZR.Common;
using ZR.Model.System;
using ZR.ServiceCore.Email;
using ZR.ServiceCore.Services;
using ZR.ServiceCore.SqlSugar;

namespace ZR.Tests;

internal static class TwoFactorTestSupport
{
	internal const string TestSecretKey = "unit-test-twofactor-secret-key-0123456789";

	internal const string PlainPassword = "Test@123456";

	internal static void EnsureConfig(string twoFactorSecretKey = null)
	{
		Dictionary<string, string> initialData = new Dictionary<string, string>
		{
			{ "MainDb", "0" },
			{ "MallDb", "0" },
			{
				"TwoFactor:SecretKey",
				twoFactorSecretKey ?? "unit-test-twofactor-secret-key-0123456789"
			},
			{ "JwtSettings:SecretKey", "jwt-secret-for-test-0123456789abcdef" }
		};
		new AppSettings(InternalApp.Configuration = new ConfigurationBuilder().AddInMemoryCollection(initialData).Build());
	}

	internal static void EnsureTables(ISqlSugarClient db)
	{
		EnsureConfig();
		DbMigrationService.EnsureEntitySchemas(db, new Type[1] { typeof(SysUser2faDevice) });
	}

	internal static void Clean(ISqlSugarClient db)
	{
		db.Deleteable<SysUser2faDevice>().ExecuteCommand();
		db.Deleteable<SysUser>().ExecuteCommand();
	}

	internal static long AddUser(ISqlSugarClient db, string userName, int twoFactorEnabled = 0, string secretCipher = null, string recoveryCodes = null, string email = null)
	{
		return db.Insertable(new SysUser
		{
			UserName = userName,
			NickName = userName,
			Password = SecurityHelper.Md5("Test@123456"),
			Email = email,
			DeptId = 1L,
			Status = 0,
			TwoFactorEnabled = twoFactorEnabled,
			TwoFactorSecret = (secretCipher ?? string.Empty),
			TwoFactorRecoveryCodes = (recoveryCodes ?? string.Empty),
			TwoFactorBoundAt = ((twoFactorEnabled == 1) ? new DateTime?(DateTime.Now) : ((DateTime?)null))
		}).ExecuteReturnBigIdentity();
	}

	internal static SysUser GetUser(ISqlSugarClient db, long userId)
	{
		return (from u in db.Queryable<SysUser>().ClearFilter()
			where u.UserId == userId
			select u).First();
	}

	internal static ISysUserService FakeUserService(ISqlSugarClient db)
	{
		Mock<ISysUserService> mock = new Mock<ISysUserService>();
		mock.Setup((ISysUserService s) => s.SaveTwoFactor(It.IsAny<long>(), It.IsAny<int>(), It.IsAny<string>(), It.IsAny<DateTime?>(), It.IsAny<string>())).Returns((long userId, int enabled, string secret, DateTime? boundAt, string codes) => (from it in db.Updateable<SysUser>().SetColumns((SysUser it) => it.TwoFactorEnabled == enabled).SetColumns((SysUser it) => it.TwoFactorSecret == secret)
				.SetColumns((SysUser it) => it.TwoFactorBoundAt == boundAt)
				.SetColumns((SysUser it) => it.TwoFactorRecoveryCodes == codes)
			where it.UserId == userId
			select it).ExecuteCommand());
		mock.Setup((ISysUserService s) => s.ClearTwoFactor(It.IsAny<long>())).Returns((long userId) => (from it in db.Updateable<SysUser>().SetColumns((SysUser it) => it.TwoFactorEnabled == 0).SetColumns((SysUser it) => it.TwoFactorSecret == string.Empty)
				.SetColumns((SysUser it) => it.TwoFactorBoundAt == null)
				.SetColumns((SysUser it) => it.TwoFactorRecoveryCodes == string.Empty)
			where it.UserId == userId
			select it).ExecuteCommand());
		return mock.Object;
	}

	internal static SysTwoFactorService CreateService(ISqlSugarClient db)
	{
		Mock<ISysUserMsgService> msgMock;
		return CreateService(db, out msgMock);
	}

	internal static SysTwoFactorService CreateService(ISqlSugarClient db, out Mock<ISysUserMsgService> msgMock)
	{
		EnsureConfig();
		msgMock = new Mock<ISysUserMsgService>();
		return new SysTwoFactorService(FakeUserService(db), msgMock.Object, Mock.Of<ISysWebAuthnService>(), Mock.Of<IEmailSendService>());
	}

	internal static string WrongCode(string base32Secret)
	{
		string text = TotpHelper.ComputeCurrentCode(base32Secret);
		return (text == "000000") ? "111111" : "000000";
	}
}
