using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using Infrastructure;
using Infrastructure.Model;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using ZR.Infrastructure.AI;

namespace ZR.Tests;

[Collection("AiConfigStatic")]
public class AiOptionsResolverTests
{
	private static Dictionary<string, string> FileSettings(string source)
	{
		return new Dictionary<string, string>
		{
			["AiConfig:Source"] = source,
			["AiOptions:Enable"] = "true",
			["AiOptions:Provider"] = "qwen",
			["AiOptions:Model"] = "file-model",
			["AiOptions:ApiKey"] = "file-key",
			["AiOptions:Providers:0:Provider"] = "qwen",
			["AiOptions:Providers:0:Model"] = "file-provider-model",
			["AiOptions:Providers:0:ApiKey"] = "file-provider-key"
		};
	}

	private static string DbOptions(string provider, string model = "db-model", string apiKey = "db-key", string visionProvider = null)
	{
		return JsonSerializer.Serialize(new AiOptions
		{
			Enable = true,
			Provider = provider,
			Model = model,
			ApiKey = apiKey,
			VisionProvider = visionProvider
		});
	}

	private static AiProviderSnapshot Snapshot(string provider, string name, string apiKey, string model, string visionModel = null, int timeoutSeconds = 0)
	{
		return new AiProviderSnapshot
		{
			Provider = provider,
			Name = name,
			BaseUrl = "https://" + provider + ".internal",
			ChatEndpoint = "/v1/chat/completions",
			ApiKey = apiKey,
			Model = model,
			VisionModel = visionModel,
			TimeoutSeconds = timeoutSeconds
		};
	}

	[Fact]
	public void 配置源file_即使库中有配置也只读文件()
	{
		using AiConfigTestHost aiConfigTestHost = new AiConfigTestHost();
		FakeAiConfigStore store = new FakeAiConfigStore
		{
			Json = DbOptions("deepseek")
		};
		aiConfigTestHost.UseEnvironment("Production").UseFileConfiguration(FileSettings("file")).UseServices((IServiceCollection s) =>
		{
			s.AddSingleton((IAiConfigStore)store);
		});
		AiOptions aiOptions = AiOptionsResolver.Get();
		Assert.Equal("qwen", aiOptions.Provider);
		Assert.Equal("file-model", aiOptions.Model);
		Assert.Equal("file-key", aiOptions.ApiKey);
		Assert.Equal(0, store.Reads);
	}

	[Fact]
	public void 配置源auto_非生产环境只读文件_不查库()
	{
		using AiConfigTestHost aiConfigTestHost = new AiConfigTestHost();
		FakeAiConfigStore store = new FakeAiConfigStore
		{
			Json = DbOptions("deepseek")
		};
		aiConfigTestHost.UseEnvironment("Development").UseFileConfiguration(FileSettings("auto")).UseServices((IServiceCollection s) =>
		{
			s.AddSingleton((IAiConfigStore)store);
		});
		AiOptions aiOptions = AiOptionsResolver.Get();
		Assert.Equal("qwen", aiOptions.Provider);
		Assert.Equal("file-model", aiOptions.Model);
		Assert.Equal(0, store.Reads);
	}

	[Fact]
	public void 配置源auto_生产环境库配置覆盖文件()
	{
		using AiConfigTestHost aiConfigTestHost = new AiConfigTestHost();
		FakeAiConfigStore store = new FakeAiConfigStore
		{
			Json = DbOptions("deepseek", "db-deepseek", "db-deepseek-key")
		};
		aiConfigTestHost.UseEnvironment("Production").UseFileConfiguration(FileSettings("auto")).UseServices((IServiceCollection s) =>
		{
			s.AddSingleton((IAiConfigStore)store);
		});
		AiOptions aiOptions = AiOptionsResolver.Get();
		Assert.Equal("deepseek", aiOptions.Provider);
		Assert.Equal("db-deepseek", aiOptions.Model);
		Assert.Equal("db-deepseek-key", aiOptions.ApiKey);
		Assert.Equal(1, store.Reads);
	}

