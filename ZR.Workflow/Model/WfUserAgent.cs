namespace ZR.Workflow.Model
{
    /// <summary>
    /// 审批代理设置（请假/出差期间，待办自动委托给代理人代审）
    /// </summary>
    [SugarTable("wf_user_agent", "审批代理设置")]
    [SugarIndex("idx_wf_user_agent_user", nameof(UserId), OrderByType.Asc, nameof(Status), OrderByType.Asc)]
    public class WfUserAgent : SysBase
    {
        /// <summary>主键</summary>
        [SugarColumn(IsPrimaryKey = true, IsIdentity = true)]
        public long AgentId { get; set; }

        /// <summary>被代理人（原审批人）Id</summary>
        [SugarColumn(ExtendedAttribute = ProteryConstant.NOTNULL)]
        public long UserId { get; set; }

        /// <summary>被代理人登录名</summary>
        [SugarColumn(Length = 64, ExtendedAttribute = ProteryConstant.NOTNULL)]
        public string UserName { get; set; }

        /// <summary>代理人Id</summary>
        [SugarColumn(ExtendedAttribute = ProteryConstant.NOTNULL)]
        public long AgentUserId { get; set; }

        /// <summary>代理人昵称（快照，展示用）</summary>
        [SugarColumn(Length = 64, IsNullable = true)]
        public string AgentUserName { get; set; }

        /// <summary>代理生效开始时间</summary>
        public DateTime StartTime { get; set; }

        /// <summary>代理生效结束时间</summary>
        public DateTime EndTime { get; set; }

        /// <summary>限定流程编码；为空表示全部流程</summary>
        [SugarColumn(Length = 100, IsNullable = true)]
        public string FlowCode { get; set; }

        /// <summary>状态 1=启用 0=停用</summary>
        [SugarColumn(DefaultValue = "1")]
        public int Status { get; set; } = 1;

        /// <summary>备注</summary>
        [SugarColumn(Length = 200, IsNullable = true)]
        public new string Remark { get; set; }
    }
}
