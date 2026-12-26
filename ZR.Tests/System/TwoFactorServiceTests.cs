using System;
using System.Collections.Generic;
using System.Linq;
using Infrastructure;
using Infrastructure.Helper;
using Moq;
using SqlSugar;
using Xunit;
using ZR.Model.System;
using ZR.Model.System.Dto;
using ZR.ServiceCore.Services;

namespace ZR.Tests;

[Collection("WfTests")]
public class TwoFactorServiceTests
{
	private readonly WfTestDb _db;

	public TwoFactorServiceTests(WfTestDb db)
	{
		_db = db;
		_db.Ensure();
		TwoFactorTestSupport.EnsureTables(_db.Db);
		TwoFactorTestSupport.Clean(_db.Db);
	}

	[Fact]
	public void Init_已启用账号_应拒绝且不改动库中任何状态()
	{
		ISqlSugarClient db = _db.Db;
		string text = TotpHelper.ProtectSecret(TotpHelper.GenerateSecret());
		long uid = TwoFactorTestSupport.AddUser(db, "tf_init_enabled", 1, text, "[\"AABBCC\"]");
		SysTwoFactorService service = TwoFactorTestSupport.CreateService(db);
		CustomException ex = Assert.Throws<CustomException>(() => service.Init(uid, "tf_init_enabled"));
		Assert.Contains("请先解绑", ex.Message);
		SysUser user = TwoFactorTestSupport.GetUser(db, uid);
		Assert.Equal(1, user.TwoFactorEnabled);
		Assert.Equal(text, user.TwoFactorSecret);
		Assert.Equal("[\"AABBCC\"]", user.TwoFactorRecoveryCodes);
	}

	[Fact]
	public void Init_未启用账号_应写入未启用态密钥并返回可扫码信息()
	{
		ISqlSugarClient db = _db.Db;
		long userId = TwoFactorTestSupport.AddUser(db, "tf_init_new");
		SysTwoFactorService sysTwoFactorService = TwoFactorTestSupport.CreateService(db);
		TwoFactorInitDto twoFactorInitDto = sysTwoFactorService.Init(userId, "tf_init_new");
		Assert.False(string.IsNullOrWhiteSpace(twoFactorInitDto.Secret));
		Assert.StartsWith("otpauth://totp/", twoFactorInitDto.OtpauthUri);
		Assert.Contains(twoFactorInitDto.Secret, twoFactorInitDto.OtpauthUri);
		SysUser user = TwoFactorTestSupport.GetUser(db, userId);
		Assert.Equal(0, user.TwoFactorEnabled);
		Assert.Null(user.TwoFactorBoundAt);
		Assert.Equal(string.Empty, user.TwoFactorRecoveryCodes);
		Assert.Equal(twoFactorInitDto.Secret, TotpHelper.UnprotectSecret(user.TwoFactorSecret));
	}

	[Fact]
	public void Init_重复调用_应覆盖上一份未启用的密钥()
	{
		ISqlSugarClient db = _db.Db;
		long userId = TwoFactorTestSupport.AddUser(db, "tf_init_twice");
		SysTwoFactorService sysTwoFactorService = TwoFactorTestSupport.CreateService(db);
		TwoFactorInitDto twoFactorInitDto = sysTwoFactorService.Init(userId, "tf_init_twice");
		TwoFactorInitDto twoFactorInitDto2 = sysTwoFactorService.Init(userId, "tf_init_twice");
		Assert.NotEqual(twoFactorInitDto.Secret, twoFactorInitDto2.Secret);
		Assert.Equal(twoFactorInitDto2.Secret, TotpHelper.UnprotectSecret(TwoFactorTestSupport.GetUser(db, userId).TwoFactorSecret));
	}

	[Fact]
	public void IsEnabled_密钥无法解密时_仍应判定为已启用()
	{
		ISqlSugarClient db = _db.Db;
		long userId = TwoFactorTestSupport.AddUser(db, "tf_broken_key", 1, "这不是合法密文");
		SysTwoFactorService sysTwoFactorService = TwoFactorTestSupport.CreateService(db);
		SysUser user = TwoFactorTestSupport.GetUser(db, userId);
		Assert.True(sysTwoFactorService.IsEnabled(user));
		Assert.True(sysTwoFactorService.IsEnabled(userId));
	}

	[Fact]
	public void GetStatus_密钥不可用时应如实上报并提示需重置()
	{
		ISqlSugarClient db = _db.Db;
		long userId = TwoFactorTestSupport.AddUser(db, "tf_broken_status", 1, "这不是合法密文");
		SysTwoFactorService sysTwoFactorService = TwoFactorTestSupport.CreateService(db);
		TwoFactorStatusDto status = sysTwoFactorService.GetStatus(userId);
		Assert.True(status.Enabled);
		Assert.False(status.SecretUsable);
	}

	[Fact]
	public void VerifyCodeOrThrow_密钥不可用_应拒绝登录而不是放行()
	{
		ISqlSugarClient db = _db.Db;
		long userId = TwoFactorTestSupport.AddUser(db, "tf_broken_verify", 1, "这不是合法密文");
		SysTwoFactorService service = TwoFactorTestSupport.CreateService(db);
		SysUser user = TwoFactorTestSupport.GetUser(db, userId);
		CustomException ex = Assert.Throws<CustomException>(() => service.VerifyCodeOrThrow(user, "123456"));
		Assert.Contains("密钥不可用", ex.Message);
	}

	[Fact]
	public void RequiresTwoFactor_密钥不可用时仍应要求二次验证()
	{
		ISqlSugarClient db = _db.Db;
		long userId = TwoFactorTestSupport.AddUser(db, "tf_broken_required", 1, "这不是合法密文");
		SysTwoFactorService sysTwoFactorService = TwoFactorTestSupport.CreateService(db);
		Assert.True(sysTwoFactorService.RequiresTwoFactor(TwoFactorTestSupport.GetUser(db, userId), "device-A"));
	}

	[Fact]
	public void Enable_密码与动态码正确_应启用并返回10个恢复码()
	{
		ISqlSugarClient db = _db.Db;
		long userId = TwoFactorTestSupport.AddUser(db, "tf_enable");
		SysTwoFactorService sysTwoFactorService = TwoFactorTestSupport.CreateService(db);
		TwoFactorInitDto twoFactorInitDto = sysTwoFactorService.Init(userId, "tf_enable");
		TwoFactorEnableResultDto twoFactorEnableResultDto = sysTwoFactorService.Enable(userId, "Test@123456", TotpHelper.ComputeCurrentCode(twoFactorInitDto.Secret));
		Assert.Equal(10, twoFactorEnableResultDto.RecoveryCodes.Count);
		Assert.All(twoFactorEnableResultDto.RecoveryCodes, (string c) =>
		{
			Assert.Matches("^[A-Z2-9]{5}-[A-Z2-9]{5}$", c);
		});
		SysUser user = TwoFactorTestSupport.GetUser(db, userId);
		Assert.Equal(1, user.TwoFactorEnabled);
		Assert.NotNull(user.TwoFactorBoundAt);
		Assert.Equal(twoFactorInitDto.Secret, TotpHelper.UnprotectSecret(user.TwoFactorSecret));
		Assert.Equal(10, sysTwoFactorService.GetStatus(userId).RecoveryCodeRemain);
		Assert.DoesNotContain(twoFactorEnableResultDto.RecoveryCodes[0], user.TwoFactorRecoveryCodes);
	}

