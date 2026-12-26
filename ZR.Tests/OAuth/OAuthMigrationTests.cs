using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Infrastructure;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Moq;
using Xunit;
using ZR.Model.System.Dto;
using ZR.Model.System.Tenant;
using ZR.OAuth;
using ZR.OAuth.Providers;
using ZR.ServiceCore.Services;

namespace ZR.Tests;

[Collection("WfTests")]
public class OAuthMigrationTests : IDisposable
{
	private readonly WfTestDb _db;

	private readonly IConfiguration _previousConfiguration;

	public OAuthMigrationTests(WfTestDb db)
	{
		_db = db;
		_db.Ensure();
		_previousConfiguration = InternalApp.Configuration;
	}

	public void Dispose()
	{
		InternalApp.Configuration = _previousConfiguration;
		new AppSettings(_previousConfiguration ?? new ConfigurationBuilder().Build());
		TenantContext.CurrentTenantId = null;
	}

	[Fact]
	public void 配置解析_租户专用优先且大小写不敏感()
	{
		OAuthSettings oAuthSettings = new OAuthSettings
		{
			Clients = new Dictionary<string, OAuthClientOptions>(StringComparer.OrdinalIgnoreCase)
			{
				["WECHAT_ENTERPRISE"] = new OAuthClientOptions
				{
					ClientId = "shared"
				},
				["WECHAT_ENTERPRISE@1001"] = new OAuthClientOptions
				{
					ClientId = "tenant-1001"
				}
			}
		};
		Assert.Equal("tenant-1001", oAuthSettings.Resolve("WECHAT_ENTERPRISE", "1001").ClientId);
		Assert.Equal("shared", oAuthSettings.Resolve("WECHAT_ENTERPRISE", "1002").ClientId);
		Assert.Equal("tenant-1001", oAuthSettings.Resolve("wechat_enterprise", "1001").ClientId);
		Assert.Equal("shared", oAuthSettings.Resolve("wechat_enterprise", "1002").ClientId);
		Assert.Equal("shared", oAuthSettings.Resolve("WECHAT_ENTERPRISE", null).ClientId);
		Assert.Null(oAuthSettings.Resolve("GITHUB", "1001"));
		Assert.Null(oAuthSettings.Resolve(null, "1001"));
	}

	[Fact]
	public void 第三方身份_绑定键优先unionid_否则回落openid()
	{
		Assert.Equal("union-1", new ExternalUserInfo
		{
			OpenId = "open-1",
			UnionId = "union-1"
		}.UnionKey);
		Assert.Equal("open-1", new ExternalUserInfo
		{
			OpenId = "open-1",
			UnionId = string.Empty
		}.UnionKey);
		Assert.Equal("open-1", new ExternalUserInfo
		{
			OpenId = "open-1",
			UnionId = "   "
		}.UnionKey);
		Assert.Null(new ExternalUserInfo().UnionKey);
	}

	[Fact]
	public void 渠道判定_仅微信小程序走端内登录()
	{
		Assert.True(OAuthSources.IsMiniProgram("wechat_mini"));
		Assert.True(OAuthSources.IsMiniProgram("WECHAT_MINI"));
		Assert.False(OAuthSources.IsMiniProgram("WECHAT_OPEN"));
		Assert.False(OAuthSources.IsMiniProgram(null));
	}

	[Fact]
	public void state_一次性消费_并发只有一个请求成功()
	{
		OAuthStateCache cache = new OAuthStateCache();
		string state = cache.Issue();
		Assert.True(cache.containsKey(state));
		Assert.Equal("1", cache.get(state));
		int success = 0;
		Parallel.For(0, 8, (int _) =>
		{
			if (cache.TryConsume(state))
			{
				Interlocked.Increment(ref success);
			}
		});
		Assert.Equal(1, success);
		cache.remove(state);
		Assert.False(cache.containsKey(state));
		Assert.False(cache.TryConsume(state));
	}

