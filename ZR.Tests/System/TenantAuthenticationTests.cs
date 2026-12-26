using System;
using System.Collections.Generic;
using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Text;
using Infrastructure;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.IdentityModel.Tokens;
using Newtonsoft.Json;
using Xunit;
using ZR.Admin.WebApi.Controllers.System;
using ZR.Model.Member;
using ZR.Model.System.Dto;
using ZR.ServiceCore.Member;
using ZR.ServiceCore.Model.Dto;
using ZR.ServiceCore.Security;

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