	[Fact]
	public void Enable_密码错误_应拒绝且保持未启用()
	{
		ISqlSugarClient db = _db.Db;
		long uid = TwoFactorTestSupport.AddUser(db, "tf_enable_badpwd");
		SysTwoFactorService service = TwoFactorTestSupport.CreateService(db);
		TwoFactorInitDto init = service.Init(uid, "tf_enable_badpwd");
		CustomException ex = Assert.Throws<CustomException>(() => service.Enable(uid, "wrong-password", TotpHelper.ComputeCurrentCode(init.Secret)));
		Assert.Contains("密码错误", ex.Message);
		Assert.Equal(0, TwoFactorTestSupport.GetUser(db, uid).TwoFactorEnabled);
	}

	[Fact]
	public void Enable_动态码错误_应拒绝且保持未启用()
	{
		ISqlSugarClient db = _db.Db;
		long uid = TwoFactorTestSupport.AddUser(db, "tf_enable_badcode");
		SysTwoFactorService service = TwoFactorTestSupport.CreateService(db);
		TwoFactorInitDto init = service.Init(uid, "tf_enable_badcode");
		CustomException ex = Assert.Throws<CustomException>(() => service.Enable(uid, "Test@123456", TwoFactorTestSupport.WrongCode(init.Secret)));
		Assert.Contains("验证码错误", ex.Message);
		Assert.Equal(0, TwoFactorTestSupport.GetUser(db, uid).TwoFactorEnabled);
	}

	[Fact]
	public void Enable_未先获取密钥_应拒绝()
	{
		ISqlSugarClient db = _db.Db;
		long uid = TwoFactorTestSupport.AddUser(db, "tf_enable_nosecret");
		SysTwoFactorService service = TwoFactorTestSupport.CreateService(db);
		CustomException ex = Assert.Throws<CustomException>(() => service.Enable(uid, "Test@123456", "123456"));
		Assert.Contains("请先获取双因子密钥", ex.Message);
	}

	[Fact]
	public void Enable_绑定码应消费时间步_同码不得再用于登录()
	{
		ISqlSugarClient db = _db.Db;
		long uid = TwoFactorTestSupport.AddUser(db, "tf_enable_stepmark");
		SysTwoFactorService service = TwoFactorTestSupport.CreateService(db);
		TwoFactorInitDto twoFactorInitDto = service.Init(uid, "tf_enable_stepmark");
		string code = TotpHelper.ComputeCurrentCode(twoFactorInitDto.Secret);
		service.Enable(uid, "Test@123456", code);
		CustomException ex = Assert.Throws<CustomException>(() => service.VerifyCodeOrThrow(TwoFactorTestSupport.GetUser(db, uid), code));
		Assert.Contains("已被使用", ex.Message);
	}

	[Fact]
	public void Disable_需密码与验证码_通过后清空配置与设备信任()
	{
		ISqlSugarClient db = _db.Db;
		long uid = TwoFactorTestSupport.AddUser(db, "tf_disable");
		SysTwoFactorService service = TwoFactorTestSupport.CreateService(db);
		TwoFactorInitDto twoFactorInitDto = service.Init(uid, "tf_disable");
		service.Enable(uid, "Test@123456", TotpHelper.ComputeCurrentCode(twoFactorInitDto.Secret));
		service.RecordLoginDevice(uid, null, "device-X", "Chrome/Windows", "127.0.0.1", trust: true);
		Assert.Equal(1, service.GetStatus(uid).TrustedDeviceCount);
		string nextCode = TotpHelper.ComputeCode(twoFactorInitDto.Secret, DateTimeOffset.UtcNow.ToUnixTimeSeconds() + 30);
		Assert.Contains("密码错误", Assert.Throws<CustomException>(() =>
		{
			service.Disable(uid, "bad", nextCode);
		}).Message);
		Assert.Equal(1, TwoFactorTestSupport.GetUser(db, uid).TwoFactorEnabled);
		service.Disable(uid, "Test@123456", nextCode);
		SysUser user = TwoFactorTestSupport.GetUser(db, uid);
		Assert.Equal(0, user.TwoFactorEnabled);
		Assert.Equal(string.Empty, user.TwoFactorSecret);
		Assert.Equal(0, service.GetStatus(uid).TrustedDeviceCount);
	}

	[Fact]
	public void Disable_未启用账号_应拒绝()
	{
		ISqlSugarClient db = _db.Db;
		long uid = TwoFactorTestSupport.AddUser(db, "tf_disable_notenabled");
		SysTwoFactorService service = TwoFactorTestSupport.CreateService(db);
		CustomException ex = Assert.Throws<CustomException>(() =>
		{
			service.Disable(uid, "Test@123456", "123456");
		});
		Assert.Contains("未启用双因子认证", ex.Message);
	}

	[Fact]
	public void Reset_管理员兜底_应清空配置与设备信任并保留登记()
	{
		ISqlSugarClient db = _db.Db;
		long userId = TwoFactorTestSupport.AddUser(db, "tf_reset");
		SysTwoFactorService sysTwoFactorService = TwoFactorTestSupport.CreateService(db);
		TwoFactorInitDto twoFactorInitDto = sysTwoFactorService.Init(userId, "tf_reset");
		sysTwoFactorService.Enable(userId, "Test@123456", TotpHelper.ComputeCurrentCode(twoFactorInitDto.Secret));
		sysTwoFactorService.RecordLoginDevice(userId, null, "device-Y", "Chrome", "127.0.0.1", trust: true);
		sysTwoFactorService.Reset(userId);
		SysUser user = TwoFactorTestSupport.GetUser(db, userId);
		Assert.Equal(0, user.TwoFactorEnabled);
		Assert.Equal(string.Empty, user.TwoFactorSecret);
		Assert.Equal(string.Empty, user.TwoFactorRecoveryCodes);
		Assert.Equal(0, sysTwoFactorService.GetStatus(userId).TrustedDeviceCount);
		Assert.False(sysTwoFactorService.RequiresTwoFactor(user, "device-Y"));
	}

	[Fact]
	public void VerifyCodeOrThrow_同一时间步重放_第二次应被拒()
	{
		ISqlSugarClient db = _db.Db;
		long userId = TwoFactorTestSupport.AddUser(db, "tf_replay");
		SysTwoFactorService service = TwoFactorTestSupport.CreateService(db);
		TwoFactorInitDto twoFactorInitDto = service.Init(userId, "tf_replay");
		service.Enable(userId, "Test@123456", TotpHelper.ComputeCurrentCode(twoFactorInitDto.Secret));
		SysUser user = TwoFactorTestSupport.GetUser(db, userId);
		string code = TotpHelper.ComputeCode(twoFactorInitDto.Secret, DateTimeOffset.UtcNow.ToUnixTimeSeconds() + 30);
		service.VerifyCodeOrThrow(user, code);
		CustomException ex = Assert.Throws<CustomException>(() => service.VerifyCodeOrThrow(user, code));
		Assert.Contains("已被使用", ex.Message);
	}