	[Fact]
	public void state上下文_按state回读且租户互不串扰()
	{
		OAuthStateCache oAuthStateCache = new OAuthStateCache();
		string state = oAuthStateCache.IssueWithContext(new OAuthStateContext
		{
			AuthSource = "GITHUB",
			TenantId = "1001",
			ClientId = "device-a",
			Scene = "login"
		});
		string state2 = oAuthStateCache.IssueWithContext(new OAuthStateContext
		{
			AuthSource = "GITEE",
			TenantId = "1002",
			ClientId = "device-b",
			Scene = "bind",
			BindUserId = 7L
		});
		OAuthStateContext context = oAuthStateCache.GetContext(state);
		OAuthStateContext context2 = oAuthStateCache.GetContext(state2);
		Assert.Equal("GITHUB", context.AuthSource);
		Assert.Equal("1001", context.TenantId);
		Assert.Equal("device-a", context.ClientId);
		Assert.Equal("login", context.Scene);
		Assert.Equal(0L, context.BindUserId);
		Assert.Equal("GITEE", context2.AuthSource);
		Assert.Equal("1002", context2.TenantId);
		Assert.Equal("bind", context2.Scene);
		Assert.Equal(7L, context2.BindUserId);
		Assert.Null(oAuthStateCache.GetContext("not-exist-state"));
		Assert.Null(oAuthStateCache.GetContext(null));
	}

	[Fact]
	public void 工厂_总开关关闭时拒绝所有渠道()
	{
		CustomException ex = Assert.Throws<CustomException>(() => OAuthProviderFactory.Create("GITHUB", "0", new OAuthSettings
		{
			Enabled = false
		}));
		Assert.Contains("未启用", ex.Message);
	}

	[Fact]
	public void 工厂_缺少authSource时拒绝()
	{
		CustomException ex = Assert.Throws<CustomException>(() => OAuthProviderFactory.Create("  ", "0", EnabledSettings()));
		Assert.Contains("authSource", ex.Message);
	}

	[Fact]
	public void 工厂_渠道未配置时拒绝()
	{
		CustomException ex = Assert.Throws<CustomException>(() => OAuthProviderFactory.Create("GITHUB", "0", EnabledSettings()));
		Assert.Contains("未配置", ex.Message);
	}

	[Fact]
	public void 工厂_网页渠道与小程序映射到不同实现()
	{
		OAuthSettings oAuthSettings = EnabledSettings();
		oAuthSettings.Clients["GITHUB"] = GithubClient();
		oAuthSettings.Clients["WECHAT_MINI"] = new OAuthClientOptions
		{
			ClientId = "wx-mini-appid",
			ClientSecret = "wx-mini-secret"
		};
		IOAuthProvider iOAuthProvider = OAuthProviderFactory.Create("github", "0", oAuthSettings);
		Assert.IsType<CollectiveOAuthProvider>(iOAuthProvider);
		Assert.True(iOAuthProvider.SupportsWebAuthorize);
		Assert.Equal("GITHUB", iOAuthProvider.AuthSource);
		IOAuthProvider iOAuthProvider2 = OAuthProviderFactory.Create("wechat_mini", "0", oAuthSettings);
		Assert.IsType<WeChatMiniProvider>(iOAuthProvider2);
		Assert.False(iOAuthProvider2.SupportsWebAuthorize);
		Assert.Equal("WECHAT_MINI", iOAuthProvider2.AuthSource);
	}

	[Fact]
	public void 工厂_钉钉与支付宝明确拒绝()
	{
		OAuthSettings settings = EnabledSettings();
		settings.Clients["DINGTALK"] = new OAuthClientOptions
		{
			ClientId = "ding-id"
		};
		settings.Clients["ALIPAY_MP"] = new OAuthClientOptions
		{
			ClientId = "ali-id"
		};
		settings.Clients["SOME_NEW_CHANNEL"] = new OAuthClientOptions
		{
			ClientId = "new-id"
		};
		CustomException ex = Assert.Throws<CustomException>(() => OAuthProviderFactory.Create("DINGTALK", "0", settings));
		Assert.Contains("钉钉", ex.Message);
		CustomException ex2 = Assert.Throws<CustomException>(() => OAuthProviderFactory.Create("ALIPAY_MP", "0", settings));
		Assert.Contains("支付宝", ex2.Message);
		CustomException ex3 = Assert.Throws<CustomException>(() => OAuthProviderFactory.Create("SOME_NEW_CHANNEL", "0", settings));
		Assert.Contains("未接入授权库", ex3.Message);
	}

