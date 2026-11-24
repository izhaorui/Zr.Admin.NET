namespace ZR.Workflow.Service
{
    /// <summary>
    /// 审批代理设置服务
    /// </summary>
    [AppService(ServiceType = typeof(IWfUserAgentService))]
    public class WfUserAgentService : BaseService<WfUserAgent>, IWfUserAgentService
    {
        public List<WfUserAgentDto> GetMyList(long userId)
        {
            var now = DateTime.Now;
            return Queryable()
                .Where(a => a.UserId == userId)
                .OrderBy(a => a.StartTime, OrderByType.Desc)
                .ToList()
                .Select(a => new WfUserAgentDto
                {
                    AgentId = a.AgentId,
                    UserId = a.UserId,
                    UserName = a.UserName,
                    AgentUserId = a.AgentUserId,
                    AgentUserName = a.AgentUserName,
                    StartTime = a.StartTime,
                    EndTime = a.EndTime,
                    FlowCode = a.FlowCode,
                    Status = a.Status,
                    Remark = a.Remark,
                    InEffect = a.Status == 1 && a.StartTime <= now && a.EndTime >= now
                }).ToList();
        }

        public long Save(WfUserAgentInput input, LoginUser user)
        {
            if (input.AgentUserId == user.UserId) throw new CustomException("不能将自己设置为代理人");
            if (input.EndTime <= input.StartTime) throw new CustomException("结束时间必须晚于开始时间");

            var agentUser = Context.Queryable<SysUser>()
                .First(u => u.UserId == input.AgentUserId && u.DelFlag == DelFlagEnum.Normal && u.Status == 0)
                ?? throw new CustomException("代理人不存在或已停用");

            // 同一被代理人在同一流程范围内，生效期不可重叠，避免出现多个代理人
            var flowCode = string.IsNullOrWhiteSpace(input.FlowCode) ? null : input.FlowCode.Trim();
            if (input.Status == 1)
            {
                var selfId = input.AgentId ?? 0;
                var overlap = Queryable().Any(a => a.UserId == user.UserId && a.Status == 1 && a.AgentId != selfId
                    && a.StartTime < input.EndTime && a.EndTime > input.StartTime
                    && (a.FlowCode == flowCode || (a.FlowCode == null && flowCode == null)));
                if (overlap) throw new CustomException("该时间段内已存在同范围的代理设置");
            }

            if (input.AgentId.HasValue && input.AgentId.Value > 0)
            {
                var entity = Queryable().First(a => a.AgentId == input.AgentId.Value && a.UserId == user.UserId)
                    ?? throw new CustomException("代理设置不存在");
                entity.AgentUserId = agentUser.UserId;
                entity.AgentUserName = agentUser.NickName;
                entity.StartTime = input.StartTime;
                entity.EndTime = input.EndTime;
                entity.FlowCode = flowCode;
                entity.Status = input.Status;
                entity.Remark = input.Remark;
                entity.Update_by = user.UserName;
                entity.Update_time = DateTime.Now;
                Context.Updateable(entity).ExecuteCommand();
                return entity.AgentId;
            }

            var add = new WfUserAgent
            {
                UserId = user.UserId,
                UserName = user.UserName,
                AgentUserId = agentUser.UserId,
                AgentUserName = agentUser.NickName,
                StartTime = input.StartTime,
                EndTime = input.EndTime,
                FlowCode = flowCode,
                Status = input.Status,
                Remark = input.Remark,
                Create_by = user.UserName,
                Create_time = DateTime.Now
            };
            return Context.Insertable(add).ExecuteReturnIdentity();
        }

        public int Delete(long agentId, long userId)
        {
            return Context.Deleteable<WfUserAgent>().Where(a => a.AgentId == agentId && a.UserId == userId).ExecuteCommand();
        }
    }
}
