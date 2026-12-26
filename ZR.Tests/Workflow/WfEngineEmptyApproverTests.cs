using Moq;
using Xunit;
using ZR.ServiceCore.Email;
using ZR.ServiceCore.Services;
using ZR.ServiceCore.Sms;
using ZR.Workflow.Model;
using ZR.Workflow.Service;
using ZR.Workflow.Service.IService;

namespace ZR.Tests;

[Collection("WfTests")]
public class WfEngineEmptyApproverTests
{
	private readonly WfTestDb _db;

	private readonly WfEngineService _engine;

	public WfEngineEmptyApproverTests(WfTestDb db)
	{
		_db = db;
		_db.Ensure();
		_db.Clean();
		_db.EnsureUsers("alice", "zhangsan", "lisi");
		_engine = new WfEngineService(Mock.Of<ISysUserMsgService>(), Mock.Of<IWfWebhookService>(), Mock.Of<IWfAiService>(), Mock.Of<ISmsSender>(), Mock.Of<IEmailSendService>());
	}

	private WfFlowTask GetTask(long id, long node, string user)
	{
		return (from t in _db.Db.Queryable<WfFlowTask>()
			where t.InstanceId == id && t.NodeId == node && t.Assignee == user
			orderby t.TaskId descending
			select t).First();
	}

	[Fact]
	public void 空审批人_默认策略AutoPass_节点自动跳过推进到下一节点()
	{
		long flowId = _db.AddDefinition("EMPTYAUTO", "空审批人自动通过");
		long node1 = _db.AddNode(flowId, "空审批节点", 1, 0, "", 1);
		long num = _db.AddNode(flowId, "后续审批", 1, 0, _db.Uids("lisi"), 2);
		long id = _engine.Start(new WfFlowInstance
		{
			FlowId = flowId,
			Title = "t",
			ApplyUser = "alice",
			ApplyUserId = _db.Uid("alice")
		});
		bool condition = _db.Db.Queryable<WfFlowTask>().Any((WfFlowTask t) => t.InstanceId == id && t.NodeId == node1 && t.Status == 0);
		Assert.False(condition);
		Assert.True(_db.Db.Queryable<WfFlowTask>().Any((WfFlowTask t) => t.InstanceId == id && t.NodeId == node1 && t.Status == 2));
		WfFlowInstance wfFlowInstance = _db.Db.Queryable<WfFlowInstance>().InSingle(id);
		Assert.Equal(num, wfFlowInstance.CurrentNodeId);
		Assert.Equal(0, wfFlowInstance.Status);
		Assert.Equal(0, GetTask(id, num, "lisi").Status);
	}

	[Fact]
	public void 空审批人_默认用户策略_使用DefaultApproverId代为审批挂起待办()
	{
		long flowId = _db.AddDefinition("EMPTYDEF", "空审批人指定默认人");
		WfTestDb db = _db;
		long? defaultApproverId = _db.Uid("zhangsan");
		long num = db.AddNode(flowId, "空审批节点", 1, 0, "", 1, 0, 0, null, 0, null, 0, null, 1, defaultApproverId);
		long num2 = _db.AddNode(flowId, "后续审批", 1, 0, _db.Uids("lisi"), 2);
		long num3 = _engine.Start(new WfFlowInstance
		{
			FlowId = flowId,
			Title = "t",
			ApplyUser = "alice",
			ApplyUserId = _db.Uid("alice")
		});
		WfFlowInstance wfFlowInstance = _db.Db.Queryable<WfFlowInstance>().InSingle(num3);
		Assert.Equal(num, wfFlowInstance.CurrentNodeId);
		Assert.Equal(0, wfFlowInstance.Status);
		WfFlowTask task = GetTask(num3, num, "zhangsan");
		Assert.Equal(0, task.Status);
		_engine.Approve(task.TaskId, "代审批通过", _db.Uid("zhangsan"));
		WfFlowInstance wfFlowInstance2 = _db.Db.Queryable<WfFlowInstance>().InSingle(num3);
		Assert.Equal(num2, wfFlowInstance2.CurrentNodeId);
		Assert.Equal(0, GetTask(num3, num2, "lisi").Status);
	}

	[Fact]
	public void 空审批人_默认用户策略但默认人缺失_退化为自动通过()
	{
		long flowId = _db.AddDefinition("EMPTYDEF0", "默认人缺失退化为自动通过");
		WfTestDb db = _db;
		long? defaultApproverId = 999999L;
		long node1 = db.AddNode(flowId, "空审批节点", 1, 0, "", 1, 0, 0, null, 0, null, 0, null, 1, defaultApproverId);
		long value = _db.AddNode(flowId, "后续审批", 1, 0, _db.Uids("lisi"), 2);
		long id = _engine.Start(new WfFlowInstance
		{
			FlowId = flowId,
			Title = "t",
			ApplyUser = "alice",
			ApplyUserId = _db.Uid("alice")
		});
		WfFlowInstance wfFlowInstance = _db.Db.Queryable<WfFlowInstance>().InSingle(id);
		Assert.Equal(value, wfFlowInstance.CurrentNodeId);
		Assert.False(_db.Db.Queryable<WfFlowTask>().Any((WfFlowTask t) => t.InstanceId == id && t.NodeId == node1 && t.Status == 0));
	}
}