	[Fact]
	public void 网页授权_地址携带state且已登记到缓存()
	{
		OAuthSettings oAuthSettings = EnabledSettings();
		oAuthSettings.Clients["GITHUB"] = GithubClient();
		IOAuthProvider iOAuthProvider = OAuthProviderFactory.Create("GITHUB", "0", oAuthSettings);
		string text = Guid.NewGuid().ToString("N");
		string text2 = iOAuthProvider.BuildAuthorizeUrl(text, "0");
		Assert.Contains("github.com", text2, StringComparison.OrdinalIgnoreCase);
		Assert.Equal(text, ExtractQuery(text2, "state"));
		Assert.True(new OAuthStateCache().containsKey(text), "授权地址生成后 state 未登记，回调必然校验失败");
	}

	[Fact]
	public void 小程序_不支持网页授权入口()
	{
		OAuthSettings oAuthSettings = EnabledSettings();
		oAuthSettings.Clients["WECHAT_MINI"] = new OAuthClientOptions
		{
			ClientId = "wx-mini-appid",
			ClientSecret = "wx-mini-secret"
		};
		IOAuthProvider provider = OAuthProviderFactory.Create("WECHAT_MINI", "0", oAuthSettings);
		CustomException ex = Assert.Throws<CustomException>(() => provider.BuildAuthorizeUrl("s", "0"));
		Assert.Contains("无需跳转授权页", ex.Message);
	}

	[Fact]
	public async Task 小程序_本地校验拒绝非法请求()
	{
		OAuthSettings settings = EnabledSettings();
		settings.Clients["WECHAT_MINI"] = new OAuthClientOptions
		{
			ClientId = "wx-mini-appid",
			ClientSecret = string.Empty
		};
		IOAuthProvider missingSecret = OAuthProviderFactory.Create("WECHAT_MINI", "0", settings);
		await Assert.ThrowsAsync<CustomException>(() => missingSecret.ExchangeAsync("code", "state", "0"));
		settings.Clients["WECHAT_MINI"] = new OAuthClientOptions
		{
			ClientId = "wx-mini-appid",
			ClientSecret = "wx-mini-secret"
		};
		IOAuthProvider provider = OAuthProviderFactory.Create("WECHAT_MINI", "0", settings);
		await Assert.ThrowsAsync<CustomException>(() => provider.ExchangeAsync("  ", "state", "0"));
		await Assert.ThrowsAsync<CustomException>(() => provider.ExchangeAsync("code", "unknown-state", "0"));
		OAuthStateCache cache = new OAuthStateCache();
		string otherChannelState = cache.IssueWithContext(new OAuthStateContext
		{
			AuthSource = "GITHUB",
			TenantId = "0",
			Scene = "login"
		});
		Assert.Contains("授权已失效", (await Assert.ThrowsAsync<CustomException>(() => provider.ExchangeAsync("code", otherChannelState, "0"))).Message);
	}

	[Fact]
	public void 授权入口_绑定场景写入state上下文()
	{
		UseConfig(("OAuth:Enabled", "true"), ("OAuth:Clients:GITHUB:ClientId", "gh-client-id"), ("OAuth:Clients:GITHUB:ClientSecret", "gh-client-secret"), ("OAuth:Clients:GITHUB:RedirectUri", "https://api.example.com/oauth/callback"));
		SysThirdAccountService sysThirdAccountService = CreateService();
		ThirdAuthorizeDto dto = new ThirdAuthorizeDto
		{
			AuthSource = "github",
			TenantId = "0",
			ClientId = "device-a"
		};
		string url = sysThirdAccountService.BuildAuthorizeUrl(dto, 42L);
		string text = ExtractQuery(url, "state");
		Assert.False(string.IsNullOrWhiteSpace(text));
		OAuthStateContext stateContext = sysThirdAccountService.GetStateContext(text);
		Assert.NotNull(stateContext);
		Assert.Equal("GITHUB", stateContext.AuthSource);
		Assert.Equal("bind", stateContext.Scene);
		Assert.Equal(42L, stateContext.BindUserId);
		Assert.Equal("device-a", stateContext.ClientId);
		Assert.Equal("0", stateContext.TenantId);
	}

