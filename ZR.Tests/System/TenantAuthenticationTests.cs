using System;
using System.Collections.Generic;
using System.IdentityModel.Tokens.Jwt;
using System.Net;
using System.Security.Claims;
using System.Text;
using IP2Region.Net.Abstractions;
using Infrastructure;
using Infrastructure.Captcha;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.IdentityModel.Tokens;
using Moq;
using Newtonsoft.Json;
using Xunit;
using ZR.Admin.WebApi.Controllers.System;
using ZR.Infrastructure.IPTools;
using ZR.Model.Member;
using ZR.Model.System;
using ZR.Model.System.Dto;
using ZR.ServiceCore.Member;
using ZR.ServiceCore.Model.Dto;
using ZR.ServiceCore.Security;
using ZR.ServiceCore.Services;

namespace ZR.Tests;

[Collection("WfTests")]
public class TenantAuthenticationTests
{
	private sealed class TenantEnvironment : IDisposable
	{
		private readonly IConfiguration oldConfiguration = InternalApp.Configuration;

		private readonly IServiceProvider oldServiceProvider = InternalApp.ServiceProvider;

		private readonly string oldTenantId = TenantContext.CurrentTenantId;

		private readonly ServiceProvider services;

		public DefaultHttpContext Context { get; } = new DefaultHttpContext();

		public TenantEnvironment(bool enabled, string tenantId)
		{
			TenantContext.CurrentTenantId = null;
			InternalApp.Configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string>
			{
				["TenantSettings:UseTenant"] = enabled.ToString(),
				["MemberJwt:SecretKey"] = "test-member-jwt-secret-key-at-least-32-bytes-long"
			}).Build();
			if (tenantId != null)
			{
				Context.Request.Headers["tenantId"] = tenantId;
			}
			services = ((IServiceCollection)new ServiceCollection()).AddSingleton((IHttpContextAccessor)new HttpContextAccessor
			{
				HttpContext = Context
			}).BuildServiceProvider();
			InternalApp.ServiceProvider = services;
		}

