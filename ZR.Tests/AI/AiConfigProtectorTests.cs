using System;
using Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using ZR.Infrastructure.AI;
using System.Text.Json;

namespace ZR.Tests
{
	[Collection("AiConfigStatic")]
	public class AiConfigProtectorTests
	{
		private const string Json = "{\"Provider\":\"qwen\",\"ApiKey\":\"sk-1234567890abcdef\",\"Model\":\"qwen-turbo\"}";

		[Fact]
		public void 加解密往返_密文带enc前缀且库中不含明文密钥()
		{
			using AiConfigTestHost aiConfigTestHost = new AiConfigTestHost();
			aiConfigTestHost.UseEnvironment("Development").UseRealDataProtection();
			AiConfigProtector.ResetCache();
			string text = AiConfigProtector.Protect("{\"Provider\":\"qwen\",\"ApiKey\":\"sk-1234567890abcdef\",\"Model\":\"qwen-turbo\"}");
			Assert.StartsWith("enc:v1:", text);
			Assert.DoesNotContain("sk-1234567890abcdef", text);
			Assert.Equal("{\"Provider\":\"qwen\",\"ApiKey\":\"sk-1234567890abcdef\",\"Model\":\"qwen-turbo\"}", AiConfigProtector.Unprotect(text));
		}

		[Fact]
		public void 同一明文两次加密密文不同_但都能还原()
		{
			using AiConfigTestHost aiConfigTestHost = new AiConfigTestHost();
			aiConfigTestHost.UseEnvironment("Development").UseRealDataProtection();
			AiConfigProtector.ResetCache();
			string text = AiConfigProtector.Protect("{\"Provider\":\"qwen\",\"ApiKey\":\"sk-1234567890abcdef\",\"Model\":\"qwen-turbo\"}");
			string text2 = AiConfigProtector.Protect("{\"Provider\":\"qwen\",\"ApiKey\":\"sk-1234567890abcdef\",\"Model\":\"qwen-turbo\"}");
			Assert.NotEqual(text, text2);
			Assert.Equal("{\"Provider\":\"qwen\",\"ApiKey\":\"sk-1234567890abcdef\",\"Model\":\"qwen-turbo\"}", AiConfigProtector.Unprotect(text));
			Assert.Equal("{\"Provider\":\"qwen\",\"ApiKey\":\"sk-1234567890abcdef\",\"Model\":\"qwen-turbo\"}", AiConfigProtector.Unprotect(text2));
		}

		[Theory]
		[InlineData(new object[] { "raw:{\"ApiKey\":\"plain\"}", "{\"ApiKey\":\"plain\"}" })]
		[InlineData(new object[] { "{\"ApiKey\":\"legacy\"}", "{\"ApiKey\":\"legacy\"}" })]
		public void 解密兼容raw前缀与无前缀历史明文(string stored, string expected)
		{
			AiConfigProtector.ResetCache();
			Assert.Equal(expected, AiConfigProtector.Unprotect(stored));
		}

		[Fact]
		public void 空值原样返回_不触碰保护器()
		{
			AiConfigProtector.ResetCache();
			Assert.Null(AiConfigProtector.Protect(null));
			Assert.Equal(string.Empty, AiConfigProtector.Protect(string.Empty));
			Assert.Null(AiConfigProtector.Unprotect(null));
			Assert.Equal(string.Empty, AiConfigProtector.Unprotect(string.Empty));
		}

		[Fact]
		public void 非生产环境无保护器_降级为raw明文且不阻断保存()
		{
			using AiConfigTestHost aiConfigTestHost = new AiConfigTestHost();
			aiConfigTestHost.UseEnvironment("Development").UseServices((IServiceCollection _) =>
			{
			});
			AiConfigProtector.ResetCache();
			string text = AiConfigProtector.Protect("{\"Provider\":\"qwen\",\"ApiKey\":\"sk-1234567890abcdef\",\"Model\":\"qwen-turbo\"}");
			Assert.StartsWith("raw:", text);
			Assert.Equal("{\"Provider\":\"qwen\",\"ApiKey\":\"sk-1234567890abcdef\",\"Model\":\"qwen-turbo\"}", AiConfigProtector.Unprotect(text));
			AiConfigProtector.EnsureCanProtect();
		}