	[Fact]
	public void 授权入口_默认是登录场景()
	{
		UseConfig(("OAuth:Enabled", "true"), ("OAuth:Clients:GITHUB:ClientId", "gh-client-id"), ("OAuth:Clients:GITHUB:ClientSecret", "gh-client-secret"), ("OAuth:Clients:GITHUB:RedirectUri", "https://api.example.com/oauth/callback"));
		SysThirdAccountService sysThirdAccountService = CreateService();
		string url = sysThirdAccountService.BuildAuthorizeUrl(new ThirdAuthorizeDto
		{
			AuthSource = "GITHUB",
			TenantId = "0"
		}, 0L);
		OAuthStateContext stateContext = sysThirdAccountService.GetStateContext(ExtractQuery(url, "state"));
		Assert.Equal("login", stateContext.Scene);
		Assert.Equal(0L, stateContext.BindUserId);
	}

	[Fact]
	public void 预发state_写入登录场景上下文()
	{
		UseConfig(("OAuth:Enabled", "true"), ("OAuth:Clients:WECHAT_MINI:ClientId", "wx-mini-appid"), ("OAuth:Clients:WECHAT_MINI:ClientSecret", "wx-mini-secret"));
		SysThirdAccountService sysThirdAccountService = CreateService();
		string text = sysThirdAccountService.IssueAppState(new ThirdStateDto
		{
			AuthSource = "wechat_mini",
			TenantId = "0",
			ClientId = "device-a"
		});
		Assert.False(string.IsNullOrWhiteSpace(text));
		OAuthStateContext stateContext = sysThirdAccountService.GetStateContext(text);
		Assert.Equal("WECHAT_MINI", stateContext.AuthSource);
		Assert.Equal("login", stateContext.Scene);
		Assert.Equal("device-a", stateContext.ClientId);
		Assert.Equal(sysThirdAccountService.GetStateExpireMinutes(), OAuthSettings.Current.StateMinutes);
	}

	[Fact]
	public void 授权入口_小程序被引导到端内登录()
	{
		UseConfig(("OAuth:Enabled", "true"), ("OAuth:Clients:WECHAT_MINI:ClientId", "wx-mini-appid"), ("OAuth:Clients:WECHAT_MINI:ClientSecret", "wx-mini-secret"));
		SysThirdAccountService service = CreateService();
		CustomException ex = Assert.Throws<CustomException>(() => service.BuildAuthorizeUrl(new ThirdAuthorizeDto
		{
			AuthSource = "WECHAT_MINI",
			TenantId = "0"
		}, 0L));
		Assert.Contains("无需跳转授权页", ex.Message);
	}

	[Fact]
	public async Task 登录接口_拒绝绑定场景的state()
	{
		UseConfig(("OAuth:Enabled", "true"));
		SysThirdAccountService service = CreateService();
		OAuthStateCache cache = new OAuthStateCache();
		string state = cache.IssueWithContext(new OAuthStateContext
		{
			AuthSource = "GITHUB",
			TenantId = "0",
			Scene = "bind",
			BindUserId = 1L
		});
		Assert.Contains("仅用于绑定", (await Assert.ThrowsAsync<CustomException>(() => service.LoginByCode(new ThirdLoginDto
		{
			Code = "code",
			State = state
		}))).Message);
	}

	[Fact]
	public async Task 登录接口_请求租户与state租户不一致时拒绝()
	{
		UseConfig(("OAuth:Enabled", "true"));
		TenantContext.CurrentTenantId = "1002";
		SysThirdAccountService service = CreateService();
		OAuthStateCache cache = new OAuthStateCache();
		string state = cache.IssueWithContext(new OAuthStateContext
		{
			AuthSource = "GITHUB",
			TenantId = "1001",
			Scene = "login"
		});
		Assert.Contains("租户", (await Assert.ThrowsAsync<CustomException>(() => service.LoginByCode(new ThirdLoginDto
		{
			Code = "code",
			State = state
		}))).Message);
	}

	[Fact]
	public async Task 登录接口_未知state拒绝()
	{
		UseConfig(("OAuth:Enabled", "true"));
		SysThirdAccountService service = CreateService();
		Assert.Contains("授权已失效", (await Assert.ThrowsAsync<CustomException>(() => service.LoginByCode(new ThirdLoginDto
		{
			Code = "code",
			State = "unknown-state"
		}))).Message);
	}

	[Fact]
	public void 回调地址_租户显式配置优先于全局()
	{
		UseConfig(("OAuth:FrontendCallbackUrl", "https://global.example.com/sociallogin"), ("OAuth:FrontendCallbackUrls:1001", "https://tenant1001.example.com/sociallogin"));
		SysThirdAccountService sysThirdAccountService = CreateService();
		Assert.Equal("https://tenant1001.example.com/sociallogin", sysThirdAccountService.ResolveFrontendCallbackUrl("1001"));
		Assert.Equal("https://global.example.com/sociallogin", sysThirdAccountService.ResolveFrontendCallbackUrl("1002"));
	}