	[Fact]
	public void VerifyCodeOrThrow_连续错误码_达到阈值后应锁定()
	{
		ISqlSugarClient db = _db.Db;
		long userId = TwoFactorTestSupport.AddUser(db, "tf_lockout");
		SysTwoFactorService service = TwoFactorTestSupport.CreateService(db);
		TwoFactorInitDto twoFactorInitDto = service.Init(userId, "tf_lockout");
		service.Enable(userId, "Test@123456", TotpHelper.ComputeCurrentCode(twoFactorInitDto.Secret));
		SysUser user = TwoFactorTestSupport.GetUser(db, userId);
		string wrong = TwoFactorTestSupport.WrongCode(twoFactorInitDto.Secret);
		for (int i = 0; i < 5; i++)
		{
			CustomException ex = Assert.Throws<CustomException>(() => service.VerifyCodeOrThrow(user, wrong));
			Assert.Contains("验证码错误", ex.Message);
		}
		CustomException ex2 = Assert.Throws<CustomException>(() => service.VerifyCodeOrThrow(user, wrong));
		Assert.Contains("次数过多", ex2.Message);
	}

	[Fact]
	public void VerifyCodeOrThrow_恢复码应可用_且用后即失效()
	{
		ISqlSugarClient db = _db.Db;
		long uid = TwoFactorTestSupport.AddUser(db, "tf_recovery");
		SysTwoFactorService service = TwoFactorTestSupport.CreateService(db);
		TwoFactorInitDto twoFactorInitDto = service.Init(uid, "tf_recovery");
		TwoFactorEnableResultDto twoFactorEnableResultDto = service.Enable(uid, "Test@123456", TotpHelper.ComputeCurrentCode(twoFactorInitDto.Secret));
		string recovery = twoFactorEnableResultDto.RecoveryCodes[0];
		service.VerifyCodeOrThrow(TwoFactorTestSupport.GetUser(db, uid), recovery.ToLowerInvariant().Replace("-", string.Empty));
		Assert.Equal(9, service.GetStatus(uid).RecoveryCodeRemain);
		CustomException ex = Assert.Throws<CustomException>(() => service.VerifyCodeOrThrow(TwoFactorTestSupport.GetUser(db, uid), recovery));
		Assert.Contains("验证码错误", ex.Message);
	}

	[Fact]
	public void RequiresTwoFactor_设备进入信任期后应免二次验证_换设备仍需验证()
	{
		ISqlSugarClient db = _db.Db;
		string secretCipher = TotpHelper.ProtectSecret(TotpHelper.GenerateSecret());
		long userId = TwoFactorTestSupport.AddUser(db, "tf_trust", 1, secretCipher);
		SysTwoFactorService sysTwoFactorService = TwoFactorTestSupport.CreateService(db);
		Assert.True(sysTwoFactorService.RequiresTwoFactor(TwoFactorTestSupport.GetUser(db, userId), null));
		DeviceRecordResult deviceRecordResult = sysTwoFactorService.RecordLoginDevice(userId, null, "device-A", "Chrome/Windows", "127.0.0.1", trust: true);
		Assert.False(string.IsNullOrEmpty(deviceRecordResult.DeviceToken));
		Assert.False(sysTwoFactorService.RequiresTwoFactor(TwoFactorTestSupport.GetUser(db, userId), deviceRecordResult.DeviceToken));
		Assert.True(sysTwoFactorService.RequiresTwoFactor(TwoFactorTestSupport.GetUser(db, userId), "other-token"));
		Assert.True(sysTwoFactorService.RequiresTwoFactor(TwoFactorTestSupport.GetUser(db, userId), null));
	}

	[Fact]
	public void RecordLoginDevice_重复登记同一设备_应更新而不是新增()
	{
		ISqlSugarClient db = _db.Db;
		string secretCipher = TotpHelper.ProtectSecret(TotpHelper.GenerateSecret());
		long userId = TwoFactorTestSupport.AddUser(db, "tf_trust_twice", 1, secretCipher);
		SysTwoFactorService sysTwoFactorService = TwoFactorTestSupport.CreateService(db);
		DeviceRecordResult deviceRecordResult = sysTwoFactorService.RecordLoginDevice(userId, null, "device-A", "Chrome", "127.0.0.1", trust: true);
		TwoFactorDeviceDto twoFactorDeviceDto = sysTwoFactorService.GetDevices(userId).Single();
		sysTwoFactorService.RecordLoginDevice(userId, sysTwoFactorService.HashDeviceToken(deviceRecordResult.DeviceToken), "device-A", "Chrome-New", "127.0.0.2");
		List<TwoFactorDeviceDto> devices = sysTwoFactorService.GetDevices(userId);
		Assert.Single(devices);
		Assert.Equal(twoFactorDeviceDto.Id, devices[0].Id);
		Assert.Equal("Chrome-New", devices[0].DeviceName);
	}

	[Fact]
	public void GetDevices_只能看到本人设备()
	{
		ISqlSugarClient db = _db.Db;
		string secretCipher = TotpHelper.ProtectSecret(TotpHelper.GenerateSecret());
		long userId = TwoFactorTestSupport.AddUser(db, "tf_dev_owner_a", 1, secretCipher);
		long userId2 = TwoFactorTestSupport.AddUser(db, "tf_dev_owner_b", 1, secretCipher);
		SysTwoFactorService sysTwoFactorService = TwoFactorTestSupport.CreateService(db);
		sysTwoFactorService.RecordLoginDevice(userId, null, "dev-A", "Chrome", "127.0.0.1", trust: true);
		Assert.Single(sysTwoFactorService.GetDevices(userId));
		Assert.Empty(sysTwoFactorService.GetDevices(userId2));
	}

	[Fact]
	public void RemoveDevice_不得吊销他人设备()
	{
		ISqlSugarClient db = _db.Db;
		string secretCipher = TotpHelper.ProtectSecret(TotpHelper.GenerateSecret());
		long userId = TwoFactorTestSupport.AddUser(db, "tf_dev_idor_a", 1, secretCipher);
		long userId2 = TwoFactorTestSupport.AddUser(db, "tf_dev_idor_b", 1, secretCipher);
		SysTwoFactorService sysTwoFactorService = TwoFactorTestSupport.CreateService(db);
		sysTwoFactorService.RecordLoginDevice(userId, null, "dev-A", "Chrome", "127.0.0.1", trust: true);
		long id = sysTwoFactorService.GetDevices(userId).Single().Id;
		Assert.False(sysTwoFactorService.RemoveDevice(userId2, id));
		Assert.Single(sysTwoFactorService.GetDevices(userId));
		Assert.True(sysTwoFactorService.RemoveDevice(userId, id));
		Assert.Empty(sysTwoFactorService.GetDevices(userId));
	}

	[Fact]
	public void RequiresTwoFactor_伪造指纹不能免二次验证()
	{
		ISqlSugarClient db = _db.Db;
		string secretCipher = TotpHelper.ProtectSecret(TotpHelper.GenerateSecret());
		long userId = TwoFactorTestSupport.AddUser(db, "tf_spoof_fingerprint", 1, secretCipher);
		SysTwoFactorService sysTwoFactorService = TwoFactorTestSupport.CreateService(db);
		DeviceRecordResult deviceRecordResult = sysTwoFactorService.RecordLoginDevice(userId, null, "visitor-1", "Chrome", "127.0.0.1", trust: true);
		Assert.False(sysTwoFactorService.RequiresTwoFactor(TwoFactorTestSupport.GetUser(db, userId), deviceRecordResult.DeviceToken));
		Assert.True(sysTwoFactorService.RequiresTwoFactor(TwoFactorTestSupport.GetUser(db, userId), "visitor-1"));
		Assert.True(sysTwoFactorService.RequiresTwoFactor(TwoFactorTestSupport.GetUser(db, userId), null));
	}