		[Fact]
		public void 生产环境无保护器_加密与保存闸门都失败关闭()
		{
			using AiConfigTestHost aiConfigTestHost = new AiConfigTestHost();
			aiConfigTestHost.UseEnvironment("Production").UseServices((IServiceCollection _) =>
			{
			});
			AiConfigProtector.ResetCache();
			CustomException ex = Assert.Throws<CustomException>(() =>
			{
				AiConfigProtector.EnsureCanProtect("AI 渠道");
			});
			Assert.Contains("拒绝以明文保存", ex.Message);
			CustomException ex2 = Assert.Throws<CustomException>(() => AiConfigProtector.Protect("{\"Provider\":\"qwen\",\"ApiKey\":\"sk-1234567890abcdef\",\"Model\":\"qwen-turbo\"}"));
			Assert.Contains("已拒绝以明文保存AI 配置", ex2.Message);
		}

		[Fact]
		public void 生产环境无保护器_解密密文时明确报错而不是返回密文()
		{
			using AiConfigTestHost aiConfigTestHost = new AiConfigTestHost();
			aiConfigTestHost.UseEnvironment("Production").UseServices((IServiceCollection _) =>
			{
			});
			AiConfigProtector.ResetCache();
			InvalidOperationException ex = Assert.Throws<InvalidOperationException>(() => AiConfigProtector.Unprotect("enc:v1:not-decryptable"));
			Assert.Contains("数据保护服务不可用", ex.Message);
		}

		[Fact]
		public void 保护器探测失败不缓存_容器就绪后可正常加密()
		{
			using AiConfigTestHost aiConfigTestHost = new AiConfigTestHost();
			aiConfigTestHost.UseEnvironment("Development").UseServices((IServiceCollection _) =>
			{
			});
			AiConfigProtector.ResetCache();
			Assert.StartsWith("raw:", AiConfigProtector.Protect("{\"Provider\":\"qwen\",\"ApiKey\":\"sk-1234567890abcdef\",\"Model\":\"qwen-turbo\"}"));
			aiConfigTestHost.UseRealDataProtection();
			Assert.StartsWith("enc:v1:", AiConfigProtector.Protect("{\"Provider\":\"qwen\",\"ApiKey\":\"sk-1234567890abcdef\",\"Model\":\"qwen-turbo\"}"));
		}

		[Fact]
		public void 保护器解析成功后走缓存_容器再次不可用仍能解密已有密文()
		{
			using AiConfigTestHost aiConfigTestHost = new AiConfigTestHost();
			aiConfigTestHost.UseEnvironment("Development").UseRealDataProtection();
			AiConfigProtector.ResetCache();
			string stored = AiConfigProtector.Protect("{\"Provider\":\"qwen\",\"ApiKey\":\"sk-1234567890abcdef\",\"Model\":\"qwen-turbo\"}");
			InternalApp.ServiceProvider = null;
			Assert.Equal("{\"Provider\":\"qwen\",\"ApiKey\":\"sk-1234567890abcdef\",\"Model\":\"qwen-turbo\"}", AiConfigProtector.Unprotect(stored));
		}
	}

	[Collection("AiConfigStatic")]
	public class AiConfigMaskingTests
	{
		private const string Existing = "{\"Provider\":\"qwen\",\"ApiKey\":\"sk-real-123456\",\"providers\":[{\"provider\":\"qwen\",\"apiKey\":\"key-qwen-1111\"},{\"provider\":\"openai\",\"apiKey\":\"key-openai-2222\"}]}";

