namespace ZR.Workflow.Service
{
    /// <summary>
    /// 常用审批意见服务
    /// </summary>
    [AppService(ServiceType = typeof(IWfCommonOpinionService))]
    public class WfCommonOpinionService : BaseService<WfCommonOpinion>, IWfCommonOpinionService
    {
        private const int MaxPerUser = 20;

        public List<WfCommonOpinion> GetMyList(long userId)
        {
            return Queryable()
                .Where(o => o.UserId == userId)
                .OrderBy(o => o.Sort)
                .OrderBy(o => o.OpinionId)
                .ToList();
        }

        public long Save(WfCommonOpinionInput input, LoginUser user)
        {
            var content = input.Content?.Trim();
            if (string.IsNullOrEmpty(content)) throw new CustomException("意见内容不能为空");

            if (input.OpinionId.HasValue && input.OpinionId.Value > 0)
            {
                var entity = Queryable().First(o => o.OpinionId == input.OpinionId.Value && o.UserId == user.UserId)
                    ?? throw new CustomException("常用意见不存在");
                entity.Content = content;
                entity.Sort = input.Sort;
                entity.Update_by = user.UserName;
                entity.Update_time = DateTime.Now;
                Context.Updateable(entity).ExecuteCommand();
                return entity.OpinionId;
            }

            if (Queryable().Count(o => o.UserId == user.UserId) >= MaxPerUser)
                throw new CustomException($"常用意见最多保存{MaxPerUser}条");

            var add = new WfCommonOpinion
            {
                UserId = user.UserId,
                Content = content,
                Sort = input.Sort,
                Create_by = user.UserName,
                Create_time = DateTime.Now
            };
            return Context.Insertable(add).ExecuteReturnIdentity();
        }

        public int Delete(long opinionId, long userId)
        {
            return Context.Deleteable<WfCommonOpinion>().Where(o => o.OpinionId == opinionId && o.UserId == userId).ExecuteCommand();
        }
    }
}