	[Fact]
	public void RecordLoginDevice_客户端自报的哈希不得被采信为凭据()
	{
		ISqlSugarClient db = _db.Db;
		string secretCipher = TotpHelper.ProtectSecret(TotpHelper.GenerateSecret());
		long uid = TwoFactorTestSupport.AddUser(db, "tf_self_report_hash", 1, secretCipher);
		SysTwoFactorService sysTwoFactorService = TwoFactorTestSupport.CreateService(db);
		string deviceToken = "attacker-made-up-token";
		sysTwoFactorService.RecordLoginDevice(uid, sysTwoFactorService.HashDeviceToken(deviceToken), "visitor-1", "Chrome", "1.1.1.1");
		SysUser2faDevice sysUser2faDevice = (from it in db.Queryable<SysUser2faDevice>()
			where it.UserId == uid
			select it).First();
		Assert.True(string.IsNullOrEmpty(sysUser2faDevice.DeviceTokenHash));
		Assert.True(sysTwoFactorService.RequiresTwoFactor(TwoFactorTestSupport.GetUser(db, uid), deviceToken));
	}

	[Fact]
	public void RecordLoginDevice_勾选记住应轮换凭据_旧凭据作废()
	{
		ISqlSugarClient db = _db.Db;
		string secretCipher = TotpHelper.ProtectSecret(TotpHelper.GenerateSecret());
		long userId = TwoFactorTestSupport.AddUser(db, "tf_token_rotate", 1, secretCipher);
		SysTwoFactorService sysTwoFactorService = TwoFactorTestSupport.CreateService(db);
		SysUser user = TwoFactorTestSupport.GetUser(db, userId);
		DeviceRecordResult deviceRecordResult = sysTwoFactorService.RecordLoginDevice(userId, null, "device-1", "Chrome", "127.0.0.1", trust: true);
		DeviceRecordResult deviceRecordResult2 = sysTwoFactorService.RecordLoginDevice(userId, sysTwoFactorService.HashDeviceToken(deviceRecordResult.DeviceToken), "device-1", "Chrome", "127.0.0.1", trust: true);
		Assert.NotEqual(deviceRecordResult.DeviceToken, deviceRecordResult2.DeviceToken);
		Assert.True(sysTwoFactorService.RequiresTwoFactor(user, deviceRecordResult.DeviceToken));
		Assert.False(sysTwoFactorService.RequiresTwoFactor(user, deviceRecordResult2.DeviceToken));
		Assert.Single(sysTwoFactorService.GetDevices(userId));
	}

	[Fact]
	public void RecordLoginDevice_勾选记住时不得按伪造指纹顶替他人设备记录()
	{
		ISqlSugarClient db = _db.Db;
		string secretCipher = TotpHelper.ProtectSecret(TotpHelper.GenerateSecret());
		long userId = TwoFactorTestSupport.AddUser(db, "tf_hijack_record", 1, secretCipher);
		SysTwoFactorService sysTwoFactorService = TwoFactorTestSupport.CreateService(db);
		DeviceRecordResult deviceRecordResult = sysTwoFactorService.RecordLoginDevice(userId, null, "visitor-1", "Chrome", "127.0.0.1", trust: true);
		DeviceRecordResult deviceRecordResult2 = sysTwoFactorService.RecordLoginDevice(userId, null, "visitor-1", "Edge", "2.2.2.2", trust: true);
		Assert.NotEqual(deviceRecordResult.DeviceToken, deviceRecordResult2.DeviceToken);
		Assert.False(sysTwoFactorService.RequiresTwoFactor(TwoFactorTestSupport.GetUser(db, userId), deviceRecordResult.DeviceToken));
		Assert.Equal(2, sysTwoFactorService.GetDevices(userId).Count);
	}

	[Fact]
	public void RecordLoginDevice_无指纹但勾选记住_凭据本身即设备身份()
	{
		ISqlSugarClient db = _db.Db;
		string secretCipher = TotpHelper.ProtectSecret(TotpHelper.GenerateSecret());
		long userId = TwoFactorTestSupport.AddUser(db, "tf_no_fingerprint", 1, secretCipher);
		SysTwoFactorService sysTwoFactorService = TwoFactorTestSupport.CreateService(db);
		DeviceRecordResult deviceRecordResult = sysTwoFactorService.RecordLoginDevice(userId, null, null, "Chrome", "127.0.0.1", trust: true);
		Assert.True(deviceRecordResult.IsNewDevice);
		Assert.False(string.IsNullOrEmpty(deviceRecordResult.DeviceToken));
		Assert.False(sysTwoFactorService.RequiresTwoFactor(TwoFactorTestSupport.GetUser(db, userId), deviceRecordResult.DeviceToken));
		Assert.Single(sysTwoFactorService.GetDevices(userId));
	}

	[Fact]
	public void GetStatus_未启用账号_应给出全部默认值()
	{
		ISqlSugarClient db = _db.Db;
		long userId = TwoFactorTestSupport.AddUser(db, "tf_status_default");
		SysTwoFactorService sysTwoFactorService = TwoFactorTestSupport.CreateService(db);
		TwoFactorStatusDto status = sysTwoFactorService.GetStatus(userId);
		Assert.False(status.Enabled);
		Assert.True(status.SecretUsable);
		Assert.Null(status.BoundAt);
		Assert.Equal(0, status.RecoveryCodeRemain);
		Assert.Equal(0, status.TrustedDeviceCount);
	}

	[Fact]
	public void GetUserForAuth_应能按主键取到含密钥字段的用户()
	{
		ISqlSugarClient db = _db.Db;
		string text = TotpHelper.ProtectSecret(TotpHelper.GenerateSecret());
		long num = TwoFactorTestSupport.AddUser(db, "tf_authuser", 1, text);
		SysTwoFactorService sysTwoFactorService = TwoFactorTestSupport.CreateService(db);
		SysUser userForAuth = sysTwoFactorService.GetUserForAuth(num);
		Assert.NotNull(userForAuth);
		Assert.Equal(num, userForAuth.UserId);
		Assert.Equal(text, userForAuth.TwoFactorSecret);
	}

	[Fact]
	public void VerifyCodeOrThrow_未达失败阈值_不应发送告警()
	{
		ISqlSugarClient db = _db.Db;
		long userId = TwoFactorTestSupport.AddUser(db, "tf_alert_below");
		SysTwoFactorService service = TwoFactorTestSupport.CreateService(db, out var msgMock);
		TwoFactorInitDto twoFactorInitDto = service.Init(userId, "tf_alert_below");
		service.Enable(userId, "Test@123456", TotpHelper.ComputeCurrentCode(twoFactorInitDto.Secret));
		SysUser user = TwoFactorTestSupport.GetUser(db, userId);
		string wrong = TwoFactorTestSupport.WrongCode(twoFactorInitDto.Secret);
		for (int i = 0; i < 4; i++)
		{
			Assert.Throws<CustomException>(() => service.VerifyCodeOrThrow(user, wrong));
		}
		msgMock.Verify((ISysUserMsgService m) => m.AddSysUserMsg(It.IsAny<long>(), It.IsAny<string>(), It.IsAny<UserMsgType>()), Times.Never);
	}

