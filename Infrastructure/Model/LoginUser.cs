using System;
using System.Collections.Generic;
using System.Data;
using System.Linq;

namespace Infrastructure.Model
{
    public class LoginUser
    {
        /// <summary>
        /// 用户id
        /// </summary>
        public long UserId { get; set; }
        /// <summary>
        /// 单设备登录会话ID（每次登录重新生成，JWT 携带，用于多端互斥校验）
        /// </summary>
        public string SessionId { get; set; }
        /// <summary>
        /// 部门id
        /// </summary>
        public long DeptId { get; set; }
        /// <summary>
        /// 登录用户名
        /// </summary>
        public string UserName { get; set; }
        /// <summary>
        /// 用户昵称
        /// </summary>
        public string NickName { get; set; }
        /// <summary>
        /// 角色集合(eg：admin,common)
        /// </summary>
        public List<string> RoleKeys { get; set; } = [];
        /// <summary>
        /// 角色集合(数据权限过滤使用)
        /// </summary>
        public List<Roles> Roles { get; set; }
        /// <summary>
        /// Jwt过期时间
        /// </summary>
        public DateTime ExpireTime { get; set; }
        /// <summary>
        /// 会话首次签发时间（UTC）。续期时原样继承，用于计算绝对最长存活时间，
        /// 防止 token 通过无限续期永久有效。为空表示升级前签发的旧 token。
        /// </summary>
        public DateTime? FirstLoginTime { get; set; }
        /// <summary>
        /// 本会话是否已满足双因子要求（签发这一刻账号已启用 2FA，且本轮走完了第二步/命中可信设备）。
        ///
        /// 该结论文档在 JWT 的 UserData 声明里随 token 一起传递，续期时只延续、**不重新推算**：
        /// 若续期时按"当前账号是否启用 2FA"重算，启用 2FA 之前签发的旧会话就会被补上标记，
        /// 拿着它扫码即可绕过扫码登录的 2FA 闸门。旧 token 无此字段时反序列化为 false（fail-closed）。
        /// </summary>
        public bool TwoFactorOk { get; set; }
        /// <summary>
        /// 租户ID
        /// </summary>
        public string TenantId { get; set; }
        /// <summary>
        /// 用户所有权限
        /// 不走 JWT 序列化：权限多时 UserData 会把 token 撑到十几 KB，超过 Node/Kestrel 的请求头上限，
        /// 导致后续携带 Authorization 的请求全部 431。改为 JwtAuthMiddleware 从缓存/数据库回填。
        /// </summary>
        [Newtonsoft.Json.JsonIgnore]
        public List<string> Permissions { get; set; } = [];
        /// <summary>
        /// 登录时预计算：用户可访问的部门 ID 集合（DEPT_CHILD + CUSTOM 的并集）。
        /// 不走 JWT 序列化（部门多时 JSON 过大），改为 DataPermi 内部 ConcurrentDictionary 缓存。
        /// </summary>
        [Newtonsoft.Json.JsonIgnore]
        public List<long> DataScopeDeptIds { get; set; } = [];
        /// <summary>
        /// 登录时预计算：合并后的数据权限等级（取所有角色中最宽松的权限）
        /// </summary>
        public int ScopeType { get; set; }
        public LoginUser()
        {
        }

        public LoginUser(LoginUser info, List<Roles> roles)
        {
            UserId = info.UserId;
            UserName = info.UserName;
            DeptId = info.DeptId;
            Roles = roles;
            NickName = info.NickName;
            RoleKeys = roles.Select(f => f.RoleKey).ToList();
        }

        public bool HasPermission(string permission)
        {
            if (IsAdmin()) return true;
            return Permissions != null && Permissions.Contains(permission);
        }

        /// <summary>
        /// 是否管理员
        /// </summary>
        /// <returns></returns>
        public bool IsAdmin()
        {
            return RoleKeys.Contains(GlobalConstant.AdminRole) || UserId == 1;
        }
    }

    public class Roles
    {
        public long RoleId { get; set; }
        public string RoleKey { get; set; }
        public int DataScope { get; set; }
    }

    public enum DataPermiEnum
    {
        None = 0,
        /// <summary>
        /// 全部数据权限
        /// </summary>
        All = 1,
        /// <summary>
        /// 自定数据权限
        /// </summary>
        CUSTOM = 2,
        /// <summary>
        /// 部门数据权限
        /// </summary>
        DEPT = 3,
        /// <summary>
        /// 部门及以下数据权限
        /// </summary>
        DEPT_CHILD = 4,
        /// <summary>
        /// 仅本人数据权限
        /// </summary>
        SELF = 5
    }

    /// <summary>
    /// 合并后的用户数据权限等级（登录时预计算，取所有角色中最宽松的权限）
    /// </summary>
    public enum MergedScopeType
    {
        None = 0,    // 无角色或无数据权限（非 HTTP 场景回退到此值）
        Self = 1,    // 仅本人
        Dept = 2,    // 本部门
        DeptList = 3,// 指定部门列表（DEPT_CHILD ∪ CUSTOM 并集）
        All = 4      // 全部数据（管理员 或 DataScope=All）
    }
}
