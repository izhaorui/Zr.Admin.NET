namespace ZR.Workflow.Model.Dto
{
    /// <summary>
    /// 流程静态体检入参（不落库、不改状态）。
    /// 支持两种用法：
    /// - 传 FlowId：读取已保存的节点/连线做体检（发布前自动调用）；
    /// - 传 Nodes/NodeLinks：体检设计器中尚未保存的结构（Nodes 非空时优先于 FlowId）。
    /// </summary>
    public class WfFlowCheckInputDto
    {
        /// <summary>流程定义 Id（未传 Nodes 时按此读取库内节点/连线与表单配置）</summary>
        public long FlowId { get; set; }

        /// <summary>草稿节点（设计器未保存结构；非空时优先于 FlowId 使用）</summary>
        public List<WfFlowNodeDto> Nodes { get; set; }

        /// <summary>草稿连线（配合 Nodes 使用）</summary>
        public List<WfNodeLinkDto> NodeLinks { get; set; }
    }

    /// <summary>
    /// 体检问题项。
    /// </summary>
    public class WfFlowCheckIssueDto
    {
        /// <summary>严重级别：error=必然卡死/流转断链，必须修复；warning=存在死路风险，建议修复</summary>
        public string Severity { get; set; }

        /// <summary>问题编码（前端可据此做提示/高亮）：EMPTY_FLOW/NO_LINK_MODEL/BROKEN_LINK/CONDITION_ERROR/NO_OUT_LINK/NO_DEFAULT_BRANCH/FORK_ALL_CONDITIONAL/UNREACHABLE_NODE/CONDITION_FIELD_MISSING/DUPLICATE_CONDITION/CONTRADICTORY_CONDITION</summary>
        public string Code { get; set; }

        /// <summary>关联节点 Id（无关联时为 null）</summary>
        public long? NodeId { get; set; }

        /// <summary>关联节点名称（前端画布高亮用）</summary>
        public string NodeName { get; set; }

        /// <summary>问题描述（中文，含节点/分支信息）</summary>
        public string Message { get; set; }
    }

    /// <summary>
    /// 流程静态体检结果。Pass=不存在 error（warning 不阻断发布/发起）。
    /// </summary>
    public class WfFlowCheckResultDto
    {
        /// <summary>流程定义 Id（草稿体检时为入参原值）</summary>
        public long FlowId { get; set; }

        /// <summary>流程名称</summary>
        public string FlowName { get; set; }

        /// <summary>是否通过（仅当不存在 error 时通过）</summary>
        public bool Pass { get; set; }

        /// <summary>阻断性问题（配置错误/断链/网关无出口等，运行时必然无法流转）</summary>
        public List<WfFlowCheckIssueDto> Errors { get; set; } = new List<WfFlowCheckIssueDto>();

        /// <summary>风险提示（无默认分支/不可达节点/条件重复或矛盾等死路风险）</summary>
        public List<WfFlowCheckIssueDto> Warnings { get; set; } = new List<WfFlowCheckIssueDto>();
    }
}