		[Fact]
		public void 掩码只作用于敏感字段_数值类token字段不被误伤()
		{
			using JsonDocument jsonDocument = JsonDocument.Parse(AiConfigMasking.MaskSecrets("{\"Provider\":\"qwen\",\"ApiKey\":\"sk-abcdef123456\",\"password\":\"pwd\",\"Token\":\"tok-1234567890\",\"MaxTokens\":1024,\"Model\":\"qwen-turbo\"}"));
			JsonElement rootElement = jsonDocument.RootElement;
			Assert.Equal("****", rootElement.GetProperty("ApiKey").GetString());
			Assert.Equal("****", rootElement.GetProperty("password").GetString());
			Assert.Equal("****", rootElement.GetProperty("Token").GetString());
			Assert.Equal(1024, rootElement.GetProperty("MaxTokens").GetInt32());
			Assert.Equal("qwen-turbo", rootElement.GetProperty("Model").GetString());
		}

		[Theory]
		[InlineData(new object[] { "sk-abc", "****" })]
		[InlineData(new object[] { "12345678", "****" })]
		[InlineData(new object[] { "123456789", "****" })]
		[InlineData(new object[] { "123456789012345678901234567890", "123456789012****7890" })]
		[InlineData(new object[] { "", "" })]
		[InlineData(new object[] { null, null })]
		public void 单值掩码规则(string value, string expected)
		{
			Assert.Equal(expected, AiConfigMasking.MaskValue(value));
		}

		[Theory]
		[InlineData(new object[] { "ApiKey", true })]
		[InlineData(new object[] { "apiKey", true })]
		[InlineData(new object[] { "ClientSecret", true })]
		[InlineData(new object[] { "AccessToken", true })]
		[InlineData(new object[] { "Password", true })]
		[InlineData(new object[] { "Credential", true })]
		[InlineData(new object[] { "Model", false })]
		[InlineData(new object[] { "BaseUrl", false })]
		[InlineData(new object[] { "", false })]
		[InlineData(new object[] { null, false })]
		public void 敏感字段判定(string name, bool expected)
		{
			Assert.Equal(expected, AiConfigMasking.IsSecretKey(name));
		}

		[Fact]
		public void 非法JSON_三个入口都原样返回不抛()
		{
			Assert.Equal("{not-json", AiConfigMasking.MaskSecrets("{not-json"));
			Assert.Equal("{not-json", AiConfigMasking.MergeMaskedSecrets("{not-json", "{\"Provider\":\"qwen\",\"ApiKey\":\"sk-real-123456\",\"providers\":[{\"provider\":\"qwen\",\"apiKey\":\"key-qwen-1111\"},{\"provider\":\"openai\",\"apiKey\":\"key-openai-2222\"}]}"));
			Assert.Null(AiConfigMasking.FindUnresolvedMask("{not-json"));
		}

		[Fact]
		public void 顶层掩码回填库中真实密钥()
		{
			using JsonDocument jsonDocument = JsonDocument.Parse(AiConfigMasking.MergeMaskedSecrets("{\"Provider\":\"qwen\",\"ApiKey\":\"****3456\"}", "{\"Provider\":\"qwen\",\"ApiKey\":\"sk-real-123456\",\"providers\":[{\"provider\":\"qwen\",\"apiKey\":\"key-qwen-1111\"},{\"provider\":\"openai\",\"apiKey\":\"key-openai-2222\"}]}"));
			Assert.Equal("sk-real-123456", jsonDocument.RootElement.GetProperty("ApiKey").GetString());
			Assert.Null(AiConfigMasking.FindUnresolvedMask(AiConfigMasking.MergeMaskedSecrets("{\"Provider\":\"qwen\",\"ApiKey\":\"****3456\"}", "{\"Provider\":\"qwen\",\"ApiKey\":\"sk-real-123456\",\"providers\":[{\"provider\":\"qwen\",\"apiKey\":\"key-qwen-1111\"},{\"provider\":\"openai\",\"apiKey\":\"key-openai-2222\"}]}")));
		}

