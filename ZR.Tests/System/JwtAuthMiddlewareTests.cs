using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Threading.Tasks;
using Infrastructure;
using Infrastructure.Model;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Moq;
using Xunit;
using ZR.ServiceCore.Middleware;
using ZR.ServiceCore.Services;

namespace ZR.Tests;

public class JwtAuthMiddlewareTests
{
	[Fact]
	public async Task InvokeAsync_临近过期续期token_应同步续期双因子会话标记()
	{
		new AppSettings(InternalApp.Configuration = MemoryConfigurationBuilderExtensions.AddInMemoryCollection(initialData: new Dictionary<string, string>
		{
			{ "MainDb", "0" },
			{ "JwtSettings:SecretKey", "jwt-secret-for-test-0123456789abcdef" },
			{ "JwtSettings:Issuer", "zr-test" },
			{ "JwtSettings:Audience", "zr-test" },
			{ "JwtSettings:Expire", "1" },
			{ "JwtSettings:RefreshTokenTime", "5" }
		}, configurationBuilder: new ConfigurationBuilder()).Build());
		long userId = 9900001L;
		string sessionId = Guid.NewGuid().ToString("N");
		LoginUser loginUser = new LoginUser
		{
			UserId = userId,
			UserName = "renew_user",
			TenantId = "0",
			SessionId = sessionId,
			DeptId = 1L,
			TwoFactorOk = true,
			Permissions = new List<string>()
		};
		string token = JwtUtil.GenerateJwtToken(JwtUtil.AddClaims(loginUser));
		DefaultHttpContext context = new DefaultHttpContext();
		context.Connection.RemoteIpAddress = IPAddress.Loopback;
		context.Request.Path = "/api/demo";
		context.Request.Headers["Authorization"] = "Bearer " + token;
		context.SetEndpoint(new Endpoint((HttpContext _) => Task.CompletedTask, new EndpointMetadataCollection(), "demo"));
		JwtAuthMiddleware middleware = new JwtAuthMiddleware(options: Options.Create(new OptionsSetting
		{
			SingleLogin = false,
			JwtSettings = new JwtSettings
			{
				RefreshTokenTime = 5
			}
		}), next: (HttpContext _) => Task.CompletedTask, logger: NullLogger<JwtAuthMiddleware>.Instance);
		Assert.False(CacheService.IsTwoFactorSessionOk(userId, sessionId));
		await middleware.InvokeAsync(context, ActiveUserService().Object, ActiveTenantService().Object, NoIdleTimeoutConfigService(), NoPermissionService());
		Assert.True(CacheService.IsTwoFactorSessionOk(userId, sessionId));
	}

	[Fact]
	public async Task InvokeAsync_路径含点且命中端点_未登录必须被拒绝()
	{
		DefaultHttpContext context = NewContext("/system/CommonLang/key/a.b", null);
		JwtAuthMiddleware middleware = NewMiddleware();
		await middleware.InvokeAsync(context, ActiveUserService().Object, ActiveTenantService().Object, NoIdleTimeoutConfigService(), NoPermissionService());
		string body = ReadBody(context);
		Assert.Contains("401", body);
	}

	[Fact]
	public async Task InvokeAsync_用户已被禁用_返回401且不续期()
	{
		long userId = 9900002L;
		DefaultHttpContext context = NewContext("/api/demo", NewToken(userId, "disabled_user", "0"));
		Mock<ISysUserService> userService = new Mock<ISysUserService>();
		userService.Setup((ISysUserService s) => s.IsUserActive(userId)).Returns(value: false);
		JwtAuthMiddleware middleware = NewMiddleware();
		await middleware.InvokeAsync(context, userService.Object, ActiveTenantService().Object, NoIdleTimeoutConfigService(), NoPermissionService());
		Assert.Contains("401", ReadBody(context));
		Assert.False(context.Response.Headers.ContainsKey("X-Refresh-Token"));
	}

