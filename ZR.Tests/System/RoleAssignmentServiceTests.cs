using System;
using System.Collections.Generic;
using System.Linq;
using System.Linq.Expressions;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Reflection;
using System.Text.Json;
using System.Threading.Tasks;
using Infrastructure;
using Infrastructure.Extensions;
using Infrastructure.Model;
using IP2Region.Net.Abstractions;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Moq;
using SqlSugar;
using SqlSugar.IOC;
using Xunit;
using ZR.Admin.WebApi.Controllers.System;
using ZR.Model.System;
using ZR.Model.System.Dto;
using ZR.Model.System.Enums;
using ZR.Infrastructure.IPTools;
using ZR.ServiceCore.Middleware;
using ZR.ServiceCore.Security;
using ZR.ServiceCore.Services;

namespace ZR.Tests
{
    [CollectionDefinition("RoleAssignmentService", DisableParallelization = true)]
    public class RoleAssignmentServiceCollection { }

    [Collection("RoleAssignmentService")]
    public class RoleAssignmentServiceTests : IDisposable
    {
        private readonly IConfiguration previousConfiguration = InternalApp.Configuration;
        private readonly IServiceProvider previousProvider = InternalApp.ServiceProvider;
        private readonly HttpContext previousHttpContext = new HttpContextAccessor().HttpContext;
        private readonly SqlSugarScope previousScope = DbScoped.SugarScope;
        private readonly SqlSugarScope scope;
        private readonly ServiceProvider provider;
        private readonly Mock<ISqlSugarClient> db = new(MockBehavior.Strict);
        private readonly Mock<ISysRoleService> roles = new(MockBehavior.Strict);
        private readonly List<SysRole> availableRoles =
        [
            new SysRole { RoleId = 1, RoleKey = GlobalConstant.AdminRole },
            new SysRole { RoleId = 2, RoleKey = "manager" },
            new SysRole { RoleId = 3, RoleKey = "finance" },
            new SysRole { RoleId = 4, RoleKey = "deleted", DelFlag = DelFlagEnum.Deleted }
        ];
        private readonly LoginUser currentUser = new()
        {
            UserId = 42,
            Roles = [new Roles { RoleId = 2, RoleKey = "manager" }],
            Permissions = ["system:user:add", "system:user:edit"]
        };
        private readonly SysUserRoleService userRoles;
        private readonly SysUserService users;

        public RoleAssignmentServiceTests()
        {
            InternalApp.Configuration = new ConfigurationBuilder().Build();
            scope = new SqlSugarScope(new ConnectionConfig
            {
                ConfigId = "0", DbType = DbType.SqlServer,
                ConnectionString = "Server=unused;Database=unused;", IsAutoCloseConnection = true
            });
            DbScoped.SugarScope = scope;
            var http = new DefaultHttpContext();
            http.Items[HttpContextExtension.CurrentUserCacheKey] = currentUser;
            provider = new ServiceCollection()
                .AddSingleton<IHttpContextAccessor>(new HttpContextAccessor { HttpContext = http })
                .BuildServiceProvider();
            InternalApp.ServiceProvider = provider;

            var roleQuery = new Mock<ISugarQueryable<SysRole>>(MockBehavior.Strict);
            List<SysRole> filteredRoles = null;
            roleQuery.Setup(q => q.Where(It.IsAny<Expression<Func<SysRole, bool>>>()))
                .Callback<Expression<Func<SysRole, bool>>>(predicate => filteredRoles = availableRoles.Where(predicate.Compile()).ToList())
                .Returns(roleQuery.Object);
            roleQuery.Setup(q => q.ToList()).Returns(() => filteredRoles);
            db.Setup(d => d.Queryable<SysRole>()).Returns(roleQuery.Object);

            var userQuery = new Mock<ISugarQueryable<SysUser>>(MockBehavior.Strict);
            var availableUsers = new List<SysUser> { new() { UserId = 42 }, new() { UserId = 43 } };
            List<SysUser> filteredUsers = null;
            userQuery.Setup(q => q.Where(It.IsAny<Expression<Func<SysUser, bool>>>()))
                .Callback<Expression<Func<SysUser, bool>>>(predicate => filteredUsers = (filteredUsers ?? availableUsers).Where(predicate.Compile()).ToList())
                .Returns(userQuery.Object);
            userQuery.Setup(q => q.Count()).Returns(() => filteredUsers?.Count ?? 0);
            userQuery.Setup(q => q.Any()).Returns(true);
            db.Setup(d => d.Queryable<SysUser>()).Returns(userQuery.Object);

            userRoles = new SysUserRoleService { Context = db.Object };
            users = new SysUserService(roles.Object, userRoles, Mock.Of<ISysUserPostService>(),
                Mock.Of<ISysUserMsgService>(), Mock.Of<ISysConfigService>(), Mock.Of<ISysDeptService>(),
                Mock.Of<IPasswordPolicyService>()) { Context = db.Object };
        }

