using ZR.Model;
using ZR.Model.System;
using ZR.Model.System.Dto;

namespace ZR.ServiceCore.Services
{
    public interface ISysUserService : IBaseService<SysUser>
    {
        public PagedInfo<SysUserDto> SelectUserList(SysUserQueryDto user, PagerInfo pager);

        /// <summary>
        /// 通过用户ID查询用户
        /// </summary>
        /// <param name="userId"></param>
        /// <returns></returns>
        public SysUserDto SelectUserById(long userId);

        /// <summary>
        /// 校验用户名称是否唯一
        /// </summary>
        /// <param name="userName"></param>
        /// <returns></returns>
        public string CheckUserNameUnique(string userName);

        /// <summary>
        /// 新增保存用户信息
        /// </summary>
        /// <param name="sysUser"></param>
        /// <returns></returns>
        public SysUser InsertUser(SysUser sysUser);

        /// <summary>
        /// 修改用户信息
        /// </summary>
        /// <param name="user"></param>
        /// <returns></returns>
        public int UpdateUser(SysUserDto user);

        public int ChangeUser(SysUser user);

        /// <summary>
        /// 个人中心修改本人资料：按 <see cref="SysUser.UserId"/> 更新昵称/邮箱/性别/备注白名单，
        /// 不改手机号、状态、部门、岗位、上级（否则改他人手机号后可走短信验证码登录接管账号）。
        /// </summary>
        /// <param name="user">UserId 必须由服务端取自当前登录用户</param>
        public int UpdateProfile(SysUser user);

        /// <summary>
        /// 
        /// </summary>
        /// <param name="phoneNum"></param>
        /// <returns></returns>
        List<long> CheckPhoneBind(string phoneNum);
        int ChangePhoneNum(long userid, string phoneNum);

        /// <summary>
        /// 重置密码
        /// </summary>
        /// <param name="userid"></param>
        /// <param name="password"></param>
        /// <param name="notifyContent">重置后通知用户的内容，为空则不发送通知</param>
        /// <returns></returns>
        public int ResetPwd(long userid, string password, string notifyContent = null);

        /// <summary>
        /// 是否为初始（默认）密码：开启 sys.account.initPasswordModify 且从未改过密码。
        /// </summary>
        /// <param name="pwdUpdateTime">用户最后密码更新时间，null 表示从未修改</param>
        /// <returns></returns>
        public bool IsInitPassword(DateTime? pwdUpdateTime);

        /// <summary>
        /// 密码是否已过期：按 sys.account.passwordExpireDay 判定，未配置或配置 &lt;=0 时永不过期。
        /// </summary>
        /// <param name="pwdUpdateTime">用户最后密码更新时间，null 视为已过期</param>
        /// <returns></returns>
        public bool IsPasswordExpired(DateTime? pwdUpdateTime);

        /// <summary>
        /// 检查新密码是否在历史记录中重复（用于等保密码历史），historyCount &lt;= 0 时始终返回 false。
        /// </summary>
        /// <param name="userId">用户 ID</param>
        /// <param name="credential">
        /// 新密码的凭据（MD5 形式，即 <c>PasswordHasher.Hash</c> 的入参）。
        /// 注意不能传 PBKDF2 哈希：历史表存的是对凭据做 PBKDF2 后的值，校验时需用凭据比对。
        /// </param>
        /// <returns>true 表示在历史记录中找到相同密码</returns>
        public bool CheckPasswordInHistory(long userId, string credential);

        /// <summary>
        /// 保存密码到历史记录，并自动清理超出的旧记录。
        /// historyCount &lt;= 0 时不写入。
        /// </summary>
        /// <param name="userId">用户 ID</param>
        /// <param name="passwordHash">密码的 PBKDF2 哈希</param>
        public void SavePasswordHistory(long userId, string passwordHash);

        public int ChangeUserStatus(SysUser user);

        /// <summary>
        /// 后台用户是否可用（未禁用且未删除）。供 JwtAuthMiddleware 在令牌验签后做状态复核，
        /// 弥补 JWT 无状态导致"禁用后存量令牌在有效期内仍可调用"的缺口。状态走 60 秒缓存。
        /// </summary>
        /// <param name="userId">用户ID</param>
        bool IsUserActive(long userId);

        /// <summary>
        /// 删除用户
        /// </summary>
        /// <param name="userid"></param>
        /// <returns></returns>
        public int DeleteUser(long userid);

        /// <summary>
        /// 修改用户头像
        /// </summary>
        /// <param name="user"></param>
        /// <returns></returns>
        public int UpdatePhoto(SysUser user);

        /// <summary>
        /// 注册
        /// </summary>
        /// <param name="dto"></param>
        /// <returns></returns>
        SysUser Register(RegisterDto dto);
        void CheckUserAllowed(SysUser user);
        void CheckUserDataScope(long userid, long loginUserId);

        /// <summary>
        /// 导入
        /// </summary>
        /// <param name="users"></param>
        /// <returns></returns>
        (string, object, object) ImportUsers(List<SysUser> users);

        SysUser Login(LoginBodyDto user);

        /// <summary>
        /// 将旧 MD5 密码升级为 PBKDF2 哈希
        /// </summary>
        void UpgradePasswordHash(long userId, string credential);

        void UpdateLoginInfo(string userIP, long userId);

        /// <summary>
        /// 保存双因子认证状态（绑定/更新密钥与恢复码）。
        /// 密钥须由调用方加密后传入，禁止明文落库。
        /// </summary>
        /// <param name="userId">用户ID</param>
        /// <param name="enabled">0未启用 1已启用</param>
        /// <param name="secret">加密后的 TOTP 密钥</param>
        /// <param name="boundAt">绑定时间</param>
        /// <param name="recoveryCodesJson">恢复码哈希 JSON 数组</param>
        int SaveTwoFactor(long userId, int enabled, string secret, DateTime? boundAt, string recoveryCodesJson);

        /// <summary>
        /// 清空双因子认证配置（用户解绑 / 管理员重置）。
        /// 密钥与恢复码一并清空，避免残留可解密的历史密钥。
        /// </summary>
        int ClearTwoFactor(long userId);
    }
}