	[Fact]
	public void 配置源auto_生产环境库读取失败_宽松回退文件()
	{
		using AiConfigTestHost aiConfigTestHost = new AiConfigTestHost();
		FakeAiConfigStore store = new FakeAiConfigStore
		{
			Fail = true,
			Error = "表不存在"
		};
		aiConfigTestHost.UseEnvironment("Production").UseFileConfiguration(FileSettings("auto")).UseServices((IServiceCollection s) =>
		{
			s.AddSingleton((IAiConfigStore)store);
		});
		AiOptions aiOptions = AiOptionsResolver.Get();
		Assert.Equal("qwen", aiOptions.Provider);
		Assert.Equal("file-model", aiOptions.Model);
	}

	[Fact]
	public void 配置源auto_生产环境库中无配置_回退文件()
	{
		using AiConfigTestHost aiConfigTestHost = new AiConfigTestHost();
		FakeAiConfigStore store = new FakeAiConfigStore
		{
			Json = null
		};
		aiConfigTestHost.UseEnvironment("Production").UseFileConfiguration(FileSettings("auto")).UseServices((IServiceCollection s) =>
		{
			s.AddSingleton((IAiConfigStore)store);
		});
		AiOptions aiOptions = AiOptionsResolver.Get();
		Assert.Equal("file-model", aiOptions.Model);
		Assert.Equal(1, store.Reads);
	}

	[Fact]
	public void 配置源db_库中无配置_仍回退文件()
	{
		using AiConfigTestHost aiConfigTestHost = new AiConfigTestHost();
		FakeAiConfigStore store = new FakeAiConfigStore
		{
			Json = "  "
		};
		aiConfigTestHost.UseEnvironment("Production").UseFileConfiguration(FileSettings("db")).UseServices((IServiceCollection s) =>
		{
			s.AddSingleton((IAiConfigStore)store);
			s.AddSingleton((IAiProviderStore)new FakeAiProviderStore());
		});
		AiOptions aiOptions = AiOptionsResolver.Get();
		Assert.Equal("file-model", aiOptions.Model);
		Assert.Equal("file-provider-model", aiOptions.Providers.Single().Model);
	}

	[Theory]
	[InlineData(new object[] { "表不存在", "db" })]
	[InlineData(new object[] { "密文无法解密", "db" })]
	[InlineData(new object[] { "", "db" })]
	public void 配置源db_库读取失败_失败关闭而不是用文件旧值顶上(string error, string source)
	{
		using AiConfigTestHost aiConfigTestHost = new AiConfigTestHost();
		FakeAiConfigStore store = new FakeAiConfigStore
		{
			Fail = true,
			Error = error
		};
		aiConfigTestHost.UseEnvironment("Production").UseFileConfiguration(FileSettings(source)).UseServices((IServiceCollection s) =>
		{
			s.AddSingleton((IAiConfigStore)store);
		});
		CustomException ex = Assert.Throws<CustomException>(() => AiOptionsResolver.Get());
		Assert.Contains("AiConfig:Source=db", ex.Message);
		Assert.Contains("已停止使用 AI", ex.Message);
	}

	[Fact]
	public void 配置源db_库中配置为null_失败关闭()
	{
		using AiConfigTestHost aiConfigTestHost = new AiConfigTestHost();
		FakeAiConfigStore store = new FakeAiConfigStore
		{
			Json = "null"
		};
		aiConfigTestHost.UseEnvironment("Production").UseFileConfiguration(FileSettings("db")).UseServices((IServiceCollection s) =>
		{
			s.AddSingleton((IAiConfigStore)store);
		});
		CustomException ex = Assert.Throws<CustomException>(() => AiOptionsResolver.Get());
		Assert.Contains("缺少 Provider", ex.Message);
	}

