using Xunit;
using ZR.Common.Security;

namespace ZR.Tests;

public class PasswordHasherTests
{
	private const string Md5Lower = "e10adc3949ba59abbe56e057f20f883e";

	private const string Md5Upper = "E10ADC3949BA59ABBE56E057F20F883E";

	[Fact]
	public void Verify_大小写MD5均可校验新哈希()
	{
		string stored = PasswordHasher.Hash("E10ADC3949BA59ABBE56E057F20F883E");
		Assert.True(PasswordHasher.Verify("e10adc3949ba59abbe56e057f20f883e", stored));
		Assert.True(PasswordHasher.Verify("E10ADC3949BA59ABBE56E057F20F883E", stored));
	}

	[Fact]
	public void Hash_对MD5统一按小写生成()
	{
		string stored = PasswordHasher.Hash("e10adc3949ba59abbe56e057f20f883e");
		string stored2 = PasswordHasher.Hash("E10ADC3949BA59ABBE56E057F20F883E");
		Assert.True(PasswordHasher.Verify("e10adc3949ba59abbe56e057f20f883e", stored));
		Assert.True(PasswordHasher.Verify("e10adc3949ba59abbe56e057f20f883e", stored2));
		Assert.True(PasswordHasher.Verify("E10ADC3949BA59ABBE56E057F20F883E", stored));
	}

	[Fact]
	public void Verify_旧MD5仍大小写不敏感()
	{
		Assert.True(PasswordHasher.Verify("e10adc3949ba59abbe56e057f20f883e", "E10ADC3949BA59ABBE56E057F20F883E"));
		Assert.True(PasswordHasher.Verify("E10ADC3949BA59ABBE56E057F20F883E", "e10adc3949ba59abbe56e057f20f883e"));
	}

	[Fact]
	public void Verify_非MD5凭据保持区分大小写()
	{
		string stored = PasswordHasher.Hash("plain-secret");
		Assert.True(PasswordHasher.Verify("plain-secret", stored));
		Assert.False(PasswordHasher.Verify("PLAIN-SECRET", stored));
	}

	[Fact]
	public void Verify_错误密码仍应失败()
	{
		string stored = PasswordHasher.Hash("e10adc3949ba59abbe56e057f20f883e");
		Assert.False(PasswordHasher.Verify("00000000000000000000000000000000", stored));
		Assert.False(PasswordHasher.Verify("e10adc3949ba59abbe56e057f20f883e", "not-a-pbkdf2-value"));
		Assert.False(PasswordHasher.Verify(string.Empty, stored));
	}

	[Fact]
	public void NeedsUpgrade_仅旧MD5与空值需要升级()
	{
		Assert.True(PasswordHasher.NeedsUpgrade("e10adc3949ba59abbe56e057f20f883e"));
		Assert.True(PasswordHasher.NeedsUpgrade("E10ADC3949BA59ABBE56E057F20F883E"));
		Assert.True(PasswordHasher.NeedsUpgrade(string.Empty));
		Assert.False(PasswordHasher.NeedsUpgrade(PasswordHasher.Hash("e10adc3949ba59abbe56e057f20f883e")));
	}
}
