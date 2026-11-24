namespace ZR.Workflow.Enum
{
    /// <summary>
    /// 审批意见必填规则（节点级配置，对应 wf_flow_node.OpinionRequired）。
    /// 引擎在任务状态落库前校验，未填写则直接拒绝本次操作（事务不提交，待办仍可重新处理）。
    /// </summary>
    public enum WfOpinionRequire
    {
        /// <summary>选填（默认，与原行为一致）</summary>
        None = 0,
        /// <summary>通过时必填</summary>
        Approve = 1,
        /// <summary>驳回时必填</summary>
        Reject = 2,
        /// <summary>通过与驳回均必填</summary>
        Always = 3
    }
}