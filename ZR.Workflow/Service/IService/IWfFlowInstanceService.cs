namespace ZR.Workflow.Service.IService
{
    /// <summary>
    /// 流程实例服务
    /// </summary>
    public interface IWfFlowInstanceService
    {
        PagedInfo<WfFlowInstanceDto> GetMyList(WfFlowInstanceQueryDto parm, long userId, bool allUser = false);
        /// <summary>
        /// 实例详情。viewerId 为当前登录用户，adminView 为管理员视角；
        /// 非申请人/审批人/代审人/抄送人且非管理员时抛异常（不能只靠字段权限做访问控制）。
        /// </summary>
        WfFlowInstanceDto GetInfo(long instanceId, long? viewerId = null, bool adminView = false);
        /// <summary>
        /// 实例读取权限校验：管理员、申请人、该实例任务的审批人/被委托人、抄送接收人可读，
        /// 其余抛"无权查看该流程实例"。供 Workflow 其他子模块（如审批评论）复用同一口径。
        /// </summary>
        void EnsureInstanceReadable(long instanceId, long? viewerId, bool adminView = false);
        long Start(WfFlowInstanceDto dto, LoginUser user);
        /// <summary>
        /// 驳回后重新提交：申请人修改内容再次发起，回到首节点重新审批。
        /// 参数仅接收变更字段（表单/附件/标题），避免传入整个 DTO 引入意外字段。
        /// </summary>
        /// <param name="instanceId">流程实例 Id</param>
        /// <param name="formContent">表单内容 JSON</param>
        /// <param name="attachment">附件路径（逗号分隔）</param>
        /// <param name="title">申请标题；空则保留实例原标题</param>
        /// <param name="userId">操作人 userId（须为原申请人 ApplyUserId，由 Engine 校验）</param>
        void Resubmit(long instanceId, string formContent, string attachment, string title, long userId);
        /// <summary>
        /// 数据面板统计：待办/已办/我发起/抄送
        /// </summary>
        WfDashboardStatsDto GetDashboardStats(long userId);
        /// <summary>
        /// 流程效率统计：平均审批时长、各节点耗时分布、完成率趋势。
        /// isAdmin=true 时放开为全部用户实例（管理员全局视图）；flowId 可选，按流程定义维度过滤。
        /// </summary>
        WfEfficiencyStatsDto GetEfficiencyStats(long userId, bool isAdmin = false, long? flowId = null);
        /// <summary>
        /// 流程监控大屏统计：在途实例耗时分析（均值/分桶/最久 Top N）与待办积压瓶颈节点。
        /// isAdmin=true 时放开为全部用户实例（管理员全局视图）；flowId 可选，按流程定义维度过滤。
        /// </summary>
        /// <param name="userId">当前用户 Id（非管理员按 ApplyUserId 收敛范围）</param>
        /// <param name="isAdmin">管理员视角：全部用户的实例/待办</param>
        /// <param name="flowId">可选，按流程定义维度过滤</param>
        /// <param name="topN">Top 列表长度（实例/节点），默认 10</param>
        WfMonitorStatsDto GetMonitorStats(long userId, bool isAdmin = false, long? flowId = null, int topN = 10);
        /// <summary>
        /// AI 审批链汇总：读取实例审批链并生成审批全过程结论/风险/建议。
        /// 仅申请人本人 / 该实例任务的审批人或被委托人 / 管理员(adminView)可调用。
        /// </summary>
        Task<WfAiInstanceSummaryResult> SummarizeInstance(long instanceId, long viewerId, bool adminView = false);
        /// <summary>
        /// AI 审批风险预判：站在当前节点审批人视角，对某待办任务对应申请生成风险提示/建议。
        /// 仅该任务的 AssigneeId/DelegateId 可调用。
        /// </summary>
        Task<WfAiRiskCheckResult> TaskRiskCheck(long taskId, long operatorId);
        /// <summary>
        /// 把某实例的 FormContent 翻译为"中文label：值"的多行文本（供审批意见建议等 AI 场景复用，避免暴露字段技术名）。
        /// </summary>
        Task<string> TranslateFormContent(long instanceId, string formContent);
        /// <summary>
        /// 读取实例提交时异步填充的附件解析结果（AttachmentParsed），供 AI 场景服务端取数，避免信任客户端传值。
        /// </summary>
        Task<string> GetInstanceAttachmentParsed(long instanceId);
    }
}