	[Fact]
	public void VerifyCodeOrThrow_达到失败阈值_应发一次站内信告警且正文不含凭据()
	{
		ISqlSugarClient db = _db.Db;
		long uid = TwoFactorTestSupport.AddUser(db, "tf_alert_hit", 0, null, null, "owner@example.com");
		SysTwoFactorService service = TwoFactorTestSupport.CreateService(db, out var msgMock);
		string sent = null;
		msgMock.Setup((ISysUserMsgService m) => m.AddSysUserMsg(It.IsAny<long>(), It.IsAny<string>(), It.IsAny<UserMsgType>())).Callback((long _, string content, UserMsgType __) =>
		{
			sent = content;
		});
		TwoFactorInitDto twoFactorInitDto = service.Init(uid, "tf_alert_hit");
		service.Enable(uid, "Test@123456", TotpHelper.ComputeCurrentCode(twoFactorInitDto.Secret));
		SysUser user = TwoFactorTestSupport.GetUser(db, uid);
		string wrong = TwoFactorTestSupport.WrongCode(twoFactorInitDto.Secret);
		for (int num = 0; num < 5; num++)
		{
			Assert.Throws<CustomException>(() => service.VerifyCodeOrThrow(user, wrong));
		}
		msgMock.Verify((ISysUserMsgService m) => m.AddSysUserMsg(uid, It.IsAny<string>(), UserMsgType.SYSTEM), Times.Once);
		Assert.NotNull(sent);
		Assert.Contains("双因子认证连续失败", sent);
		Assert.Contains("立即修改密码", sent);
		Assert.DoesNotContain(twoFactorInitDto.Secret, sent);
		Assert.DoesNotContain(wrong, sent);
	}

	[Fact]
	public void 告警限频_同一账号在间隔内只允许告警一次()
	{
		long ticks = DateTime.Now.Ticks;
		Assert.True(CacheService.TryMarkTwoFactorFailAlert(ticks, 60));
		Assert.False(CacheService.TryMarkTwoFactorFailAlert(ticks, 60));
	}

	[Fact]
	public void 双因子票据_输错归还后可重试_成功消费后不可再用()
	{
		string ticket = Guid.NewGuid().ToString("N");
		TwoFactorTicketPayload payload = new TwoFactorTicketPayload
		{
			UserId = 1L,
			TenantId = "0"
		};
		CacheService.SetTwoFactorTicket(ticket, payload, 5);
		TwoFactorTicketPayload twoFactorTicketPayload = CacheService.ConsumeTwoFactorTicket<TwoFactorTicketPayload>(ticket, 5);
		Assert.NotNull(twoFactorTicketPayload);
		Assert.Null(CacheService.ConsumeTwoFactorTicket<TwoFactorTicketPayload>(ticket, 5));
		CacheService.RestoreTwoFactorTicket(ticket, twoFactorTicketPayload, DateTime.Now.AddMinutes(5.0));
		TwoFactorTicketPayload twoFactorTicketPayload2 = CacheService.ConsumeTwoFactorTicket<TwoFactorTicketPayload>(ticket, 5);
		Assert.NotNull(twoFactorTicketPayload2);
		Assert.Equal(twoFactorTicketPayload.UserId, twoFactorTicketPayload2.UserId);
		Assert.Null(CacheService.ConsumeTwoFactorTicket<TwoFactorTicketPayload>(ticket, 5));
		string ticket2 = Guid.NewGuid().ToString("N");
		CacheService.SetTwoFactorTicket(ticket2, payload, 5);
		Assert.NotNull(CacheService.ConsumeTwoFactorTicket<TwoFactorTicketPayload>(ticket2, 5));
		CacheService.RestoreTwoFactorTicket(ticket2, payload, DateTime.Now.AddMinutes(-1.0));
		Assert.Null(CacheService.ConsumeTwoFactorTicket<TwoFactorTicketPayload>(ticket2, 5));
	}

	[Fact]
	public void 双因子票据_不存在的票据不得留下缓存状态()
	{
		string ticket = Guid.NewGuid().ToString("N");
		Assert.Null(CacheService.ConsumeTwoFactorTicket<TwoFactorTicketPayload>(ticket, 5));
		CacheService.SetTwoFactorTicket(ticket, new TwoFactorTicketPayload
		{
			UserId = 2L,
			TenantId = "0"
		}, 5);
		Assert.NotNull(CacheService.ConsumeTwoFactorTicket<TwoFactorTicketPayload>(ticket, 5));
	}

	[Fact]
	public void 告警_宿主未配置发件邮箱_应静默跳过邮件只发站内信()
	{
		ISqlSugarClient db = _db.Db;
		long userId = TwoFactorTestSupport.AddUser(db, "tf_alert_mail", 0, null, null, "owner@example.com");
		SysTwoFactorService service = TwoFactorTestSupport.CreateService(db, out var msgMock);
		TwoFactorInitDto init = service.Init(userId, "tf_alert_mail");
		service.Enable(userId, "Test@123456", TotpHelper.ComputeCurrentCode(init.Secret));
		SysUser user = TwoFactorTestSupport.GetUser(db, userId);
		for (int i = 0; i < 5; i++)
		{
			CustomException ex = Assert.Throws<CustomException>(() => service.VerifyCodeOrThrow(user, TwoFactorTestSupport.WrongCode(init.Secret)));
			Assert.Contains("验证码错误", ex.Message);
		}
		msgMock.Verify((ISysUserMsgService m) => m.AddSysUserMsg(It.IsAny<long>(), It.IsAny<string>(), It.IsAny<UserMsgType>()), Times.Once);
	}

	[Fact]
	public void RecordLoginDevice_首次出现的设备_应判定为新设备并登记()
	{
		ISqlSugarClient db = _db.Db;
		string secretCipher = TotpHelper.ProtectSecret(TotpHelper.GenerateSecret());
		long uid = TwoFactorTestSupport.AddUser(db, "tf_dev_new", 1, secretCipher);
		SysTwoFactorService sysTwoFactorService = TwoFactorTestSupport.CreateService(db, out var msgMock);
		Assert.True(sysTwoFactorService.RecordLoginDevice(uid, null, "device-1", "Chrome/Windows", "127.0.0.1").IsNewDevice);
		TwoFactorDeviceDto twoFactorDeviceDto = sysTwoFactorService.GetDevices(uid).Single();
		Assert.Equal("device-1", twoFactorDeviceDto.DeviceId);
		Assert.Equal("Chrome/Windows", twoFactorDeviceDto.DeviceName);
		Assert.False(twoFactorDeviceDto.Trusted);
		Assert.Null(twoFactorDeviceDto.TrustUntil);
		msgMock.Verify((ISysUserMsgService m) => m.AddSysUserMsg(uid, It.Is((string c) => c.Contains("新设备登录提醒")), UserMsgType.SYSTEM), Times.Once);
	}