        [Theory]
        [InlineData(1)]
        [InlineData(3)]
        [InlineData(4)]
        [InlineData(999)]
        public void 新增用户_不能授予管理员未持有或不存在的角色(long roleId)
        {
            var error = Assert.Throws<CustomException>(() => users.InsertUser(new SysUser { RoleIds = [roleId] }));
            Assert.Contains(roleId == 4 || roleId == 999 ? "角色不存在或已删除" : "只能分配自己拥有的非管理员角色", error.Message);
            db.Verify(d => d.Queryable<SysRole>(), Times.Once);
        }

        [Theory]
        [InlineData(1)]
        [InlineData(3)]
        public void 编辑本人_不能新增管理员或未持有角色(long roleId)
        {
            roles.Setup(r => r.SelectUserRoles(42)).Returns([2]);
            var error = Assert.Throws<CustomException>(() => users.UpdateUser(new SysUserDto
            {
                UserId = 42, RoleIds = [2, roleId]
            }));
            Assert.Contains("只能分配自己拥有的非管理员角色", error.Message);
            roles.Verify(r => r.SelectUserRoles(42), Times.Once);
            db.Verify(d => d.Queryable<SysRole>(), Times.Once);
        }

        [Theory]
        [InlineData(1)]
        [InlineData(3)]
        public void 批量角色分配_不能授予管理员或未持有角色(long roleId)
        {
            var error = Assert.Throws<CustomException>(() => userRoles.InsertRoleUser(new RoleUsersCreateDto
            {
                RoleId = roleId, UserIds = [42]
            }));
            Assert.Contains("只能分配自己拥有的非管理员角色", error.Message);
            db.Verify(d => d.Queryable<SysRole>(), Times.Once);
        }

        [Fact]
        public void 编辑其他用户_不能新增管理员角色()
        {
            roles.Setup(r => r.SelectUserRoles(43)).Returns([2]);
            var error = Assert.Throws<CustomException>(() => users.UpdateUser(new SysUserDto
            {
                UserId = 43, RoleIds = [2, 1]
            }));
            Assert.Contains("只能分配自己拥有的非管理员角色", error.Message);
        }

        [Fact]
        public void 批量角色分配_包含范围外用户时整体拒绝()
        {
            var error = Assert.Throws<CustomException>(() => userRoles.InsertRoleUser(new RoleUsersCreateDto
            {
                RoleId = 2, UserIds = [42, 43]
            }));
            Assert.Contains("用户", error.Message);
            db.Verify(d => d.Queryable<SysUser>(), Times.Once);
        }

        [Fact]
        public void 角色校验_允许普通用户授予自己持有的普通角色()
        {
            userRoles.CheckRoleAssignment([2]);
            db.Verify(d => d.Queryable<SysRole>(), Times.Once);
        }

        [Fact]
        public void 角色校验_管理员允许授予管理员角色()
        {
            currentUser.RoleKeys = [GlobalConstant.AdminRole];
            userRoles.CheckRoleAssignment([1]);
            db.Verify(d => d.Queryable<SysRole>(), Times.Once);
        }