	[Fact]
	public void 回调地址_按租户域名与回调路径推导()
	{
		UseConfig(("OAuth:FrontendCallbackUrl", "https://global.example.com/sociallogin"), ("OAuth:FrontendCallbackPath", "/sociallogin"), ("TenantSettings:RootDomains:0", "shop.com"));
		Mock<ISysTenantService> mock = new Mock<ISysTenantService>();
		mock.Setup((ISysTenantService x) => x.GetByTenantId("acme")).Returns(new SysTenant
		{
			TenantId = "acme",
			Domain = "acme"
		});
		mock.Setup((ISysTenantService x) => x.GetByTenantId("corp")).Returns(new SysTenant
		{
			TenantId = "corp",
			Domain = "https://corp.example.com/"
		});
		SysThirdAccountService sysThirdAccountService = CreateService(mock.Object);
		Assert.Equal("https://acme.shop.com/sociallogin", sysThirdAccountService.ResolveFrontendCallbackUrl("acme"));
		Assert.Equal("https://corp.example.com/sociallogin", sysThirdAccountService.ResolveFrontendCallbackUrl("corp"));
	}

	[Fact]
	public void 回调地址_主租户回落全局配置()
	{
		UseConfig(("OAuth:FrontendCallbackUrl", "https://global.example.com/sociallogin"), ("TenantSettings:RootDomains:0", "shop.com"));
		Mock<ISysTenantService> mock = new Mock<ISysTenantService>();
		mock.Setup((ISysTenantService x) => x.GetByTenantId(It.IsAny<string>())).Returns((SysTenant)null);
		SysThirdAccountService sysThirdAccountService = CreateService(mock.Object);
		Assert.Equal("https://global.example.com/sociallogin", sysThirdAccountService.ResolveFrontendCallbackUrl(App.MainDbConfigId));
		Assert.Equal("https://unknown-tenant.shop.com/sociallogin", sysThirdAccountService.ResolveFrontendCallbackUrl("unknown-tenant"));
	}

	private static OAuthSettings EnabledSettings()
	{
		return new OAuthSettings
		{
			Enabled = true,
			Clients = new Dictionary<string, OAuthClientOptions>(StringComparer.OrdinalIgnoreCase)
		};
	}

	private static OAuthClientOptions GithubClient()
	{
		return new OAuthClientOptions
		{
			ClientId = "gh-client-id",
			ClientSecret = "gh-client-secret",
			RedirectUri = "https://api.example.com/oauth/callback",
			Scope = "user:email"
		};
	}

	private static void UseConfig(params (string Key, string Value)[] settings)
	{
		new AppSettings(InternalApp.Configuration = new ConfigurationBuilder().AddInMemoryCollection(settings.Select(((string Key, string Value) x) => new KeyValuePair<string, string>(x.Key, x.Value))).Build());
	}

	private static SysThirdAccountService CreateService(ISysTenantService tenantService = null)
	{
		Mock<IHttpContextAccessor> mock = new Mock<IHttpContextAccessor>();
		mock.SetupGet((IHttpContextAccessor x) => x.HttpContext).Returns(new DefaultHttpContext());
		return new SysThirdAccountService(Mock.Of<ISysLoginService>(), Mock.Of<ISysLoginAuditService>(), Mock.Of<ISysUserService>(), Mock.Of<ISysTwoFactorService>(), tenantService ?? Mock.Of<ISysTenantService>(), mock.Object);
	}

	private static string ExtractQuery(string url, string name)
	{
		if (string.IsNullOrWhiteSpace(url))
		{
			return null;
		}
		int num = url.IndexOf('?');
		if (num < 0 || num == url.Length - 1)
		{
			return null;
		}
		string[] array = url.Substring(num + 1).Split('&', StringSplitOptions.RemoveEmptyEntries);
		foreach (string text in array)
		{
			int num2 = text.IndexOf('=');
			if (num2 > 0 && string.Equals(text.Substring(0, num2), name, StringComparison.OrdinalIgnoreCase))
			{
				return Uri.UnescapeDataString(text.Substring(num2 + 1));
			}
		}
		return null;
	}
}