	[Fact]
	public void RecordLoginDevice_同一设备再次登录_不算新设备也不重复提醒()
	{
		ISqlSugarClient db = _db.Db;
		long userId = TwoFactorTestSupport.AddUser(db, "tf_dev_repeat");
		SysTwoFactorService sysTwoFactorService = TwoFactorTestSupport.CreateService(db, out var msgMock);
		Assert.True(sysTwoFactorService.RecordLoginDevice(userId, null, "device-1", "Chrome", "127.0.0.1").IsNewDevice);
		Assert.False(sysTwoFactorService.RecordLoginDevice(userId, null, "device-1", "Chrome", "127.0.0.2").IsNewDevice);
		Assert.Single(sysTwoFactorService.GetDevices(userId));
		Assert.Equal("127.0.0.2", sysTwoFactorService.GetDevices(userId).Single().LoginIp);
		msgMock.Verify((ISysUserMsgService m) => m.AddSysUserMsg(It.IsAny<long>(), It.IsAny<string>(), It.IsAny<UserMsgType>()), Times.Once);
	}

	[Fact]
	public void RecordLoginDevice_设备标识为空_既不登记也不提醒()
	{
		ISqlSugarClient db = _db.Db;
		long userId = TwoFactorTestSupport.AddUser(db, "tf_dev_empty");
		SysTwoFactorService sysTwoFactorService = TwoFactorTestSupport.CreateService(db, out var msgMock);
		Assert.False(sysTwoFactorService.RecordLoginDevice(userId, null, null, "Chrome", "127.0.0.1").IsNewDevice);
		Assert.False(sysTwoFactorService.RecordLoginDevice(userId, null, "", "Chrome", "127.0.0.1").IsNewDevice);
		Assert.False(sysTwoFactorService.RecordLoginDevice(userId, null, "   ", "Chrome", "127.0.0.1").IsNewDevice);
		Assert.Empty(sysTwoFactorService.GetDevices(userId));
		msgMock.Verify((ISysUserMsgService m) => m.AddSysUserMsg(It.IsAny<long>(), It.IsAny<string>(), It.IsAny<UserMsgType>()), Times.Never);
	}

	[Fact]
	public void RecordLoginDevice_勾选记住设备_应写入信任期并免二次验证()
	{
		ISqlSugarClient db = _db.Db;
		string secretCipher = TotpHelper.ProtectSecret(TotpHelper.GenerateSecret());
		long userId = TwoFactorTestSupport.AddUser(db, "tf_dev_trust", 1, secretCipher);
		SysTwoFactorService sysTwoFactorService = TwoFactorTestSupport.CreateService(db);
		DeviceRecordResult deviceRecordResult = sysTwoFactorService.RecordLoginDevice(userId, null, "device-1", "Chrome", "127.0.0.1", trust: true);
		Assert.False(string.IsNullOrEmpty(deviceRecordResult.DeviceToken));
		TwoFactorDeviceDto twoFactorDeviceDto = sysTwoFactorService.GetDevices(userId).Single();
		Assert.True(twoFactorDeviceDto.Trusted);
		Assert.NotNull(twoFactorDeviceDto.TrustUntil);
		Assert.True(twoFactorDeviceDto.TrustUntil > DateTime.Now);
		Assert.Equal(1, sysTwoFactorService.GetStatus(userId).TrustedDeviceCount);
		Assert.False(sysTwoFactorService.RequiresTwoFactor(TwoFactorTestSupport.GetUser(db, userId), deviceRecordResult.DeviceToken));
	}

	[Fact]
	public void RecordLoginDevice_普通登录不应把已有信任清掉()
	{
		ISqlSugarClient db = _db.Db;
		string secretCipher = TotpHelper.ProtectSecret(TotpHelper.GenerateSecret());
		long userId = TwoFactorTestSupport.AddUser(db, "tf_dev_keep_trust", 1, secretCipher);
		SysTwoFactorService sysTwoFactorService = TwoFactorTestSupport.CreateService(db);
		DeviceRecordResult deviceRecordResult = sysTwoFactorService.RecordLoginDevice(userId, null, "device-1", "Chrome", "127.0.0.1", trust: true);
		sysTwoFactorService.RecordLoginDevice(userId, sysTwoFactorService.HashDeviceToken(deviceRecordResult.DeviceToken), "device-1", "Chrome", "127.0.0.2");
		TwoFactorDeviceDto twoFactorDeviceDto = sysTwoFactorService.GetDevices(userId).Single();
		Assert.True(twoFactorDeviceDto.Trusted);
		Assert.Equal("127.0.0.2", twoFactorDeviceDto.LoginIp);
	}

	[Fact]
	public void RemoveDevice_移除后该设备再次登录会重新判定为新设备()
	{
		ISqlSugarClient db = _db.Db;
		long userId = TwoFactorTestSupport.AddUser(db, "tf_dev_remove");
		SysTwoFactorService sysTwoFactorService = TwoFactorTestSupport.CreateService(db);
		Assert.True(sysTwoFactorService.RecordLoginDevice(userId, null, "device-A", "Chrome", "127.0.0.1").IsNewDevice);
		long id = sysTwoFactorService.GetDevices(userId).Single().Id;
		Assert.True(sysTwoFactorService.RemoveDevice(userId, id));
		Assert.Empty(sysTwoFactorService.GetDevices(userId));
		Assert.True(sysTwoFactorService.RecordLoginDevice(userId, null, "device-A", "Chrome", "127.0.0.1").IsNewDevice);
	}

	[Fact]
	public void RecordLoginDevice_超过设备上限_应淘汰最久未用的非信任设备且保留受信任设备()
	{
		ISqlSugarClient db = _db.Db;
		long userId = TwoFactorTestSupport.AddUser(db, "tf_dev_cap");
		SysTwoFactorService sysTwoFactorService = TwoFactorTestSupport.CreateService(db);
		DateTime dateTime = DateTime.Now.AddDays(-30.0);
		for (int i = 1; i <= 20; i++)
		{
			db.Insertable(new SysUser2faDevice
			{
				UserId = userId,
				DeviceId = $"seed-{i}",
				DeviceName = "Chrome",
				LoginIp = "127.0.0.1",
				TrustUntil = dateTime.AddDays(-1.0),
				LastUsedAt = dateTime.AddMinutes(i),
				CreatedAt = dateTime.AddMinutes(i)
			}).ExecuteCommand();
		}
		db.Insertable(new SysUser2faDevice
		{
			UserId = userId,
			DeviceId = "trusted-device",
			DeviceName = "Chrome",
			LoginIp = "127.0.0.1",
			TrustUntil = DateTime.Now.AddDays(7.0),
			LastUsedAt = dateTime.AddDays(-2.0),
			CreatedAt = dateTime.AddDays(-2.0)
		}).ExecuteCommand();
		Assert.True(sysTwoFactorService.RecordLoginDevice(userId, null, "brand-new", "Chrome", "127.0.0.1").IsNewDevice);
		List<TwoFactorDeviceDto> devices = sysTwoFactorService.GetDevices(userId);
		Assert.Equal(20, devices.Count);
		Assert.Contains((IEnumerable<TwoFactorDeviceDto>)devices, (Predicate<TwoFactorDeviceDto>)((TwoFactorDeviceDto d) => d.DeviceId == "brand-new"));
		Assert.Contains((IEnumerable<TwoFactorDeviceDto>)devices, (Predicate<TwoFactorDeviceDto>)((TwoFactorDeviceDto d) => d.DeviceId == "trusted-device"));
		Assert.DoesNotContain((IEnumerable<TwoFactorDeviceDto>)devices, (Predicate<TwoFactorDeviceDto>)((TwoFactorDeviceDto d) => d.DeviceId == "seed-1"));
		Assert.DoesNotContain((IEnumerable<TwoFactorDeviceDto>)devices, (Predicate<TwoFactorDeviceDto>)((TwoFactorDeviceDto d) => d.DeviceId == "seed-2"));
	}

