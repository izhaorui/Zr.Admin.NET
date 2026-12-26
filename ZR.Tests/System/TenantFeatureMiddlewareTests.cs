using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Claims;
using System.Threading.Tasks;
using Infrastructure;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Xunit;
using ZR.ServiceCore.Middleware;
using ZR.ServiceCore.Services;

namespace ZR.Tests;

[Collection("WfTests")]
public class TenantFeatureMiddlewareTests
{
	private sealed class TenantEnv : IDisposable
	{
		private readonly IConfiguration _oldConfiguration;

		private readonly IServiceProvider _oldServiceProvider;

		private readonly string _oldTenantId;

		public TenantEnv(string tenantId, List<string> planPerms)
		{
			_oldConfiguration = InternalApp.Configuration;
			_oldServiceProvider = InternalApp.ServiceProvider;
			_oldTenantId = TenantContext.CurrentTenantId;
			InternalApp.Configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string>
			{
				{
					"MainDb",
					App.MainDbConfigId
				},
				{ "TenantSettings:UseTenant", "true" }
			}).Build();
			Mock<ISysTenantPlanMenuService> mock = new Mock<ISysTenantPlanMenuService>();
			mock.Setup((ISysTenantPlanMenuService s) => s.GetPermsByTenantId(It.IsAny<string>())).Returns(planPerms);
			InternalApp.ServiceProvider = new ServiceCollection().AddSingleton(mock.Object).BuildServiceProvider();
			TenantContext.CurrentTenantId = tenantId;
		}

		public void Dispose()
		{
			TenantContext.CurrentTenantId = _oldTenantId;
			InternalApp.Configuration = _oldConfiguration;
			InternalApp.ServiceProvider = _oldServiceProvider;
		}
	}

	[Fact]
	public async Task 非主租户_用户名为admin_不再豁免套餐()
	{
		using (new TenantEnv("tenant-bypass", new List<string>()))
		{
			DefaultHttpContext context = NewContext("/api/system/user/list", "system:user:list");
			context.User = new ClaimsPrincipal(new ClaimsIdentity(new Claim[1]
			{
				new Claim("http://schemas.xmlsoap.org/ws/2005/05/identity/claims/name", "admin")
			}, "test"));
			bool nextCalled = false;
			TenantFeatureMiddleware middleware = new TenantFeatureMiddleware((HttpContext _) =>
			{
				nextCalled = true;
				return Task.CompletedTask;
			}, NullLogger<TenantFeatureMiddleware>.Instance);
			await middleware.InvokeAsync(context);
			Assert.False(nextCalled);
			Assert.Equal(403, context.Response.StatusCode);
		}
	}

	[Fact]
	public async Task 主租户_不受套餐限制()
	{
		using (new TenantEnv(App.MainDbConfigId, new List<string>()))
		{
			DefaultHttpContext context = NewContext("/api/system/user/list", "system:user:list");
			bool nextCalled = false;
			TenantFeatureMiddleware middleware = new TenantFeatureMiddleware((HttpContext _) =>
			{
				nextCalled = true;
				return Task.CompletedTask;
			}, NullLogger<TenantFeatureMiddleware>.Instance);
			await middleware.InvokeAsync(context);
			Assert.True(nextCalled);
		}
	}

	[Fact]
	public async Task 非主租户_套餐包含该权限_放行()
	{
		using (new TenantEnv("tenant-ok", new List<string> { "system:user:list" }))
		{
			DefaultHttpContext context = NewContext("/api/system/user/list", "system:user:list");
			bool nextCalled = false;
			TenantFeatureMiddleware middleware = new TenantFeatureMiddleware((HttpContext _) =>
			{
				nextCalled = true;
				return Task.CompletedTask;
			}, NullLogger<TenantFeatureMiddleware>.Instance);
			await middleware.InvokeAsync(context);
			Assert.True(nextCalled);
		}
	}

	[Fact]
	public async Task 非主租户_common标记_不参与套餐校验()
	{
		using (new TenantEnv("tenant-common", new List<string>()))
		{
			DefaultHttpContext context = NewContext("/api/common/demo", "common");
			bool nextCalled = false;
			TenantFeatureMiddleware middleware = new TenantFeatureMiddleware((HttpContext _) =>
			{
				nextCalled = true;
				return Task.CompletedTask;
			}, NullLogger<TenantFeatureMiddleware>.Instance);
			await middleware.InvokeAsync(context);
			Assert.True(nextCalled);
		}
	}

	private static DefaultHttpContext NewContext(string path, string permission)
	{
		DefaultHttpContext defaultHttpContext = new DefaultHttpContext();
		defaultHttpContext.Request.Path = path;
		defaultHttpContext.Response.Body = new MemoryStream();
		defaultHttpContext.SetEndpoint(new Endpoint((HttpContext _) => Task.CompletedTask, new EndpointMetadataCollection(new ActionPermissionFilter(permission)), "demo"));
		return defaultHttpContext;
	}
}