        [Theory]
        [InlineData("add", 1)]
        [InlineData("add", 3)]
        [InlineData("edit", 1)]
        [InlineData("edit", 3)]
        [InlineData("batch", 1)]
        [InlineData("batch", 3)]
        public async Task Http请求_已授权操作员不能授予越权角色(string operation, long roleId)
        {
            var permission = operation == "add" ? "system:user:add" :
                operation == "edit" ? "system:user:edit" : "system:roleusers:add";
            var cacheKey = GlobalConstant.UserPermKEY + currentUser.UserId;
            var previousPermissions = CacheService.GetUserPerms(cacheKey);
            CacheService.SetUserPerms(cacheKey, new List<string> { permission });
            roles.Setup(r => r.SelectUserRoles(42)).Returns([2]);
            var builder = WebApplication.CreateSlimBuilder();
            builder.WebHost.UseUrls("http://127.0.0.1:0");
            builder.Services.AddHttpContextAccessor();
            builder.Services.AddControllers().AddApplicationPart(typeof(SysUserController).Assembly);
            builder.Services.AddSingleton<ISysUserService>(users);
            builder.Services.AddSingleton<ISysUserRoleService>(userRoles);
            builder.Services.AddSingleton(roles.Object);
            builder.Services.AddSingleton(Mock.Of<ISysPostService>());
            builder.Services.AddSingleton(Mock.Of<ISysUserPostService>());
            builder.Services.AddSingleton(Mock.Of<ISysTenantService>());
            builder.Services.AddSingleton(Mock.Of<ISysTwoFactorService>());
            builder.Services.AddSingleton(Mock.Of<IPasswordPolicyService>());
            builder.Services.AddSingleton(Mock.Of<ISysLoginLockService>());
            await using var app = builder.Build();
            app.UseMiddleware<GlobalExceptionMiddleware>();
            app.Use(async (context, next) =>
            {
                context.Items[HttpContextExtension.CurrentUserCacheKey] = currentUser;
                await next(context);
            });
            app.MapControllers();
            var searcherField = typeof(IpTool).GetField("_searcher", BindingFlags.NonPublic | BindingFlags.Static);
            var previousSearcher = searcherField.GetValue(null);
            var searcher = new Mock<ISearcher>();
            searcher.Setup(s => s.Search(It.IsAny<string>())).Returns("local|local|local|local");
            try
            {
                IpTool.Configure(searcher.Object);
                InternalApp.ServiceProvider = app.Services;
                await app.StartAsync();
                var address = app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>().Addresses.Single();
                using var client = new HttpClient { BaseAddress = new Uri(address) };
                async Task<HttpResponseMessage> Send() => operation switch
                {
                    "add" => await client.PostAsJsonAsync("/system/user/add", new { userName = "newuser", password = "Test-password-123!", roleIds = new[] { roleId } }),
                    "edit" => await client.PutAsJsonAsync("/system/user/edit", new { userId = 42, roleIds = new[] { 2L, roleId } }),
                    _ => await client.PostAsJsonAsync("/system/userRole/create", new { roleId, userIds = new[] { 42L } })
                };
                CacheService.SetUserPerms(cacheKey, new List<string>());
                using var forbidden = await Send();
                Assert.Equal(HttpStatusCode.Forbidden, forbidden.StatusCode);
                db.Verify(d => d.Queryable<SysRole>(), Times.Never);

                CacheService.SetUserPerms(cacheKey, new List<string> { permission });
                using var response = await Send();
                var body = await response.Content.ReadAsStringAsync();
                Assert.True(response.StatusCode == HttpStatusCode.OK, $"HTTP {response.StatusCode}: {body}");
                using var json = JsonDocument.Parse(body);
                Assert.NotEqual((int)ResultCode.SUCCESS, json.RootElement.GetProperty("code").GetInt32());
                Assert.Equal("只能分配自己拥有的非管理员角色", json.RootElement.GetProperty("msg").GetString());
                db.Verify(d => d.Queryable<SysRole>(), Times.Once);
            }
            finally
            {
                if (previousPermissions == null) CacheService.RemoveUserPerms(cacheKey);
                else CacheService.SetUserPerms(cacheKey, previousPermissions);
                searcherField.SetValue(null, previousSearcher);
                InternalApp.ServiceProvider = provider;
            }
        }

        public void Dispose()
        {
            InternalApp.Configuration = previousConfiguration;
            InternalApp.ServiceProvider = previousProvider;
            DbScoped.SugarScope = previousScope;
            new HttpContextAccessor().HttpContext = previousHttpContext;
            provider.Dispose();
            scope.Dispose();
        }
    }
}
