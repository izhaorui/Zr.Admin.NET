using System.Collections.Generic;
using Infrastructure;
using Infrastructure.Model;
using Xunit;
using ZR.Model.System;
using ZR.ServiceCore.Services;

namespace ZR.Tests
{
    public class RoleAssignmentAuthorizationTests
    {
        [Fact]
        public void 普通用户只能授予自己拥有的非管理员角色()
        {
            var user = new LoginUser
            {
                UserId = 42,
                Roles = [new Roles { RoleId = 2, RoleKey = "manager" }]
            };
            var ownRole = new SysRole { RoleId = 2, RoleKey = "manager" };
            var otherRole = new SysRole { RoleId = 3, RoleKey = "finance" };
            var adminRole = new SysRole { RoleId = 4, RoleKey = GlobalConstant.AdminRole };

            Assert.True(SysUserRoleService.CanAssignRoles(user, [ownRole]));
            Assert.False(SysUserRoleService.CanAssignRoles(user, [otherRole]));
            Assert.False(SysUserRoleService.CanAssignRoles(user, [ownRole, otherRole]));
            user.Roles.Add(new Roles { RoleId = 4, RoleKey = GlobalConstant.AdminRole });
            Assert.False(SysUserRoleService.CanAssignRoles(user, [adminRole]));
        }

        [Fact]
        public void 管理员可以授予任意角色()
        {
            var roles = new List<SysRole>
            {
                new() { RoleId = 2, RoleKey = "manager" },
                new() { RoleId = 4, RoleKey = GlobalConstant.AdminRole }
            };
            var administrator = new LoginUser { UserId = 42, RoleKeys = [GlobalConstant.AdminRole] };
            var builtIn = new LoginUser { UserId = 1 };

            Assert.True(SysUserRoleService.CanAssignRoles(administrator, roles));
            Assert.True(SysUserRoleService.CanAssignRoles(builtIn, roles));
        }

        [Fact]
        public void 缺少身份或角色时不能获得角色授权()
        {
            var role = new SysRole { RoleId = 2, RoleKey = "manager" };
            Assert.False(SysUserRoleService.CanAssignRoles(null, [role]));
            Assert.False(SysUserRoleService.CanAssignRoles(new LoginUser { UserId = 0 }, [role]));
            Assert.False(SysUserRoleService.CanAssignRoles(new LoginUser { UserId = 42 }, [role]));
            Assert.False(SysUserRoleService.CanAssignRoles(new LoginUser { UserId = 42 }, null));
        }

        [Fact]
        public void 批量用户范围校验拒绝混合越权与内置管理员()
        {
            var ids = SysUserRoleService.ValidateTargetUserIds(42, [42, 43, 42]);
            Assert.Equal(new long[] { 42, 43 }, ids);
            SysUserRoleService.ValidateTargetUserScope(42, ids, 2);
            Assert.Throws<CustomException>(() => SysUserRoleService.ValidateTargetUserScope(42, ids, 1));
            Assert.Throws<CustomException>(() => SysUserRoleService.ValidateTargetUserIds(42, [42, 1]));
            Assert.Throws<CustomException>(() => SysUserRoleService.ValidateTargetUserIds(0, [42]));
            Assert.Throws<CustomException>(() => SysUserRoleService.ValidateTargetUserIds(42, []));
            Assert.Throws<CustomException>(() => SysUserRoleService.ValidateTargetUserIds(42, [0]));
        }
    }
}
