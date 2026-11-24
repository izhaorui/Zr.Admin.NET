namespace ZR.Workflow.Model.Dto
{
    /// <summary>审批代理设置输入</summary>
    public class WfUserAgentInput
    {
        /// <summary>主键（新增时为空）</summary>
        public long? AgentId { get; set; }

        /// <summary>代理人Id</summary>
        [Required(ErrorMessage = "请选择代理人")]
        public long AgentUserId { get; set; }

        /// <summary>代理开始时间</summary>
        [Required(ErrorMessage = "请选择开始时间")]
        public DateTime StartTime { get; set; }

        /// <summary>代理结束时间</summary>
        [Required(ErrorMessage = "请选择结束时间")]
        public DateTime EndTime { get; set; }

        /// <summary>限定流程编码；为空表示全部流程</summary>
        public string FlowCode { get; set; }

        /// <summary>状态 1=启用 0=停用</summary>
        public int Status { get; set; } = 1;

        /// <summary>备注</summary>
        public string Remark { get; set; }
    }

    /// <summary>审批代理设置输出</summary>
    public class WfUserAgentDto
    {
        public long AgentId { get; set; }
        public long UserId { get; set; }
        public string UserName { get; set; }
        public long AgentUserId { get; set; }
        public string AgentUserName { get; set; }
        public DateTime StartTime { get; set; }
        public DateTime EndTime { get; set; }
        public string FlowCode { get; set; }
        public int Status { get; set; }
        public string Remark { get; set; }
        /// <summary>当前是否处于生效期内</summary>
        public bool InEffect { get; set; }
    }
}