	[Fact]
	public void 配置源db_库中配置非法JSON_失败关闭()
	{
		using AiConfigTestHost aiConfigTestHost = new AiConfigTestHost();
		FakeAiConfigStore store = new FakeAiConfigStore
		{
			Json = "{not-json"
		};
		aiConfigTestHost.UseEnvironment("Production").UseFileConfiguration(FileSettings("db")).UseServices((IServiceCollection s) =>
		{
			s.AddSingleton((IAiConfigStore)store);
		});
		Assert.Throws<CustomException>(() => AiOptionsResolver.Get());
	}

	[Fact]
	public void 配置源db_存储未注册_失败关闭()
	{
		using AiConfigTestHost aiConfigTestHost = new AiConfigTestHost();
		aiConfigTestHost.UseEnvironment("Production").UseFileConfiguration(FileSettings("db")).UseServices((IServiceCollection _) =>
		{
		});
		CustomException ex = Assert.Throws<CustomException>(() => AiOptionsResolver.Get());
		Assert.Contains("未注册", ex.Message);
	}

	[Fact]
	public void 配置源db_宿主容器未初始化_失败关闭()
	{
		using AiConfigTestHost aiConfigTestHost = new AiConfigTestHost();
		aiConfigTestHost.UseEnvironment("Production").UseFileConfiguration(FileSettings("db"));
		InternalApp.ServiceProvider = null;
		CustomException ex = Assert.Throws<CustomException>(() => AiOptionsResolver.Get());
		Assert.Contains("容器未初始化", ex.Message);
	}

	[Fact]
	public void 库中有渠道_覆盖文件Providers并对齐顶层字段与候选链()
	{
		using AiConfigTestHost aiConfigTestHost = new AiConfigTestHost();
		FakeAiConfigStore store = new FakeAiConfigStore
		{
			Json = DbOptions("qwen")
		};
		FakeAiProviderStore providers = new FakeAiProviderStore
		{
			Providers = 
			{
				Snapshot("qwen", "主渠道", "qwen-key", "qwen-plus", "qwen-vl-plus", 30),
				Snapshot("qwen", "备用渠道", "qwen-backup", "qwen-plus"),
				Snapshot("openai", "OpenAI", "openai-key", "gpt-4o-mini")
			}
		};
		aiConfigTestHost.UseEnvironment("Production").UseFileConfiguration(FileSettings("db")).UseServices((IServiceCollection s) =>
		{
			s.AddSingleton((IAiConfigStore)store);
			s.AddSingleton((IAiProviderStore)providers);
		});
		AiOptions aiOptions = AiOptionsResolver.Get();
		Assert.Equal(3, aiOptions.Providers.Count);
		Assert.Equal("主渠道", aiOptions.Providers[0].Label);
		Assert.Equal("qwen", aiOptions.Provider);
		Assert.Equal("https://qwen.internal", aiOptions.BaseUrl);
		Assert.Equal("/v1/chat/completions", aiOptions.ChatEndpoint);
		Assert.Equal("qwen-key", aiOptions.ApiKey);
		Assert.Equal("qwen-plus", aiOptions.Model);
		Assert.Null(aiOptions.VisionModel);
		Assert.Null(aiOptions.VisionApiKey);
		Assert.Equal("qwen-vl-plus", aiOptions.Providers[0].VisionModel);
		Assert.Equal(2, aiOptions.ProviderChain.Count);
		Assert.All(aiOptions.ProviderChain, (AiProviderOptions x) =>
		{
			Assert.Equal("qwen", x.Provider);
		});
		Assert.Equal("qwen-key", aiOptions.ProviderChain[0].ApiKey);
		Assert.Equal("qwen-backup", aiOptions.ProviderChain[1].ApiKey);
	}

	[Fact]
	public void 库中无渠道_不注入渠道且候选链为空()
	{
		using AiConfigTestHost aiConfigTestHost = new AiConfigTestHost();
		FakeAiConfigStore store = new FakeAiConfigStore
		{
			Json = DbOptions("qwen")
		};
		FakeAiProviderStore providers = new FakeAiProviderStore();
		aiConfigTestHost.UseEnvironment("Production").UseFileConfiguration(FileSettings("db")).UseServices((IServiceCollection s) =>
		{
			s.AddSingleton((IAiConfigStore)store);
			s.AddSingleton((IAiProviderStore)providers);
		});
		AiOptions aiOptions = AiOptionsResolver.Get();
		Assert.Null(aiOptions.Providers);
		Assert.Null(aiOptions.ProviderChain);
		Assert.Equal("qwen", aiOptions.Provider);
	}

