namespace ZR.Model.System.Dto
{
    /// <summary>
    /// 租户输入对象
    /// </summary>
    public class SysTenantDto
    {
        public long Id { get; set; }
        public string TenantId { get; set; }
        /// <summary>
        /// 域名绑定：子域名标签或完整自定义域名，用于按访问域名解析租户。
        /// </summary>
        public string Domain { get; set; }
        /// <summary>
        /// 企业Logo图片地址（相对路径或完整URL）。
        /// </summary>
        public string Logo { get; set; }
        public string TenantName { get; set; }
        public string CompanyName { get; set; }
        public string ContactName { get; set; }
        public string ContactPhone { get; set; }
        public int Status { get; set; }
        public DateTime? ExpireTime { get; set; }
        public string Remark { get; set; }
    }

    /// <summary>
    /// 租户查询对象
    /// </summary>
    public class SysTenantQueryDto : PagerInfo
    {
        public string TenantId { get; set; }
        public string TenantName { get; set; }
        /// <summary>
        /// 域名绑定（子域名标签或完整域名），用于按域名查询租户。
        /// </summary>
        public string Domain { get; set; }
        /// <summary>
        /// 企业Logo图片地址（用于按Logo查询租户，一般不作为筛选项）。
        /// </summary>
        public string Logo { get; set; }
        public int? Status { get; set; }
        public DateTime? BeginTime { get; set; }
        public DateTime? EndTime { get; set; }
    }

    /// <summary>
    /// 租户开通请求。
    /// </summary>
        public class TenantProvisionDto
    {
        public string TenantId { get; set; }
        /// <summary>
        /// 域名绑定（子域标签或完整自定义域名）。留空则默认等于 TenantId（即开即用）。
        /// </summary>
        public string Domain { get; set; }
        /// <summary>
        /// 企业Logo图片地址（相对路径或完整URL）。留空则不设置Logo。
        /// </summary>
        public string Logo { get; set; }
        public string TenantName { get; set; }
        public string CompanyName { get; set; }
        public string ContactName { get; set; }
        public string ContactPhone { get; set; }
        public DateTime? ExpireTime { get; set; }
        public string Remark { get; set; }
        public bool InitializeNow { get; set; } = true;
        /// <summary>
        /// 数据库不存在时是否自动创建。运维已预先建库时可设为 false，运行账号无需建库权限。
        /// </summary>
        public bool CreateDatabaseIfNotExists { get; set; } = true;
        public bool SeedFromMain { get; set; } = true;
        public bool EnableAfterInit { get; set; } = true;
        /// <summary>
        /// 试用期天数（1~365）。>0 时开通即分配 Pro 套餐并在试用期满后自动回落默认套餐，
        /// 不影响租户本身的有效期。
        /// </summary>
        public int? TrialDays { get; set; }
    }

    /// <summary>
    /// 租户公告群发请求。TenantIds 为空时发送给全部启用租户的管理员。
    /// </summary>
    public class TenantBroadcastDto
    {
        /// <summary>
        /// 目标租户标识列表。为空表示全部启用租户。
        /// </summary>
        public List<string> TenantIds { get; set; }

        /// <summary>
        /// 公告内容。
        /// </summary>
        public string Content { get; set; }
    }

    /// <summary>
    /// 租户初始化请求。
    /// </summary>
    public class TenantInitializeDto
    {
        public string TenantId { get; set; }
        public bool CreateDatabaseIfNotExists { get; set; } = true;
        public bool SeedFromMain { get; set; } = true;
        public bool EnsureMainTenantRecord { get; set; } = false;
    }

    /// <summary>
    /// 租户数据库配置预检结果，不包含连接串等敏感信息。
    /// </summary>
    public class TenantDbConfigCheckDto
    {
        public string TenantId { get; set; }
        public string ConfigId { get; set; }
        public int? DbType { get; set; }
        public bool Configured { get; set; }
        public bool Ready { get; set; }
        public List<string> Issues { get; set; } = new();
    }

    /// <summary>
    /// 租户续费请求。
    /// </summary>
    public class TenantRenewDto
    {
        public string TenantId { get; set; }
        public int? ExtendDays { get; set; }
        public DateTime? NewExpireTime { get; set; }
        /// <summary>
        /// 本次续费金额（选填，用于计费流水记账）。
        /// </summary>
        public decimal? Amount { get; set; }
        public string Remark { get; set; }
    }

