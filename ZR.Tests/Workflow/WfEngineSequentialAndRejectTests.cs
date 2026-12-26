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
public class WfEngineSequentialAndRejectTests
{
	private readonly WfTestDb _db;

	private readonly WfEngineService _engine;

	public WfEngineSequentialAndRejectTests(WfTestDb db)
	{
		_db = db;
		_db.Ensure();
		_db.Clean();
		_db.EnsureUsers("alice", "zhangsan", "lisi", "wangwu");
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
	public void 依次审批_中间人通过后轮到下一位_末位通过才推进()
	{
		long flowId = _db.AddDefinition("SEQ", "依次审批流程");
		long num = _db.AddNode(flowId, "主管依次审", 1, 0, _db.Uids("zhangsan") + "," + _db.Uids("wangwu"), 1, 2);
		long num2 = _db.AddNode(flowId, "总监审", 1, 0, _db.Uids("lisi"), 2);
		long num3 = _engine.Start(new WfFlowInstance
		{
			FlowId = flowId,
			Title = "t",
			ApplyUser = "alice",
			ApplyUserId = _db.Uid("alice")
		});
		Assert.Equal(0, GetTask(num3, num, "zhangsan").Status);
		Assert.Equal(3, GetTask(num3, num, "wangwu").Status);
		Assert.Equal(num, _db.Db.Queryable<WfFlowInstance>().InSingle(num3).CurrentNodeId);
		_engine.Approve(GetTask(num3, num, "zhangsan").TaskId, "同意1", _db.Uid("zhangsan"));
		Assert.Equal(1, GetTask(num3, num, "zhangsan").Status);
		Assert.Equal(0, GetTask(num3, num, "wangwu").Status);
		Assert.Equal(num, _db.Db.Queryable<WfFlowInstance>().InSingle(num3).CurrentNodeId);
		_engine.Approve(GetTask(num3, num, "wangwu").TaskId, "同意2", _db.Uid("wangwu"));
		WfFlowInstance wfFlowInstance = _db.Db.Queryable<WfFlowInstance>().InSingle(num3);
		Assert.Equal(num2, wfFlowInstance.CurrentNodeId);
		Assert.Equal(0, GetTask(num3, num2, "lisi").Status);
	}

	[Fact]
	public void 依次审批_任一驳回则整节点驳回_回退到发起人()
	{
		long flowId = _db.AddDefinition("SEQREJ", "依次驳回");
		long node = _db.AddNode(flowId, "依次审", 1, 0, _db.Uids("zhangsan") + "," + _db.Uids("wangwu"), 1, 2);
		long num = _db.AddNode(flowId, "二级", 1, 0, _db.Uids("lisi"), 2);
		long num2 = _engine.Start(new WfFlowInstance
		{
			FlowId = flowId,
			Title = "t",
			ApplyUser = "alice",
			ApplyUserId = _db.Uid("alice")
		});
		_engine.Reject(GetTask(num2, node, "zhangsan").TaskId, "不行", _db.Uid("zhangsan"));
		WfFlowInstance wfFlowInstance = _db.Db.Queryable<WfFlowInstance>().InSingle(num2);
		Assert.Equal(2, wfFlowInstance.Status);
	}

	[Fact]
	public void 驳回策略_驳回到上一节点_流程保持审批中且上一节点重新激活()
	{
		long flowId = _db.AddDefinition("REJPREV", "驳回到上一步");
		long num = _db.AddNode(flowId, "A审批", 1, 0, _db.Uids("zhangsan"), 1);
		long num2 = _db.AddNode(flowId, "B审批", 1, 0, _db.Uids("lisi"), 2, 0, 0, null, 0, null, 1);
		long value = _db.AddNode(flowId, "C审批", 1, 0, _db.Uids("wangwu"), 3);
		long num3 = _engine.Start(new WfFlowInstance
		{
			FlowId = flowId,
			Title = "t",
			ApplyUser = "alice",
			ApplyUserId = _db.Uid("alice")
		});
		_engine.Approve(GetTask(num3, num, "zhangsan").TaskId, "同意", _db.Uid("zhangsan"));
		Assert.Equal(num2, _db.Db.Queryable<WfFlowInstance>().InSingle(num3).CurrentNodeId);
		_engine.Reject(GetTask(num3, num2, "lisi").TaskId, "退回上一节点", _db.Uid("lisi"));
		WfFlowInstance wfFlowInstance = _db.Db.Queryable<WfFlowInstance>().InSingle(num3);
		Assert.Equal(0, wfFlowInstance.Status);
		Assert.Equal(num, wfFlowInstance.CurrentNodeId);
		Assert.Equal(0, GetTask(num3, num, "zhangsan").Status);
		_engine.Approve(GetTask(num3, num, "zhangsan").TaskId, "再同意", _db.Uid("zhangsan"));
		Assert.Equal(num2, _db.Db.Queryable<WfFlowInstance>().InSingle(num3).CurrentNodeId);
		_engine.Approve(GetTask(num3, num2, "lisi").TaskId, "同意", _db.Uid("lisi"));
		WfFlowInstance wfFlowInstance2 = _db.Db.Queryable<WfFlowInstance>().InSingle(num3);
		Assert.Equal(value, wfFlowInstance2.CurrentNodeId);
	}
}
