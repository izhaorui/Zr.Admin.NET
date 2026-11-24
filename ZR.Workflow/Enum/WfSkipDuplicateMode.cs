namespace ZR.Workflow.Enum
{
    /// <summary>
    /// 审批人去重模式（节点级配置，位标志，对应 wf_flow_node.SkipDuplicateMode）。
    /// </summary>
    [Flags]
    public enum WfSkipDuplicateMode
    {
        /// <summary>不去重（默认）</summary>
        None = 0,
        /// <summary>审批人为发起人时自动跳过</summary>
        Applicant = 1,
        /// <summary>审批人在本轮流程中已审批通过时自动跳过</summary>
        Approved = 2
    }
}
