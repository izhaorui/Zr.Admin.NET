using System;
using System.Text;
using Infrastructure.Helper;
using Xunit;

namespace ZR.Tests;

[Collection("WfTests")]
public class TwoFactorTotpHelperTests
{
	private const string RfcSecretAscii = "12345678901234567890";

	private static readonly string RfcSecretBase32 = TotpHelper.EncodeBase32(Encoding.ASCII.GetBytes("12345678901234567890"));

	[Fact]
	public void Base32_编码应与公认值一致()
	{
		Assert.Equal("GEZDGNBVGY3TQOJQGEZDGNBVGY3TQOJQ", RfcSecretBase32);
	}

	[Fact]
	public void Base32_编解码应可往返()
	{
		Assert.Equal(Encoding.ASCII.GetBytes("12345678901234567890"), TotpHelper.DecodeBase32(RfcSecretBase32));
	}

	[Fact]
	public void Base32_解码应容忍空格连字符与补位符_大小写不敏感()
	{
		byte[] expected = TotpHelper.DecodeBase32(RfcSecretBase32);
		Assert.Equal(expected, TotpHelper.DecodeBase32(RfcSecretBase32.ToLowerInvariant()));
		Assert.Equal(expected, TotpHelper.DecodeBase32(RfcSecretBase32 + "======"));
		Assert.Equal(expected, TotpHelper.DecodeBase32("GEZD GNBV GY3T QOJQ GEZD GNBV GY3T QOJQ"));
	}

	[Fact]
	public void Base32_非法字符应抛异常_由调用方转为校验失败()
	{
		Assert.Throws<ArgumentException>(() => TotpHelper.DecodeBase32("NOT-BASE32-!"));
		Assert.Throws<ArgumentException>(() => TotpHelper.DecodeBase32(""));
	}

	[Theory]
	[InlineData(new object[] { 59L, "94287082" })]
	[InlineData(new object[] { 1111111109L, "07081804" })]
	[InlineData(new object[] { 1111111111L, "14050471" })]
	[InlineData(new object[] { 1234567890L, "89005924" })]
	[InlineData(new object[] { 2000000000L, "69279037" })]
	[InlineData(new object[] { 20000000000L, "65353130" })]
	public void ComputeCode_应通过RFC6238官方测试向量(long unixSeconds, string expected)
	{
		Assert.Equal(expected, TotpHelper.ComputeCode(RfcSecretBase32, unixSeconds, 8));
	}

	[Fact]
	public void ComputeCode_六位应为八位的低六位()
	{
		string text = TotpHelper.ComputeCode(RfcSecretBase32, 59L, 8);
		Assert.Equal(text.Substring(2), TotpHelper.ComputeCode(RfcSecretBase32, 59L));
	}

	[Fact]
	public void ComputeCode_同一时间步内应保持稳定()
	{
		string secret = TotpHelper.GenerateSecret();
		long num = 1234567890L;
		Assert.Equal(TotpHelper.ComputeCode(secret, num), TotpHelper.ComputeCode(secret, num + 29));
		Assert.NotEqual(TotpHelper.ComputeCode(secret, num), TotpHelper.ComputeCode(secret, num + 30));
	}

	[Fact]
	public void ValidateCode_当前时间步应命中并返回该步()
	{
		string secret = TotpHelper.GenerateSecret();
		long num = DateTimeOffset.UtcNow.ToUnixTimeSeconds() / 30;
		long unixTimeSeconds = num * 30;
		Assert.Equal(num, TotpHelper.ValidateCode(secret, TotpHelper.ComputeCode(secret, unixTimeSeconds)));
	}

	[Fact]
	public void ValidateCode_前后一个时间步应被容忍_用于吸收客户端时钟漂移()
	{
		string secret = TotpHelper.GenerateSecret();
		long num = DateTimeOffset.UtcNow.ToUnixTimeSeconds() / 30;
		long num2 = num * 30;
		long? value = TotpHelper.ValidateCode(secret, TotpHelper.ComputeCode(secret, num2 - 30));
		long? value2 = TotpHelper.ValidateCode(secret, TotpHelper.ComputeCode(secret, num2 + 30));
		Assert.NotNull(value);
		Assert.NotNull(value2);
		Assert.InRange(value.Value, num - 1, num + 1);
		Assert.InRange(value2.Value, num - 1, num + 1);
	}

	[Fact]
	public void ValidateCode_超出前后一个时间步应被拒绝()
	{
		string secret = TotpHelper.GenerateSecret();
		long num = DateTimeOffset.UtcNow.ToUnixTimeSeconds() / 30;
		long num2 = num * 30;
		Assert.Null(TotpHelper.ValidateCode(secret, TotpHelper.ComputeCode(secret, num2 - 90)));
		Assert.Null(TotpHelper.ValidateCode(secret, TotpHelper.ComputeCode(secret, num2 + 90)));
	}

	[Fact]
	public void ValidateCode_非法输入应一律拒绝_且不抛异常()
	{
		string secret = TotpHelper.GenerateSecret();
		Assert.Null(TotpHelper.ValidateCode(secret, null));
		Assert.Null(TotpHelper.ValidateCode(secret, ""));
		Assert.Null(TotpHelper.ValidateCode(secret, "12345"));
		Assert.Null(TotpHelper.ValidateCode(secret, "1234567"));
		Assert.Null(TotpHelper.ValidateCode(secret, "abcdef"));
		Assert.Null(TotpHelper.ValidateCode("NOT-BASE32-!", "123456"));
		Assert.Null(TotpHelper.ValidateCode(null, "123456"));
	}

