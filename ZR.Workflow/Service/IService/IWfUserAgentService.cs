namespace ZR.Workflow.Service.IService
{
    /// <summary>
    /// 审批代理设置服务
    /// </summary>
    public interface IWfUserAgentService
    {
        /// <summary>查询当前用户的代理设置</summary>
        List<WfUserAgentDto> GetMyList(long userId);

        /// <summary>新增或修改当前用户的代理设置</summary>
        long Save(WfUserAgentInput input, LoginUser user);

        /// <summary>删除当前用户的代理设置</summary>
        int Delete(long agentId, long userId);
    }
}
