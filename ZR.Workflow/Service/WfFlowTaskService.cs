namespace ZR.Workflow.Service
{
    /// <summary>
    /// 审批任务服务
    /// </summary>
    [AppService(ServiceType = typeof(IWfFlowTaskService))]
    public class WfFlowTaskService : BaseService<WfFlowTask>, IWfFlowTaskService
    {
        public PagedInfo<WfFlowTaskDto> GetTodoList(WfFlowTaskQueryDto parm, long userId)
        {
            return GetTaskList(parm, userId, (int)WfTaskStatus.Pending).ToPage(parm);
        }

        public Task<PagedInfo<WfFlowTaskDto>> GetTodoListAsync(WfFlowTaskQueryDto parm, long userId)
        {
            return GetTaskList(parm, userId, (int)WfTaskStatus.Pending).ToPageAsync(parm);
        }

        public PagedInfo<WfFlowTaskDto> GetDoneList(WfFlowTaskQueryDto parm, long userId)
        {
            return GetTaskList(parm, userId, (int)WfTaskStatus.Done).ToPage(parm);
        }

        private ISugarQueryable<WfFlowTaskDto> GetTaskList(WfFlowTaskQueryDto parm, long userId, int status)
        {
            // 时间范围与列表展示的时间列保持一致：已办看不到「到达时间」而看「办理时间」
            var useHandleTime = status == (int)WfTaskStatus.Done;
            var keyword = parm.Keyword;
            var beginTime = parm.BeginTime;
            var endTime = parm.EndTime;
            return Queryable()
                .InnerJoin<WfFlowInstance>((t, i) => t.InstanceId == i.InstanceId)
                .LeftJoin<WfFlowDefinition>((t, i, d) => i.FlowId == d.FlowId)
                .Where((t, i, d) => (t.AssigneeId == userId || t.DelegateId == userId) && t.Status == status)
                .WhereIF(!string.IsNullOrEmpty(parm.Title), (t, i, d) => i.Title.Contains(parm.Title))
                // 关键字：标题 / 发起人 / 流程名（实例快照与定义表任一命中即可）
                .WhereIF(!string.IsNullOrEmpty(keyword), (t, i, d) =>
                    i.Title.Contains(keyword) || i.ApplyNickName.Contains(keyword)
                    || i.FlowName.Contains(keyword) || d.FlowName.Contains(keyword))
                .WhereIF(useHandleTime && beginTime != null, (t, i, d) => t.HandleTime >= beginTime)
                .WhereIF(!useHandleTime && beginTime != null, (t, i, d) => t.Create_time >= beginTime)
                .WhereIF(useHandleTime && endTime != null, (t, i, d) => t.HandleTime <= endTime)
                .WhereIF(!useHandleTime && endTime != null, (t, i, d) => t.Create_time <= endTime)
                .Select((t, i, d) => new WfFlowTaskDto
                {
                    TaskId = t.TaskId,
                    InstanceId = t.InstanceId,
                    NodeId = t.NodeId,
                    NodeName = t.NodeName,
                    Assignee = t.Assignee,
                    AssigneeNickName = t.AssigneeNickName,
                    DelegateId = t.DelegateId,
                    DelegateName = t.DelegateName,
                    Status = t.Status,
                    Opinion = t.Opinion,
                    Action = t.Action,
                    TaskType = t.TaskType,
                    IsRead = t.IsRead,
                    HandleTime = t.HandleTime,
                    Create_time = t.Create_time,
                    Title = i.Title,
                    ApplyUser = i.ApplyUser,
                    ApplyNickName = i.ApplyNickName,
                    FlowName = SqlFunc.IsNull(i.FlowName, d.FlowName),
                    InstanceStatus = i.Status
                });
        }

        /// <summary>
        /// 当前用户待办未读数量（Status=Pending 且 IsRead=false）
        /// </summary>
        public int GetUnreadCount(long userId)
        {
            return Queryable()
                .Where(t => (t.AssigneeId == userId || t.DelegateId == userId) && t.Status == (int)WfTaskStatus.Pending && !t.IsRead)
                .Count();
        }

        /// <summary>
        /// 标记待办已读（仅更新当前用户名下任务，防止越权标记他人）
        /// </summary>
        public void Read(List<long> ids, long userId)
        {
            if (ids == null || ids.Count == 0) return;
            Context.Updateable<WfFlowTask>()
                .SetColumns(t => new WfFlowTask { IsRead = true })
                .Where(t => ids.Contains(t.TaskId) && (t.AssigneeId == userId || t.DelegateId == userId))
                .ExecuteCommand();
        }
    }
}