	[Fact]
	public void RequiresTwoFactor_持服务端签发的设备凭据_应免二次验证()
	{
		ISqlSugarClient db = _db.Db;
		string secretCipher = TotpHelper.ProtectSecret(TotpHelper.GenerateSecret());
		long userId = TwoFactorTestSupport.AddUser(db, "tf_devtoken_trust", 1, secretCipher);
		SysTwoFactorService sysTwoFactorService = TwoFactorTestSupport.CreateService(db);
		DeviceRecordResult deviceRecordResult = sysTwoFactorService.RecordLoginDevice(userId, null, "fp-1", "Chrome", "127.0.0.1", trust: true);
		Assert.False(string.IsNullOrEmpty(deviceRecordResult.DeviceToken));
		Assert.False(sysTwoFactorService.RequiresTwoFactor(TwoFactorTestSupport.GetUser(db, userId), deviceRecordResult.DeviceToken));
	}

	[Fact]
	public void RequiresTwoFactor_仅凭指纹或伪造凭据_不得免二次验证()
	{
		ISqlSugarClient db = _db.Db;
		string secretCipher = TotpHelper.ProtectSecret(TotpHelper.GenerateSecret());
		long userId = TwoFactorTestSupport.AddUser(db, "tf_devtoken_fp", 1, secretCipher);
		SysTwoFactorService sysTwoFactorService = TwoFactorTestSupport.CreateService(db);
		sysTwoFactorService.RecordLoginDevice(userId, null, "fp-1", "Chrome", "127.0.0.1", trust: true);
		SysUser user = TwoFactorTestSupport.GetUser(db, userId);
		Assert.True(sysTwoFactorService.RequiresTwoFactor(user, null));
		Assert.True(sysTwoFactorService.RequiresTwoFactor(user, "forged-device-token"));
	}

	[Fact]
	public void RecordLoginDevice_重新记住设备_应轮换凭据且旧凭据立即失效()
	{
		ISqlSugarClient db = _db.Db;
		string secretCipher = TotpHelper.ProtectSecret(TotpHelper.GenerateSecret());
		long userId = TwoFactorTestSupport.AddUser(db, "tf_devtoken_rotate", 1, secretCipher);
		SysTwoFactorService sysTwoFactorService = TwoFactorTestSupport.CreateService(db);
		DeviceRecordResult deviceRecordResult = sysTwoFactorService.RecordLoginDevice(userId, null, "fp-1", "Chrome", "127.0.0.1", trust: true);
		DeviceRecordResult deviceRecordResult2 = sysTwoFactorService.RecordLoginDevice(userId, sysTwoFactorService.HashDeviceToken(deviceRecordResult.DeviceToken), "fp-1", "Chrome", "127.0.0.2", trust: true);
		Assert.NotEqual(deviceRecordResult.DeviceToken, deviceRecordResult2.DeviceToken);
		Assert.Single(sysTwoFactorService.GetDevices(userId));
		SysUser user = TwoFactorTestSupport.GetUser(db, userId);
		Assert.True(sysTwoFactorService.RequiresTwoFactor(user, deviceRecordResult.DeviceToken));
		Assert.False(sysTwoFactorService.RequiresTwoFactor(user, deviceRecordResult2.DeviceToken));
	}

	[Fact]
	public void RecordLoginDevice_勾选记住设备时_不得按指纹归并既有记录()
	{
		ISqlSugarClient db = _db.Db;
		long userId = TwoFactorTestSupport.AddUser(db, "tf_devtoken_nomerge");
		SysTwoFactorService sysTwoFactorService = TwoFactorTestSupport.CreateService(db);
		db.Insertable(new SysUser2faDevice
		{
			UserId = userId,
			DeviceId = "fp-1",
			DeviceName = "Old",
			LoginIp = "127.0.0.1",
			TrustUntil = new DateTime(1900, 1, 1),
			LastUsedAt = DateTime.Now,
			CreatedAt = DateTime.Now
		}).ExecuteCommand();
		DeviceRecordResult deviceRecordResult = sysTwoFactorService.RecordLoginDevice(userId, null, "fp-1", "Chrome", "127.0.0.1", trust: true);
		Assert.Equal(2, sysTwoFactorService.GetDevices(userId).Count);
		Assert.False(string.IsNullOrEmpty(deviceRecordResult.DeviceToken));
		Assert.Equal(1, sysTwoFactorService.GetStatus(userId).TrustedDeviceCount);
	}

	[Fact]
	public void GetDevices_应返回全部已登记设备_而不只是受信任的()
	{
		ISqlSugarClient db = _db.Db;
		long userId = TwoFactorTestSupport.AddUser(db, "tf_dev_all");
		SysTwoFactorService sysTwoFactorService = TwoFactorTestSupport.CreateService(db);
		sysTwoFactorService.RecordLoginDevice(userId, null, "device-trusted", "Chrome", "127.0.0.1", trust: true);
		sysTwoFactorService.RecordLoginDevice(userId, null, "device-plain", "Firefox", "127.0.0.2");
		List<TwoFactorDeviceDto> devices = sysTwoFactorService.GetDevices(userId);
		Assert.Equal(2, devices.Count);
		Assert.Single(devices, (TwoFactorDeviceDto d) => d.Trusted);
		Assert.Equal(1, sysTwoFactorService.GetStatus(userId).TrustedDeviceCount);
	}

	[Fact]
	public void Reset_应清空设备信任但保留设备登记()
	{
		ISqlSugarClient db = _db.Db;
		long userId = TwoFactorTestSupport.AddUser(db, "tf_dev_reset");
		SysTwoFactorService sysTwoFactorService = TwoFactorTestSupport.CreateService(db);
		TwoFactorInitDto twoFactorInitDto = sysTwoFactorService.Init(userId, "tf_dev_reset");
		sysTwoFactorService.Enable(userId, "Test@123456", TotpHelper.ComputeCurrentCode(twoFactorInitDto.Secret));
		sysTwoFactorService.RecordLoginDevice(userId, null, "device-A", "Chrome", "127.0.0.1", trust: true);
		Assert.True(sysTwoFactorService.GetDevices(userId).Single().Trusted);
		sysTwoFactorService.Reset(userId);
		TwoFactorDeviceDto twoFactorDeviceDto = sysTwoFactorService.GetDevices(userId).Single();
		Assert.False(twoFactorDeviceDto.Trusted);
		Assert.Null(twoFactorDeviceDto.TrustUntil);
		Assert.Equal(0, sysTwoFactorService.GetStatus(userId).TrustedDeviceCount);
	}

	[Fact]
	public void VerifyCodeOrThrow_认证器动态码_应返回Totp凭据()
	{
		ISqlSugarClient db = _db.Db;
		long userId = TwoFactorTestSupport.AddUser(db, "tf_cred_totp");
		SysTwoFactorService sysTwoFactorService = TwoFactorTestSupport.CreateService(db);
		TwoFactorInitDto twoFactorInitDto = sysTwoFactorService.Init(userId, "tf_cred_totp");
		sysTwoFactorService.Enable(userId, "Test@123456", TotpHelper.ComputeCurrentCode(twoFactorInitDto.Secret));
		SysUser user = TwoFactorTestSupport.GetUser(db, userId);
		TwoFactorCredential actual = sysTwoFactorService.VerifyCodeOrThrow(user, TotpHelper.ComputeCode(twoFactorInitDto.Secret, DateTimeOffset.UtcNow.ToUnixTimeSeconds() + 30));
		Assert.Equal(TwoFactorCredential.Totp, actual);
	}

