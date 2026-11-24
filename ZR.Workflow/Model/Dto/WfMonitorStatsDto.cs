namespace ZR.Workflow.Model.Dto
{
    /// <summary>
    /// 流程监控大屏统计：在途耗时分析 + 待办积压（瓶颈节点）。
    /// <para>口径说明：</para>
    /// <list type="bullet">
    /// <item>在途 = 实例 <c>Status=Approval(0)</c>；挂起 = <c>Status=Suspended(4)</c>，单独计数，不混入在途耗时均值。</item>
    /// <item>待办 = 任务 <c>Status=Pending(0)</c>；挂起实例下的待办仍算积压（它确实卡着），超时按 <c>DeadlineTime &lt; now</c> 判定。</item>
    /// <item>所有时长单位小时，保留 2 位小数；<c>now</c> 由服务端取一次，保证同一份返回内各指标口径一致。</item>
    /// </list>
    /// </summary>
    public class WfMonitorStatsDto
    {
        /// <summary>在途实例数（审批中）</summary>
        public int InProgressCount { get; set; }
        /// <summary>挂起实例数（管理员暂停，等待恢复）</summary>
        public int SuspendedCount { get; set; }
        /// <summary>待办任务总数（含挂起实例下的待办）</summary>
        public int PendingTaskCount { get; set; }
        /// <summary>已超时待办数（DeadlineTime 已过）</summary>
        public int OverdueTaskCount { get; set; }
        /// <summary>Webhook 死信投递数（重试耗尽，需人工介入）</summary>
        public int WebhookDeadCount { get; set; }
        /// <summary>在途实例平均已耗时（小时，自发起至今）</summary>
        public decimal AvgAgingHours { get; set; }
        /// <summary>在途实例最长已耗时（小时）</summary>
        public decimal MaxAgingHours { get; set; }
        /// <summary>在途时长分桶分布（24小时内 / 1-3天 / 3-7天 / 7天以上）</summary>
        public List<WfAgingBucketDto> AgingBuckets { get; set; } = new List<WfAgingBucketDto>();
        /// <summary>停留最久的在途实例（Top N）</summary>
        public List<WfAgingInstanceDto> TopAgingInstances { get; set; } = new List<WfAgingInstanceDto>();
        /// <summary>瓶颈节点：按待办滞留时长倒序的节点积压（Top N）</summary>
        public List<WfBottleneckNodeDto> BottleneckNodes { get; set; } = new List<WfBottleneckNodeDto>();
        /// <summary>按流程定义的在途积压分布</summary>
        public List<WfFlowBacklogDto> FlowBacklog { get; set; } = new List<WfFlowBacklogDto>();
    }

    /// <summary>在途时长分桶</summary>
    public class WfAgingBucketDto
    {
        /// <summary>分桶名称，如 "24小时内" / "7天以上"</summary>
        public string Label { get; set; }
        /// <summary>落在该桶的实例数</summary>
        public int Count { get; set; }
    }

    /// <summary>停留最久的在途实例</summary>
    public class WfAgingInstanceDto
    {
        public long InstanceId { get; set; }
        public long FlowId { get; set; }
        public string FlowName { get; set; }
        public string Title { get; set; }
        public string ApplyUser { get; set; }
        public string ApplyNickName { get; set; }
        /// <summary>当前待办节点名，并行多节点用「、」拼接；无待办时为空</summary>
        public string CurrentNodeNames { get; set; }
        /// <summary>发起时间</summary>
        public DateTime CreateTime { get; set; }
        /// <summary>自发起至今已耗时（小时）</summary>
        public decimal AgingHours { get; set; }
        /// <summary>该实例下是否存在已超时的待办</summary>
        public bool HasOverdue { get; set; }
    }

    /// <summary>瓶颈节点（待办积压）</summary>
    public class WfBottleneckNodeDto
    {
        public long NodeId { get; set; }
        public string NodeName { get; set; }
        /// <summary>当前该节点的待办数</summary>
        public int PendingCount { get; set; }
        /// <summary>其中已超时的待办数</summary>
        public int OverdueCount { get; set; }
        /// <summary>待办平均滞留时长（小时，自到达节点至今）</summary>
        public decimal AvgPendingHours { get; set; }
        /// <summary>待办最长滞留时长（小时）</summary>
        public decimal MaxPendingHours { get; set; }
    }

    /// <summary>按流程定义的在途积压</summary>
    public class WfFlowBacklogDto
    {
        public long FlowId { get; set; }
        public string FlowName { get; set; }
        /// <summary>该流程在途实例数</summary>
        public int InProgressCount { get; set; }
        /// <summary>该流程在途实例平均已耗时（小时）</summary>
        public decimal AvgAgingHours { get; set; }
    }
}