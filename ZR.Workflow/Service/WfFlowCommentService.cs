namespace ZR.Workflow.Service
{
    /// <summary>
    /// 审批评论 / 批注服务
    /// </summary>
    [AppService(ServiceType = typeof(IWfFlowCommentService))]
    public class WfFlowCommentService : BaseService<WfFlowComment>, IWfFlowCommentService
    {
        private readonly IWfFlowInstanceService _instanceService;

        public WfFlowCommentService(IWfFlowInstanceService instanceService)
        {
            _instanceService = instanceService;
        }

        /// <summary>
        /// 评论列表（按实例 + 可选节点，按时间正序，便于对话式展示）。
        /// 访问控制：实例 Id 必填，并复用实例详情的读取策略（管理员/申请人/审批人含代审/抄送人），
        /// 否则任意登录用户可凭自增 InstanceId 读到他人审批意见（详见实例详情 EnsureInstanceReadable）。
        /// </summary>
        public PagedInfo<WfFlowCommentDto> GetList(WfFlowCommentQueryDto parm, long? viewerId = null, bool adminView = false)
        {
            if (parm.InstanceId == null || parm.InstanceId <= 0)
            {
                throw new CustomException("流程实例Id不能为空");
            }
            var instanceId = parm.InstanceId.Value;
            _instanceService.EnsureInstanceReadable(instanceId, viewerId, adminView);

            var query = Queryable()
                .Where(c => c.InstanceId == instanceId)
                .WhereIF(parm.NodeId != null, c => c.NodeId == parm.NodeId)
                .OrderBy(c => c.Create_time, OrderByType.Asc)
                .Select(c => new WfFlowCommentDto
                {
                    CommentId = c.CommentId,
                    InstanceId = c.InstanceId,
                    NodeId = c.NodeId,
                    TaskId = c.TaskId,
                    UserName = c.UserName,
                    NickName = c.NickName,
                    Comment = c.Comment,
                    Create_time = c.Create_time
                });
            return query.ToPage(parm);
        }

        /// <summary>
        /// 新增评论（按当前用户写入，不推进流程）
        /// </summary>
        public void Add(WfFlowCommentInput parm, LoginUser user)
        {
            // 写入口同口径校验：有评论权限但不是该实例参与人，不得往他人流程里插评论
            _instanceService.EnsureInstanceReadable(parm.InstanceId, user.UserId, user.IsAdmin());
            var entity = new WfFlowComment
            {
                InstanceId = parm.InstanceId,
                NodeId = parm.NodeId,
                TaskId = parm.TaskId,
                Comment = parm.Comment,
                UserName = user.UserName,
                UserId = user.UserId,
                NickName = user.NickName
            };
            InsertReturnEntity(entity);
        }
    }
}
