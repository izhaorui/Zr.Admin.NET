namespace ZR.Workflow.Service.IService
{
    /// <summary>
    /// 审批评论 / 批注服务
    /// </summary>
    public interface IWfFlowCommentService
    {
        /// <summary>
        /// 评论列表。<paramref name="parm"/>.InstanceId 必填；
        /// 仅 <paramref name="viewerId"/> 有权限读取该实例（管理员/申请人/审批人/代审人/抄送人）时返回。
        /// </summary>
        PagedInfo<WfFlowCommentDto> GetList(WfFlowCommentQueryDto parm, long? viewerId = null, bool adminView = false);
        void Add(WfFlowCommentInput parm, LoginUser user);
    }
}
