using Infrastructure;
using Infrastructure.Attribute;
using Infrastructure.Model;
using ZR.Model;
using ZR.Model.System;
using ZR.Model.System.Dto;
using ZR.Model.System.Enums;
using ZR.Repository;

namespace ZR.ServiceCore.Services
{
    /// <summary>
    /// 用户角色
    /// </summary>
    [AppService(ServiceType = typeof(ISysUserRoleService), ServiceLifetime = LifeTime.Transient)]
    public class SysUserRoleService : BaseService<SysUserRole>, ISysUserRoleService
    {
        private static readonly NLog.Logger logger = NLog.LogManager.GetCurrentClassLogger();

        /// <summary>
        /// 通过角色ID查询角色使用数量
        /// </summary>
        /// <param name="roleId"></param>
        /// <returns></returns>
        public int CountUserRoleByRoleId(long roleId)
        {
            return Count(it => it.RoleId == roleId);
        }

        /// <summary>
        /// 删除用户角色
        /// </summary>
        /// <param name="userId"></param>
        /// <returns></returns>
        public int DeleteUserRoleByUserId(int userId)
        {
            return Delete(it => it.UserId == userId) ? 1 : 0;
        }

        /// <summary>
        /// 批量删除角色对应用户
        /// </summary>
        /// <param name="roleId"></param>
        /// <param name="userIds"></param>
        /// <returns></returns>
        public int DeleteRoleUserByUserIds(long roleId, List<long> userIds)
        {
            CheckRoleAssignment(new long[] { roleId });
            CheckTargetUsers(userIds);
            return Delete(it => it.RoleId == roleId && userIds.Contains(it.UserId)) ? 1 : 0;
        }

        /// <summary>
        /// 添加用户角色
        /// </summary>
        /// <param name="sysUserRoles"></param>
        /// <returns></returns>
        public int AddUserRole(List<SysUserRole> sysUserRoles)
        {
            if (sysUserRoles == null || sysUserRoles.Any(role => role == null))
            {
                throw new CustomException("用户角色列表无效");
            }
            CheckRoleAssignment(sysUserRoles.Select(role => role.RoleId).ToArray());
            return Insert(sysUserRoles);
        }

        /// <summary>
        /// 校验当前操作者是否允许分配指定角色。
        /// </summary>
        public void CheckRoleAssignment(long[] roleIds)
        {
            if (roleIds == null)
            {
                throw new CustomException("角色列表不能为空");
            }
            if (roleIds.Length == 0)
            {
                return;
            }

            LoginUser currentUser = App.HttpContext?.GetCurrentUser();
            if (currentUser == null || currentUser.UserId <= 0)
            {
                throw new CustomException("无法确认当前用户，不能分配角色");
            }

            long[] requestedIds = roleIds.Distinct().ToArray();
            List<SysRole> roles = Context.Queryable<SysRole>()
                .Where(role => requestedIds.Contains(role.RoleId) && role.DelFlag == DelFlagEnum.Normal)
                .ToList();
            if (roles.Count != requestedIds.Length)
            {
                throw new CustomException("角色不存在或已删除");
            }
            if (!CanAssignRoles(currentUser, roles))
            {
                logger.Warn($"拒绝越权分配角色：UserId={currentUser.UserId}，RoleIds={string.Join(",", requestedIds.Take(20))}，Count={requestedIds.Length}");
                throw new CustomException("只能分配自己拥有的非管理员角色");
            }
        }

        internal static bool CanAssignRoles(LoginUser currentUser, List<SysRole> roles)
        {
            if (currentUser == null || currentUser.UserId <= 0 || roles == null)
            {
                return false;
            }
            if (currentUser.UserId == 1 || currentUser.RoleKeys?.Contains(GlobalConstant.AdminRole) == true)
            {
                return true;
            }

            HashSet<long> ownedRoleIds = currentUser.Roles?.Select(role => role.RoleId).ToHashSet() ?? new HashSet<long>();
            return roles.All(role => role.RoleKey != GlobalConstant.AdminRole && ownedRoleIds.Contains(role.RoleId));
        }

        private void CheckTargetUsers(List<long> userIds)
        {
            long currentUserId = DataScopeExtensions.GetCurrentUserId();
            long[] distinctUserIds = ValidateTargetUserIds(currentUserId, userIds);
            int visibleCount = Context.Queryable<SysUser>().ApplyScope()
                .Where(user => distinctUserIds.Contains(user.UserId) && user.DelFlag == DelFlagEnum.Normal)
                .Count();
            ValidateTargetUserScope(currentUserId, distinctUserIds, visibleCount);
        }

