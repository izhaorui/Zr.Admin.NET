namespace ZR.Model.System
{
    /// <summary>
    /// 密码历史记录，用于防止用户重复使用近期密码（等保 2.0 身份鉴别要求）。
    /// 通过 sys.account.pwd.historyCount 控制记录条数，0 表示不启用。
    /// </summary>
    [SugarTable("sys_user_password_history", "密码历史记录")]
    // 历史查询与清理均按 UserId 过滤、CreateTime 倒序取前 N 条
    [SugarIndex("idx_pwd_history_user", nameof(UserId), OrderByType.Asc)]
    [SugarIndex("idx_pwd_history_user", nameof(CreateTime), OrderByType.Desc)]
    [Tenant("0")]
    public class SysUserPasswordHistory
    {
        /// <summary>自增主键</summary>
        [SugarColumn(IsIdentity = true, IsPrimaryKey = true)]
        public long Id { get; set; }

        /// <summary>用户 ID</summary>
        public long UserId { get; set; }

        /// <summary>密码哈希（PBKDF2-SHA256 格式，与 sys_user.Password 同源）</summary>
        [SugarColumn(Length = 200)]
        public string PasswordHash { get; set; }

        /// <summary>创建时间</summary>
        public DateTime CreateTime { get; set; } = DateTime.Now;
    }
}