    /// <summary>
    /// 租户删除请求。
    /// </summary>
    public class TenantDecommissionDto
    {
        public string TenantId { get; set; }
        public bool DeleteRecord { get; set; } = false;
        public string Remark { get; set; }
    }

    /// <summary>
    /// 生命周期步骤。
    /// </summary>
    public class TenantLifecycleStep
    {
        public string Step { get; set; }
        public bool Success { get; set; }
        public string Message { get; set; }
        public DateTime Time { get; set; } = DateTime.Now;
    }

    /// <summary>
    /// 生命周期执行结果。
    /// </summary>
    public class TenantLifecycleResult
    {
        public string TenantId { get; set; }
        public string Action { get; set; }
        public bool Success { get; set; }
        public string Message { get; set; }
        public List<TenantLifecycleStep> Steps { get; set; } = new();
    }
    
    /// <summary>
    /// 套餐定义输出。
    /// </summary>
    public class TenantPlanDto
    {
        public long Id { get; set; }
        public string PlanCode { get; set; }
        public string PlanName { get; set; }
        public int MaxUsers { get; set; }
        public int Status { get; set; }
        public int IsDefault { get; set; }
        public int Sort { get; set; }
        /// <summary>
        /// 套餐关联菜单数量
        /// </summary>
        public int MenuCount { get; set; }
    }

    /// <summary>
    /// 租户套餐分配请求。
    /// </summary>
    public class TenantPlanAssignDto
    {
        public string TenantId { get; set; }
        public string PlanCode { get; set; }
        public DateTime? StartTime { get; set; }
        public DateTime? EndTime { get; set; }
        public int? MaxUsersOverride { get; set; }
        /// <summary>
        /// 本次计费金额（选填，用于计费流水记账）。
        /// </summary>
        public decimal? Amount { get; set; }
        public string Remark { get; set; }
    }

    /// <summary>
    /// 租户当前套餐。
    /// </summary>
    public class TenantCurrentPlanDto
    {
        public string TenantId { get; set; }
        public string PlanCode { get; set; }
        public string PlanName { get; set; }
        public int MaxUsers { get; set; }
        public int CurrentUsers { get; set; }
        public DateTime? StartTime { get; set; }
        public DateTime? EndTime { get; set; }
        public bool IsExpired { get; set; }
    }

    /// <summary>
    /// 租户套餐用量面板。
    /// </summary>
    public class TenantUsageDashboardDto
    {
        public string TenantId { get; set; }
        public string TenantName { get; set; }
        public string CompanyName { get; set; }
        public string ContactName { get; set; }
        public string ContactPhone { get; set; }
        public int TenantStatus { get; set; }
        public string Domain { get; set; }
        public string Logo { get; set; }
        public DateTime? ExpireTime { get; set; }
        public int? DaysToExpire { get; set; }
        public bool ExpireSoon { get; set; }
        public bool IsExpired { get; set; }

        public string PlanCode { get; set; }
        public string PlanName { get; set; }
        public int MaxUsers { get; set; }
        public int CurrentUsers { get; set; }
        public decimal UserUsageRate { get; set; }
    }

    /// <summary>
    /// 登录页租户选择列表项。
    /// </summary>
    public class TenantLoginInfoDto
    {
        public string TenantId { get; set; }
        public string TenantName { get; set; }
        /// <summary>
        /// 子域名标签或完整域名，登录页可用于按子域匹配当前租户。
        /// </summary>
        public string Domain { get; set; }
        /// <summary>
        /// 企业Logo图片地址（登录页品牌展示）。
        /// </summary>
        public string Logo { get; set; }
    }

    /// <summary>
    /// 租户到期提醒。
    /// </summary>
    public class TenantExpireReminderDto
    {
        public string TenantId { get; set; }
        public string TenantName { get; set; }
        public DateTime? ExpireTime { get; set; }
        public int? DaysToExpire { get; set; }
        public bool IsExpired { get; set; }
        public int TenantStatus { get; set; }

        public string PlanCode { get; set; }
        public string PlanName { get; set; }
        public int MaxUsers { get; set; }
        public int CurrentUsers { get; set; }
        public decimal UserUsageRate { get; set; }
    }
}