	[Fact]
	public void GenerateSecret_应为合法Base32且长度符合预期()
	{
		string text = TotpHelper.GenerateSecret();
		Assert.Matches("^[A-Z2-7]{32}$", text);
		Assert.Equal(20, TotpHelper.DecodeBase32(text).Length);
		Assert.NotEqual(text, TotpHelper.GenerateSecret());
	}

	[Fact]
	public void ProtectSecret_应可往返_且密文不含明文()
	{
		TwoFactorTestSupport.EnsureConfig();
		string text = TotpHelper.GenerateSecret();
		string text2 = TotpHelper.ProtectSecret(text);
		Assert.NotEqual(text, text2);
		Assert.DoesNotContain(text, text2);
		Assert.Equal(text, TotpHelper.UnprotectSecret(text2));
	}

	[Fact]
	public void ProtectSecret_相同明文两次密文应不同_因随机nonce()
	{
		TwoFactorTestSupport.EnsureConfig();
		string plainText = TotpHelper.GenerateSecret();
		Assert.NotEqual(TotpHelper.ProtectSecret(plainText), TotpHelper.ProtectSecret(plainText));
	}

	[Fact]
	public void UnprotectSecret_密文被篡改应返回null()
	{
		TwoFactorTestSupport.EnsureConfig();
		byte[] array = Convert.FromBase64String(TotpHelper.ProtectSecret(TotpHelper.GenerateSecret()));
		array[^1] ^= byte.MaxValue;
		Assert.Null(TotpHelper.UnprotectSecret(Convert.ToBase64String(array)));
	}

	[Fact]
	public void UnprotectSecret_密文被替换为他人密文应返回null_Gcm完整性()
	{
		TwoFactorTestSupport.EnsureConfig();
		byte[] sourceArray = Convert.FromBase64String(TotpHelper.ProtectSecret(TotpHelper.GenerateSecret()));
		byte[] array = Convert.FromBase64String(TotpHelper.ProtectSecret(TotpHelper.GenerateSecret()));
		Array.Copy(sourceArray, 0, array, 0, 12);
		Assert.Null(TotpHelper.UnprotectSecret(Convert.ToBase64String(array)));
	}

	[Fact]
	public void UnprotectSecret_非法输入应返回null不抛异常()
	{
		TwoFactorTestSupport.EnsureConfig();
		Assert.Null(TotpHelper.UnprotectSecret(null));
		Assert.Null(TotpHelper.UnprotectSecret(""));
		Assert.Null(TotpHelper.UnprotectSecret("这不是Base64"));
		Assert.Null(TotpHelper.UnprotectSecret("QUJD"));
	}

	[Fact]
	public void UnprotectSecret_加密口令轮换后旧密文应解不开_触发fail_closed条件()
	{
		TwoFactorTestSupport.EnsureConfig("unit-test-twofactor-secret-key-0123456789");
		string cipherText = TotpHelper.ProtectSecret(TotpHelper.GenerateSecret());
		try
		{
			TwoFactorTestSupport.EnsureConfig("rotated-secret-key-0000000000000000");
			Assert.Null(TotpHelper.UnprotectSecret(cipherText));
		}
		finally
		{
			TwoFactorTestSupport.EnsureConfig();
		}
	}

	[Fact]
	public void 恢复码_格式应为五位连字符五位_且避开易混淆字符()
	{
		for (int i = 0; i < 50; i++)
		{
			string actualString = TotpHelper.GenerateRecoveryCode();
			Assert.Matches("^[A-Z2-9]{5}-[A-Z2-9]{5}$", actualString);
			Assert.DoesNotContain("0", actualString);
			Assert.DoesNotContain("O", actualString);
			Assert.DoesNotContain("1", actualString);
			Assert.DoesNotContain("I", actualString);
		}
	}

	[Fact]
	public void 恢复码_哈希应对大小写与连字符与空格不敏感()
	{
		string text = TotpHelper.GenerateRecoveryCode();
		string expected = TotpHelper.HashRecoveryCode(text);
		Assert.Equal(expected, TotpHelper.HashRecoveryCode(text.ToLowerInvariant()));
		Assert.Equal(expected, TotpHelper.HashRecoveryCode(text.Replace("-", "")));
		Assert.Equal(expected, TotpHelper.HashRecoveryCode("  " + text + "  "));
		Assert.Equal(expected, TotpHelper.HashRecoveryCode(text.ToLowerInvariant().Replace("-", string.Empty)));
		Assert.NotEqual(expected, TotpHelper.HashRecoveryCode(TotpHelper.GenerateRecoveryCode()));
	}

	[Fact]
	public void BuildOtpAuthUri_应包含认证器需要的全部参数()
	{
		string actualString = TotpHelper.BuildOtpAuthUri("ZRAdmin", "admin", "ABCDEFGHIJKLMNOPQRSTUV");
		Assert.StartsWith("otpauth://totp/ZRAdmin:admin?", actualString);
		Assert.Contains("secret=ABCDEFGHIJKLMNOPQRSTUV", actualString);
		Assert.Contains("issuer=ZRAdmin", actualString);
		Assert.Contains("algorithm=SHA1", actualString);
		Assert.Contains("digits=6", actualString);
		Assert.Contains("period=30", actualString);
	}
}
