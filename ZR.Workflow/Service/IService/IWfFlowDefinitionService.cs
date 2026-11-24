using ZR.Workflow.Model.Dto;

namespace ZR.Workflow.Service.IService
{
    /// <summary>
    /// 流程定义与节点配置服务
    /// </summary>
    public interface IWfFlowDefinitionService
    {
        PagedInfo<WfFlowDefinitionDto> GetList(WfFlowDefinitionQueryDto parm);
        WfFlowDefinitionDto GetInfo(long flowId);
        List<WfFlowNodeDto> GetNodes(long flowId);
        /// <summary>
        /// 流程静态体检：检查条件分支死路（网关无默认分支/无出口）、不可达节点、条件配置错误等。
        /// 传 FlowId 体检已保存定义；传 Nodes/NodeLinks 体检设计器草稿。发布前会自动执行并阻断 error。
        /// </summary>
        WfFlowCheckResultDto Check(WfFlowCheckInputDto parm);
        WfFlowDefinition Add(WfFlowDefinitionDto dto);
        int Update(WfFlowDefinitionDto dto);
        int Delete(long[] ids);
        /// <summary>
        /// 复制流程定义及其节点配置，生成一份停用状态的副本
        /// </summary>
        long Copy(long flowId, string userName);
        /// <summary>
        /// 另存为新版本：复制当前定义与节点到新的 FlowId，Version 自增，旧版本冻结保留
        /// </summary>
        long SaveAsNewVersion(long flowId, string userName);
        /// <summary>
        /// 查询某流程编码下的全部版本（按 Version 升序），并标记现行版本(IsCurrent)
        /// </summary>
        List<WfFlowDefinitionDto> GetVersions(string flowCode);
        /// <summary>
        /// 设为现行版本：启用该版本(Status=1,IsDraft=0)并停用同 FlowCode 下其他版本，保证现行版本唯一
        /// </summary>
        int SetCurrentVersion(long flowId, string userName);
        /// <summary>
        /// 发布草稿版本：将 IsDraft=1 的草稿转为正式(IsDraft=0)，不会自动停用其他版本
        /// </summary>
        int Publish(long flowId, string userName);
        /// <summary>
        /// 版本回滚：将指定历史版本复制为新的最高版本（草稿态），保留完整版本链路
        /// </summary>
        long Rollback(long flowId, string userName);
        /// <summary>
        /// 导入流程定义：以 JSON 导出的定义数据新建流程（重置状态/版本，走 Add 保存链路）
        /// </summary>
        WfFlowDefinition Import(WfFlowDefinitionDto dto);
    }
}
