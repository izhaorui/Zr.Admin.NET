namespace ZR.Workflow.Service.IService
{
    public interface IWfCommonOpinionService : IBaseService<WfCommonOpinion>
    {
        List<WfCommonOpinion> GetMyList(long userId);

        long Save(WfCommonOpinionInput input, LoginUser user);

        int Delete(long opinionId, long userId);
    }
}