		[Fact]
		public void 数组项重排后按稳定标识回填_不会把密钥错配给别的渠道()
		{
			using JsonDocument jsonDocument = JsonDocument.Parse(AiConfigMasking.MergeMaskedSecrets("{\"providers\":[{\"provider\":\"openai\",\"apiKey\":\"****2222\"},{\"provider\":\"qwen\",\"apiKey\":\"****1111\"}]}", "{\"Provider\":\"qwen\",\"ApiKey\":\"sk-real-123456\",\"providers\":[{\"provider\":\"qwen\",\"apiKey\":\"key-qwen-1111\"},{\"provider\":\"openai\",\"apiKey\":\"key-openai-2222\"}]}"));
			JsonElement property = jsonDocument.RootElement.GetProperty("providers");
			Assert.Equal("key-openai-2222", property[0].GetProperty("apiKey").GetString());
			Assert.Equal("key-qwen-1111", property[1].GetProperty("apiKey").GetString());
		}

		[Fact]
		public void 新增数组项无法回填_保留掩码并由保存前校验拦截()
		{
			string json = AiConfigMasking.MergeMaskedSecrets("{\"providers\":[{\"provider\":\"moonshot\",\"apiKey\":\"****9999\"}]}", "{\"Provider\":\"qwen\",\"ApiKey\":\"sk-real-123456\",\"providers\":[{\"provider\":\"qwen\",\"apiKey\":\"key-qwen-1111\"},{\"provider\":\"openai\",\"apiKey\":\"key-openai-2222\"}]}");
			using JsonDocument jsonDocument = JsonDocument.Parse(json);
			Assert.Equal("****9999", jsonDocument.RootElement.GetProperty("providers")[0].GetProperty("apiKey").GetString());
			Assert.Equal("providers[0].apiKey", AiConfigMasking.FindUnresolvedMask(json));
		}

		[Fact]
		public void 无稳定标识时退回下标对齐()
		{
			using JsonDocument jsonDocument = JsonDocument.Parse(AiConfigMasking.MergeMaskedSecrets("{\"items\":[{\"apiKey\":\"****\"},{\"apiKey\":\"****\"}]}", "{\"items\":[{\"apiKey\":\"old-1\"},{\"apiKey\":\"old-2\"}]}"));
			JsonElement property = jsonDocument.RootElement.GetProperty("items");
			Assert.Equal("old-1", property[0].GetProperty("apiKey").GetString());
			Assert.Equal("old-2", property[1].GetProperty("apiKey").GetString());
		}

		[Fact]
		public void 非敏感字段的星号值不误报为未回填()
		{
			Assert.Null(AiConfigMasking.FindUnresolvedMask("{\"Model\":\"****qwen\",\"ApiKey\":\"sk-real\"}"));
		}

		[Fact]
		public void 入参或库配置为空_直接返回入参()
		{
			Assert.Equal("{}", AiConfigMasking.MergeMaskedSecrets("{}", null));
			Assert.Equal("{}", AiConfigMasking.MergeMaskedSecrets("{}", "   "));
			Assert.Null(AiConfigMasking.MergeMaskedSecrets(null, "{\"Provider\":\"qwen\",\"ApiKey\":\"sk-real-123456\",\"providers\":[{\"provider\":\"qwen\",\"apiKey\":\"key-qwen-1111\"},{\"provider\":\"openai\",\"apiKey\":\"key-openai-2222\"}]}"));
			Assert.Equal("  ", AiConfigMasking.MergeMaskedSecrets("  ", "{\"Provider\":\"qwen\",\"ApiKey\":\"sk-real-123456\",\"providers\":[{\"provider\":\"qwen\",\"apiKey\":\"key-qwen-1111\"},{\"provider\":\"openai\",\"apiKey\":\"key-openai-2222\"}]}"));
		}

		[Theory]
		[InlineData(new object[] { "****1234", true })]
		[InlineData(new object[] { "****", true })]
		[InlineData(new object[] { "123456789012****7890", true })]
		[InlineData(new object[] { "sk-1234", false })]
		[InlineData(new object[] { "", false })]
		[InlineData(new object[] { null, false })]
		public void 掩码占位判定(string value, bool expected)
		{
			Assert.Equal(expected, AiConfigMasking.IsMasked(value));
		}
	}
}