		public void Dispose()
		{
			InternalApp.Configuration = oldConfiguration;
			InternalApp.ServiceProvider = oldServiceProvider;
			TenantContext.CurrentTenantId = oldTenantId;
			services.Dispose();
		}
	}

	private const string Secret = "test-member-jwt-secret-key-at-least-32-bytes-long";

	[Theory]
	[InlineData(new object[] { "tenant-a", "tenant-a", true })]
	[InlineData(new object[] { "tenant-a", "TENANT-A", true })]
	[InlineData(new object[] { "tenant-a", "tenant-b", false })]
	[InlineData(new object[] { "tenant-a", null, false })]
	[InlineData(new object[] { "tenant-a", "", false })]
	public void LoginTenantMustMatchRequestTenant(string requestTenant, string credentialTenant, bool allowed)
	{
		using (new TenantEnvironment(enabled: true, requestTenant))
		{
			if (allowed)
			{
				TenantAuthenticationGuard.EnsureMatchingTenant(credentialTenant);
				return;
			}
			Assert.Throws<CustomException>(() =>
			{
				TenantAuthenticationGuard.EnsureMatchingTenant(credentialTenant);
			});
		}
	}

	[Fact]
	public void SingleTenantLoginDoesNotRequireTenantId()
	{
		using (new TenantEnvironment(enabled: false, null))
		{
			TenantAuthenticationGuard.EnsureMatchingTenant(null);
		}
	}

	[Fact]
	public void AuthenticationEndpointsRejectMismatchedTenantBeforeCallingDependencies()
	{
		using (new TenantEnvironment(enabled: true, "tenant-b"))
		{
			SysLoginController controller = new SysLoginController(null, null, null, null, null, null, null, null, null, null, null, null, null);
			Assert.Throws<CustomException>(() => controller.Login(new LoginBodyDto
			{
				TenantId = "tenant-a"
			}));
			Assert.Throws<CustomException>(() => controller.PhoneLogin(new PhoneLoginDto
			{
				TenantId = "tenant-a"
			}));
			Assert.Throws<CustomException>(() => controller.CheckMobile(new PhoneLoginDto
			{
				TenantId = "tenant-a"
			}));
			Assert.Throws<CustomException>(() => controller.Register(new RegisterDto
			{
				TenantId = "tenant-a"
			}));
		}
	}

	[Fact]
	public void MemberTokenIsRejectedAcrossTenantsButAcceptedForItsOwnTenant()
	{
		using TenantEnvironment tenantEnvironment = new TenantEnvironment(enabled: true, "tenant-a");
		string text = MemberJwt.GenerateToken(new UmsMember
		{
			Id = 100000L,
			Phone = "123"
		});
		tenantEnvironment.Context.Request.Headers["mall-token"] = text;
		MemberToken member = MemberJwt.GetMember(tenantEnvironment.Context);
		Assert.NotNull(member);
		Assert.Equal(100000L, member.MemberId);
		Assert.Equal("tenant-a", member.TenantId);
		tenantEnvironment.Context.Request.Headers["tenantId"] = "tenant-b";
		Assert.Null(MemberJwt.GetMember(tenantEnvironment.Context));
	}

	[Fact]
	public void MemberTokenWithoutTenantIsRejectedInMultiTenantMode()
	{
		using TenantEnvironment tenantEnvironment = new TenantEnvironment(enabled: true, "tenant-a");
		tenantEnvironment.Context.Request.Headers["mall-token"] = CreateToken(new MemberToken
		{
			MemberId = 100000L
		});
		Assert.Null(MemberJwt.GetMember(tenantEnvironment.Context));
	}

	[Fact]
	public void LegacyMemberTokenWithoutTenantRemainsValidInSingleTenantMode()
	{
		using TenantEnvironment tenantEnvironment = new TenantEnvironment(enabled: false, null);
		tenantEnvironment.Context.Request.Headers["mall-token"] = CreateToken(new MemberToken
		{
			MemberId = 100000L
		});
		Assert.Equal(100000L, MemberJwt.GetMember(tenantEnvironment.Context).MemberId);
	}

	[Fact]
	public void ResolvedDomainTenantTakesPriorityOverHeaderForMemberToken()
	{
		using TenantEnvironment tenantEnvironment = new TenantEnvironment(enabled: true, "tenant-a");
		string text = MemberJwt.GenerateToken(new UmsMember
		{
			Id = 100000L
		});
		tenantEnvironment.Context.Request.Headers["mall-token"] = text;
		tenantEnvironment.Context.Items["TenantId"] = "tenant-b";
		Assert.Null(MemberJwt.GetMember(tenantEnvironment.Context));
	}

	[Fact]
	public void ResolveRequestTenant_MultiTenantUsesRequestTenant()
	{
		using (new TenantEnvironment(enabled: true, "tenant-a"))
		{
			Assert.Equal("tenant-a", TenantAuthenticationGuard.ResolveRequestTenant());
		}
	}

	[Fact]
	public void ResolveRequestTenant_SingleTenantIgnoresForgedHeader()
	{
		using (new TenantEnvironment(enabled: false, "evil-tenant"))
		{
			Assert.Equal("0", TenantAuthenticationGuard.ResolveRequestTenant());
		}
	}

	[Fact]
	public void Login_SingleTenantNormalizesRequestBodyTenantToSystemDb()
	{
		IpTool.Configure(Mock.Of<ISearcher>(s => s.Search(It.IsAny<string>()) == "0|0|0|0"));
		using TenantEnvironment env = new TenantEnvironment(enabled: false, "evil-tenant");
		env.Context.Connection.RemoteIpAddress = IPAddress.Loopback;

		LoginBodyDto captured = null;
		Mock<ISysLoginService> loginService = new Mock<ISysLoginService>();
		loginService
			.Setup(s => s.Login(It.IsAny<LoginBodyDto>(), It.IsAny<string>()))
			.Callback<LoginBodyDto, string>((body, _) => captured = body)
			.Returns(new LoginResultDto { Status = LoginResultStatus.Success, Token = "token" });

		Mock<ISysConfigService> configService = new Mock<ISysConfigService>();
		configService.Setup(c => c.GetSysConfigByKey("sys.account.captchaOnOff"))
			.Returns(new SysConfig { ConfigValue = "off" });

		SysLoginController controller = new SysLoginController(null, null, loginService.Object, null,
			configService.Object, null, null, new Mock<ICaptchaProvider>().Object,
			new Mock<ISysTenantService>().Object, null, null, new Mock<ISysLoginLockService>().Object, null);
		controller.ControllerContext = new ControllerContext { HttpContext = env.Context };

		controller.Login(new LoginBodyDto { Username = "admin", Password = "pwd", TenantId = "evil-tenant" });

		Assert.NotNull(captured);
		Assert.Equal("0", captured.TenantId);
	}

	[Fact]
	public void Register_SingleTenantNormalizesRequestBodyTenantToSystemDb()
	{
		using TenantEnvironment env = new TenantEnvironment(enabled: false, "evil-tenant");
		env.Context.Connection.RemoteIpAddress = IPAddress.Loopback;

		RegisterDto captured = null;
		Mock<ISysUserService> userService = new Mock<ISysUserService>();
		userService
			.Setup(s => s.Register(It.IsAny<RegisterDto>()))
			.Callback<RegisterDto>(dto => captured = dto)
			.Returns(new SysUser { UserId = 0 });

		Mock<ISysConfigService> configService = new Mock<ISysConfigService>();
		configService.Setup(c => c.GetSysConfigByKey("sys.account.register"))
			.Returns(new SysConfig { ConfigValue = "true" });
		configService.Setup(c => c.GetSysConfigByKey("sys.account.captchaOnOff"))
			.Returns(new SysConfig { ConfigValue = "off" });

		SysLoginController controller = new SysLoginController(null, userService.Object, null, null,
			configService.Object, null, null, new Mock<ICaptchaProvider>().Object,
			new Mock<ISysTenantService>().Object, null, null, null, null);
		controller.ControllerContext = new ControllerContext { HttpContext = env.Context };

		controller.Register(new RegisterDto { TenantId = "evil-tenant" });

		Assert.NotNull(captured);
		Assert.Equal("0", captured.TenantId);
	}

	[Fact]
	public void MemberTokenIssuedInSingleTenantCarriesSystemTenant()
	{
		using TenantEnvironment env = new TenantEnvironment(enabled: false, "evil-tenant");
		string token = MemberJwt.GenerateToken(new UmsMember { Id = 100000L, Phone = "13800000000" });

		JwtSecurityToken jwt = new JwtSecurityTokenHandler().ReadJwtToken(token);
		string data = jwt.Claims.First(c => c.Type == "MemberData").Value;
		MemberToken payload = JsonConvert.DeserializeObject<MemberToken>(data);
		Assert.Equal("0", payload.TenantId);
	}

	[Fact]
	public void MemberTokenIssuedInMultiTenantUsesRequestTenant()
	{
		using TenantEnvironment env = new TenantEnvironment(enabled: true, "tenant-a");
		string token = MemberJwt.GenerateToken(new UmsMember { Id = 100000L, Phone = "13800000000" });

		JwtSecurityToken jwt = new JwtSecurityTokenHandler().ReadJwtToken(token);
		string data = jwt.Claims.First(c => c.Type == "MemberData").Value;
		MemberToken payload = JsonConvert.DeserializeObject<MemberToken>(data);
		Assert.Equal("tenant-a", payload.TenantId);

		env.Context.Request.Headers["mall-token"] = token;
		Assert.NotNull(MemberJwt.GetMember(env.Context));

		env.Context.Request.Headers["tenantId"] = "tenant-b";
		Assert.Null(MemberJwt.GetMember(env.Context));
	}

	private static string CreateToken(MemberToken member)
	{
		SecurityTokenDescriptor securityTokenDescriptor = new SecurityTokenDescriptor();
		securityTokenDescriptor.Subject = new ClaimsIdentity(new Claim[1]
		{
			new Claim("MemberData", JsonConvert.SerializeObject(member))
		});
		securityTokenDescriptor.Issuer = "ZRAdmin.Member";
		securityTokenDescriptor.Audience = "ZRAdmin.Member.App";
		securityTokenDescriptor.Expires = DateTime.UtcNow.AddMinutes(5.0);
		securityTokenDescriptor.SigningCredentials = new SigningCredentials(new SymmetricSecurityKey(Encoding.UTF8.GetBytes("test-member-jwt-secret-key-at-least-32-bytes-long")), "http://www.w3.org/2001/04/xmldsig-more#hmac-sha256");
		SecurityTokenDescriptor tokenDescriptor = securityTokenDescriptor;
		JwtSecurityTokenHandler jwtSecurityTokenHandler = new JwtSecurityTokenHandler();
		return jwtSecurityTokenHandler.WriteToken(jwtSecurityTokenHandler.CreateToken(tokenDescriptor));
	}
}