	[Fact]
	public void 全局Provider在渠道表不存在_回退第一条渠道()
	{
		using AiConfigTestHost aiConfigTestHost = new AiConfigTestHost();
		FakeAiConfigStore store = new FakeAiConfigStore
		{
			Json = DbOptions("openai")
		};
		FakeAiProviderStore providers = new FakeAiProviderStore
		{
			Providers = { Snapshot("qwen", "主渠道", "qwen-key", "qwen-plus") }
		};
		aiConfigTestHost.UseEnvironment("Production").UseFileConfiguration(FileSettings("db")).UseServices((IServiceCollection s) =>
		{
			s.AddSingleton((IAiConfigStore)store);
			s.AddSingleton((IAiProviderStore)providers);
		});
		AiOptions aiOptions = AiOptionsResolver.Get();
		Assert.Equal("qwen", aiOptions.Provider);
		Assert.Equal("https://qwen.internal", aiOptions.BaseUrl);
		Assert.Equal("qwen-key", aiOptions.ApiKey);
	}

	[Fact]
	public void 视觉Provider在渠道表不存在_清空以便回退主渠道()
	{
		using AiConfigTestHost aiConfigTestHost = new AiConfigTestHost();
		FakeAiConfigStore store = new FakeAiConfigStore
		{
			Json = DbOptions("qwen", "db-model", "db-key", "openai")
		};
		FakeAiProviderStore providers = new FakeAiProviderStore
		{
			Providers = { Snapshot("qwen", "主渠道", "qwen-key", "qwen-plus", "qwen-vl-plus") }
		};
		aiConfigTestHost.UseEnvironment("Production").UseFileConfiguration(FileSettings("db")).UseServices((IServiceCollection s) =>
		{
			s.AddSingleton((IAiConfigStore)store);
			s.AddSingleton((IAiProviderStore)providers);
		});
		AiOptions aiOptions = AiOptionsResolver.Get();
		Assert.Null(aiOptions.VisionProvider);
	}

	[Fact]
	public void 非数据库源_不读渠道表()
	{
		using AiConfigTestHost aiConfigTestHost = new AiConfigTestHost();
		FakeAiConfigStore store = new FakeAiConfigStore
		{
			Json = DbOptions("deepseek")
		};
		FakeAiProviderStore providers = new FakeAiProviderStore
		{
			Providers = { Snapshot("qwen", "主渠道", "qwen-key", "qwen-plus") }
		};
		aiConfigTestHost.UseEnvironment("Production").UseFileConfiguration(FileSettings("file")).UseServices((IServiceCollection s) =>
		{
			s.AddSingleton((IAiConfigStore)store);
			s.AddSingleton((IAiProviderStore)providers);
		});
		AiOptions aiOptions = AiOptionsResolver.Get();
		Assert.Equal(0, providers.Reads);
		Assert.Equal("file-provider-model", aiOptions.Providers.Single().Model);
	}

	[Fact]
	public void 诊断_auto非生产_标注只读文件并提示环境不一致()
	{
		using AiConfigTestHost aiConfigTestHost = new AiConfigTestHost();
		aiConfigTestHost.UseEnvironment("Development").UseFileConfiguration(FileSettings("auto")).UseServices((IServiceCollection _) =>
		{
		});
		AiOptionsResolution aiOptionsResolution = AiOptionsResolver.Resolve();
		Assert.Equal("auto", aiOptionsResolution.Source);
		Assert.Equal("Development", aiOptionsResolution.Environment);
		Assert.False(aiOptionsResolution.DatabaseEnabled);
		Assert.False(aiOptionsResolution.GlobalFromDatabase);
		Assert.Equal("ai.json", aiOptionsResolution.GlobalSource);
		Assert.Contains((IEnumerable<string>)aiOptionsResolution.Warnings, (Predicate<string>)((string x) => x.Contains("非 Production")));
	}