        internal static long[] ValidateTargetUserIds(long currentUserId, List<long> userIds)
        {
            if (currentUserId <= 0 || userIds == null || userIds.Count == 0 || userIds.Any(id => id <= 0))
            {
                throw new CustomException("用户列表无效或无法确认当前用户");
            }
            if (userIds.Contains(1))
            {
                throw new CustomException("不允许操作超级管理员用户");
            }
            return userIds.Distinct().ToArray();
        }

        internal static void ValidateTargetUserScope(long currentUserId, long[] userIds, int visibleCount)
        {
            if (visibleCount != userIds.Length)
            {
                logger.Warn($"拒绝越权修改用户角色：UserId={currentUserId}，TargetUserIds={string.Join(",", userIds.Take(20))}，Count={userIds.Length}");
                throw new CustomException("目标用户不存在或不在可管理的数据范围内");
            }
        }

        /// <summary>
        /// 获取用户数据根据角色id
        /// </summary>
        /// <param name="roleId"></param>
        /// <returns></returns>
        public List<SysUser> GetSysUsersByRoleId(long roleId)
        {
            return Context.Queryable<SysUserRole, SysUser>((t1, u) => new JoinQueryInfos(
                   JoinType.Left, t1.UserId == u.UserId))
                .WithCache(60 * 10)
                .Where((t1, u) => t1.RoleId == roleId && u.DelFlag == DelFlagEnum.Normal)
                .Select((t1, u) => u)
                .ToList();
        }

        /// <summary>
        /// 获取用户数据根据角色id
        /// </summary>
        /// <param name="roleUserQueryDto"></param>
        /// <returns></returns>
        public PagedInfo<SysUser> GetSysUsersByRoleId(RoleUserQueryDto roleUserQueryDto)
        {
            var query = Context.Queryable<SysUserRole, SysUser>((t1, u) => new JoinQueryInfos(
                JoinType.Left, t1.UserId == u.UserId))
                .Where((t1, u) => t1.RoleId == roleUserQueryDto.RoleId && u.DelFlag == DelFlagEnum.Normal);
            if (!string.IsNullOrEmpty(roleUserQueryDto.UserName))
            {
                query = query.Where((t1, u) => u.UserName.Contains(roleUserQueryDto.UserName));
            }
            return query.Select((t1, u) => u).ToPage(roleUserQueryDto);
        }

        /// <summary>
        /// 获取尚未指派的用户数据根据角色id
        /// </summary>
        /// <param name="roleUserQueryDto"></param>
        /// <returns></returns>
        public PagedInfo<SysUser> GetExcludedSysUsersByRoleId(RoleUserQueryDto roleUserQueryDto)
        {
            var query = Context.Queryable<SysUser>().ApplyScope()
                .Where(it => it.DelFlag == DelFlagEnum.Normal)
                .Where(it => SqlFunc.Subqueryable<SysUserRole>().Where(s => s.UserId == it.UserId && s.RoleId == roleUserQueryDto.RoleId).NotAny())
                .WhereIF(roleUserQueryDto.UserName.IsNotEmpty(), it => it.UserName.Contains(roleUserQueryDto.UserName));

            return query.ToPage(roleUserQueryDto);
        }

        /// <summary>
        /// 新增用户角色信息
        /// </summary>
        /// <param name="roleIds"></param>
        /// <param name="userId"></param>
        /// <returns></returns>
        public int InsertUserRole(long[] roleIds, long userId)
        {
            List<SysUserRole> userRoles = [];
            foreach (var item in roleIds)
            {
                userRoles.Add(new SysUserRole() { RoleId = item, UserId = userId });
            }

            return userRoles.Count > 0 ? AddUserRole(userRoles) : 0;
        }

        /// <summary>
        /// 新增加角色用户
        /// </summary>
        /// <param name="roleUsersCreateDto"></param>
        /// <returns></returns>
        public int InsertRoleUser(RoleUsersCreateDto roleUsersCreateDto)
        {
            if (roleUsersCreateDto == null)
            {
                throw new CustomException("角色用户参数不能为空");
            }
            CheckRoleAssignment(new long[] { roleUsersCreateDto.RoleId });
            CheckTargetUsers(roleUsersCreateDto.UserIds);
            List<SysUserRole> userRoles = new();
            foreach (var item in roleUsersCreateDto.UserIds)
            {
                userRoles.Add(new SysUserRole() { RoleId = roleUsersCreateDto.RoleId, UserId = item });
            }

            return userRoles.Count > 0 ? AddUserRole(userRoles) : 0;
        }
    }
}