	[Fact]
	public void VerifyCodeOrThrow_一次性恢复码_应返回RecoveryCode并发送高危告警()
	{
		ISqlSugarClient db = _db.Db;
		long uid = TwoFactorTestSupport.AddUser(db, "tf_cred_recovery");
		SysTwoFactorService sysTwoFactorService = TwoFactorTestSupport.CreateService(db, out var msgMock);
		TwoFactorInitDto twoFactorInitDto = sysTwoFactorService.Init(uid, "tf_cred_recovery");
		TwoFactorEnableResultDto twoFactorEnableResultDto = sysTwoFactorService.Enable(uid, "Test@123456", TotpHelper.ComputeCurrentCode(twoFactorInitDto.Secret));
		SysUser user = TwoFactorTestSupport.GetUser(db, uid);
		int recoveryCodeRemain = sysTwoFactorService.GetStatus(uid).RecoveryCodeRemain;
		msgMock.Invocations.Clear();
		TwoFactorCredential actual = sysTwoFactorService.VerifyCodeOrThrow(user, twoFactorEnableResultDto.RecoveryCodes[0]);
		Assert.Equal(TwoFactorCredential.RecoveryCode, actual);
		msgMock.Verify((ISysUserMsgService m) => m.AddSysUserMsg(uid, It.Is((string c) => c.Contains("恢复码使用提醒")), UserMsgType.SYSTEM), Times.Once);
		Assert.Equal(recoveryCodeRemain - 1, sysTwoFactorService.GetStatus(uid).RecoveryCodeRemain);
	}

	[Fact]
	public void HandlePasswordChanged_已启用2FA_应清空设备信任并通知用户()
	{
		ISqlSugarClient db = _db.Db;
		string secretCipher = TotpHelper.ProtectSecret(TotpHelper.GenerateSecret());
		long uid = TwoFactorTestSupport.AddUser(db, "tf_pwd_changed", 1, secretCipher);
		SysTwoFactorService sysTwoFactorService = TwoFactorTestSupport.CreateService(db, out var msgMock);
		DeviceRecordResult deviceRecordResult = sysTwoFactorService.RecordLoginDevice(uid, null, "device-A", "Chrome", "127.0.0.1", trust: true);
		Assert.True(sysTwoFactorService.GetDevices(uid).Single().Trusted);
		msgMock.Invocations.Clear();
		sysTwoFactorService.HandlePasswordChanged(uid);
		Assert.False(sysTwoFactorService.GetDevices(uid).Single().Trusted);
		Assert.True(sysTwoFactorService.RequiresTwoFactor(TwoFactorTestSupport.GetUser(db, uid), deviceRecordResult.DeviceToken));
		Assert.Single(sysTwoFactorService.GetDevices(uid));
		msgMock.Verify((ISysUserMsgService m) => m.AddSysUserMsg(uid, It.Is((string c) => c.Contains("密码已变更")), UserMsgType.SYSTEM), Times.Once);
	}

	[Fact]
	public void HandlePasswordChanged_未启用2FA_只清信任不打扰用户()
	{
		ISqlSugarClient db = _db.Db;
		long userId = TwoFactorTestSupport.AddUser(db, "tf_pwd_changed_nomfa");
		SysTwoFactorService sysTwoFactorService = TwoFactorTestSupport.CreateService(db, out var msgMock);
		sysTwoFactorService.RecordLoginDevice(userId, null, "device-A", "Chrome", "127.0.0.1", trust: true);
		msgMock.Invocations.Clear();
		sysTwoFactorService.HandlePasswordChanged(userId);
		Assert.Equal(0, sysTwoFactorService.GetStatus(userId).TrustedDeviceCount);
		msgMock.Verify((ISysUserMsgService m) => m.AddSysUserMsg(It.IsAny<long>(), It.IsAny<string>(), It.IsAny<UserMsgType>()), Times.Never);
	}

	[Fact]
	public void GetAvailableMethods_已启用双因子_应返回totp()
	{
		ISqlSugarClient db = _db.Db;
		long userId = TwoFactorTestSupport.AddUser(db, "tf_methods_on");
		SysTwoFactorService sysTwoFactorService = TwoFactorTestSupport.CreateService(db);
		TwoFactorInitDto twoFactorInitDto = sysTwoFactorService.Init(userId, "tf_methods_on");
		sysTwoFactorService.Enable(userId, "Test@123456", TotpHelper.ComputeCurrentCode(twoFactorInitDto.Secret));
		Assert.Equal(new string[1] { "totp" }, sysTwoFactorService.GetAvailableMethods(TwoFactorTestSupport.GetUser(db, userId)));
		Assert.Equal(new string[1] { "totp" }, sysTwoFactorService.GetStatus(userId).Methods);
	}

	[Fact]
	public void GetAvailableMethods_未启用双因子_应返回空()
	{
		ISqlSugarClient db = _db.Db;
		long userId = TwoFactorTestSupport.AddUser(db, "tf_methods_off");
		SysTwoFactorService sysTwoFactorService = TwoFactorTestSupport.CreateService(db);
		Assert.Empty(sysTwoFactorService.GetAvailableMethods(TwoFactorTestSupport.GetUser(db, userId)));
		Assert.Empty(sysTwoFactorService.GetStatus(userId).Methods);
	}

	[Fact]
	public void GetAvailableMethods_密钥不可用_仍应保留入口()
	{
		ISqlSugarClient db = _db.Db;
		long userId = TwoFactorTestSupport.AddUser(db, "tf_methods_badsecret", 1, "not-a-valid-cipher");
		SysTwoFactorService sysTwoFactorService = TwoFactorTestSupport.CreateService(db);
		Assert.Equal(new string[1] { "totp" }, sysTwoFactorService.GetAvailableMethods(TwoFactorTestSupport.GetUser(db, userId)));
	}

	[Fact]
	public void GetPreferredMethod_为空或值不可用_应回退默认方法()
	{
		ISqlSugarClient db = _db.Db;
		long uid = TwoFactorTestSupport.AddUser(db, "tf_methods_prefer");
		SysTwoFactorService sysTwoFactorService = TwoFactorTestSupport.CreateService(db);
		TwoFactorInitDto twoFactorInitDto = sysTwoFactorService.Init(uid, "tf_methods_prefer");
		sysTwoFactorService.Enable(uid, "Test@123456", TotpHelper.ComputeCurrentCode(twoFactorInitDto.Secret));
		Assert.Equal("totp", sysTwoFactorService.GetPreferredMethod(TwoFactorTestSupport.GetUser(db, uid)));
		(from it in db.Updateable<SysUser>().SetColumns((SysUser it) => it.TwoFactorPreferredMethod == "webauthn")
			where it.UserId == uid
			select it).ExecuteCommand();
		Assert.Equal("totp", sysTwoFactorService.GetPreferredMethod(TwoFactorTestSupport.GetUser(db, uid)));
		Assert.Equal("totp", sysTwoFactorService.GetStatus(uid).PreferredMethod);
	}
}