	[Fact]
	public void 诊断_db配置与渠道齐全_标出ai_config与ai_provider()
	{
		using AiConfigTestHost aiConfigTestHost = new AiConfigTestHost();
		FakeAiConfigStore store = new FakeAiConfigStore
		{
			Json = DbOptions("qwen")
		};
		FakeAiProviderStore providers = new FakeAiProviderStore
		{
			Providers = { Snapshot("qwen", "主渠道", "qwen-key", "qwen-plus") }
		};
		aiConfigTestHost.UseEnvironment("Production").UseFileConfiguration(FileSettings("db")).UseServices((IServiceCollection s) =>
		{
			s.AddSingleton((IAiConfigStore)store);
			s.AddSingleton((IAiProviderStore)providers);
		});
		AiOptionsResolution aiOptionsResolution = AiOptionsResolver.Resolve();
		Assert.True(aiOptionsResolution.GlobalFromDatabase);
		Assert.Equal("ai_config", aiOptionsResolution.GlobalSource);
		Assert.Equal("ai_provider", aiOptionsResolution.ProviderSource);
		Assert.Equal(1, aiOptionsResolution.ProviderCount);
		Assert.Equal("主渠道", aiOptionsResolution.ActiveProviderName);
		Assert.DoesNotContain(aiOptionsResolution.Warnings, warning => warning.Contains("没有渠道列表"));
	}

	[Fact]
	public void 诊断_库中无配置_db源回退文件并给出告警()
	{
		using AiConfigTestHost aiConfigTestHost = new AiConfigTestHost();
		FakeAiConfigStore store = new FakeAiConfigStore
		{
			Json = null
		};
		aiConfigTestHost.UseEnvironment("Production").UseFileConfiguration(FileSettings("db")).UseServices((IServiceCollection s) =>
		{
			s.AddSingleton((IAiConfigStore)store);
			s.AddSingleton((IAiProviderStore)new FakeAiProviderStore());
		});
		AiOptionsResolution aiOptionsResolution = AiOptionsResolver.Resolve();
		Assert.False(aiOptionsResolution.GlobalFromDatabase);
		Assert.Equal("ai.json", aiOptionsResolution.GlobalSource);
		Assert.Equal("ai.json", aiOptionsResolution.ProviderSource);
		Assert.Contains((IEnumerable<string>)aiOptionsResolution.Warnings, (Predicate<string>)((string x) => x.Contains("库中无")));
		Assert.Contains((IEnumerable<string>)aiOptionsResolution.Warnings, (Predicate<string>)((string x) => x.Contains("ai_provider")));
	}

	[Fact]
	public void 诊断_数据库全局配置没有渠道时提示不能保证回退可用()
	{
		using AiConfigTestHost host = new AiConfigTestHost();
		host.UseEnvironment("Production").UseFileConfiguration(FileSettings("db")).UseServices(services =>
		{
			services.AddSingleton<IAiConfigStore>(new FakeAiConfigStore { Json = DbOptions("qwen") });
			services.AddSingleton<IAiProviderStore>(new FakeAiProviderStore());
		});
		var resolution = AiOptionsResolver.Resolve();
		Assert.Equal("ai_config", resolution.ProviderSource);
		Assert.Contains(resolution.Warnings, warning => warning.Contains("不能保证回退可用"));
	}

	[Fact]
	public void 序列化_AiOptions不落盘运行时渠道候选链()
	{
		string actualString = JsonSerializer.Serialize(new AiOptions
		{
			ProviderChain = new List<AiProviderOptions>
			{
				new AiProviderOptions
				{
					Provider = "qwen",
					ApiKey = "secret"
				}
			}
		});
		Assert.DoesNotContain("ProviderChain", actualString);
	}
}