	[Fact]
	public async Task InvokeAsync_租户已停用_返回401()
	{
		long userId = 9900003L;
		DefaultHttpContext context = NewContext("/api/demo", NewToken(userId, "tenant_user", "tenant-suspended"));
		Mock<ISysTenantService> tenantService = new Mock<ISysTenantService>();
		tenantService.Setup((ISysTenantService s) => s.IsTenantActive("tenant-suspended")).Returns(value: false);
		JwtAuthMiddleware middleware = NewMiddleware();
		await middleware.InvokeAsync(context, ActiveUserService().Object, tenantService.Object, NoIdleTimeoutConfigService(), NoPermissionService());
		Assert.Contains("401", ReadBody(context));
		Assert.False(context.Response.Headers.ContainsKey("X-Refresh-Token"));
	}

	private static Mock<ISysUserService> ActiveUserService()
	{
		Mock<ISysUserService> mock = new Mock<ISysUserService>();
		mock.Setup((ISysUserService s) => s.IsUserActive(It.IsAny<long>())).Returns(value: true);
		return mock;
	}

	private static Mock<ISysTenantService> ActiveTenantService()
	{
		Mock<ISysTenantService> mock = new Mock<ISysTenantService>();
		mock.Setup((ISysTenantService s) => s.IsTenantActive(It.IsAny<string>())).Returns(value: true);
		return mock;
	}

	private static ISysConfigService NoIdleTimeoutConfigService()
	{
		return new Mock<ISysConfigService>().Object;
	}

	private static ISysPermissionService NoPermissionService()
	{
		return new Mock<ISysPermissionService>().Object;
	}

	private static JwtAuthMiddleware NewMiddleware()
	{
		IOptions<OptionsSetting> options = Options.Create(new OptionsSetting
		{
			SingleLogin = false,
			JwtSettings = new JwtSettings
			{
				RefreshTokenTime = 5
			}
		});
		return new JwtAuthMiddleware((HttpContext _) => Task.CompletedTask, NullLogger<JwtAuthMiddleware>.Instance, options);
	}

	private static DefaultHttpContext NewContext(string path, string token)
	{
		DefaultHttpContext defaultHttpContext = new DefaultHttpContext();
		defaultHttpContext.Connection.RemoteIpAddress = IPAddress.Loopback;
		defaultHttpContext.Request.Path = path;
		defaultHttpContext.Response.Body = new MemoryStream();
		if (!string.IsNullOrEmpty(token))
		{
			defaultHttpContext.Request.Headers["Authorization"] = "Bearer " + token;
		}
		defaultHttpContext.SetEndpoint(new Endpoint((HttpContext _) => Task.CompletedTask, new EndpointMetadataCollection(), "demo"));
		return defaultHttpContext;
	}

	private static string NewToken(long userId, string userName, string tenantId)
	{
		EnsureJwtConfig();
		LoginUser user = new LoginUser
		{
			UserId = userId,
			UserName = userName,
			TenantId = tenantId,
			SessionId = Guid.NewGuid().ToString("N"),
			DeptId = 1L,
			Permissions = new List<string>()
		};
		return JwtUtil.GenerateJwtToken(JwtUtil.AddClaims(user));
	}

	private static void EnsureJwtConfig()
	{
		Dictionary<string, string> initialData = new Dictionary<string, string>
		{
			{ "MainDb", "0" },
			{ "JwtSettings:SecretKey", "jwt-secret-for-test-0123456789abcdef" },
			{ "JwtSettings:Issuer", "zr-test" },
			{ "JwtSettings:Audience", "zr-test" },
			{ "JwtSettings:Expire", "1" },
			{ "JwtSettings:RefreshTokenTime", "5" }
		};
		new AppSettings(InternalApp.Configuration = new ConfigurationBuilder().AddInMemoryCollection(initialData).Build());
	}

	private static string ReadBody(DefaultHttpContext context)
	{
		context.Response.Body.Seek(0L, SeekOrigin.Begin);
		using StreamReader streamReader = new StreamReader(context.Response.Body);
		return streamReader.ReadToEnd();
	}
}
