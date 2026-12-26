using Infrastructure;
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
public class WfEngineEngineFixTests
{
	private readonly WfTestDb _db;

	private readonly WfEngineService _engine;

	public WfEngineEngineFixTests(WfTestDb db)
	{
		_db = db;
		_db.Ensure();
		_db.Clean();
		_db.EnsureUsers("applier", "boss", "colleague", "proxyB");
		_engine = new WfEngineService(Mock.Of<ISysUserMsgService>(), Mock.Of<IWfWebhookService>(), Mock.Of<IWfAiService>(), Mock.Of<ISmsSender>(), Mock.Of<IEmailSendService>());
	}

	private WfFlowTask GetTask(long instanceId, long nodeId, string assignee)
	{
		return (from t in _db.Db.Queryable<WfFlowTask>()
			where t.InstanceId == instanceId && t.NodeId == nodeId && t.Assignee == assignee
			orderby t.TaskId descending
			select t).First();
	}

	[Fact]
	public void 并行阶段未审批也禁止撤回()
	{
		long flowId = _db.AddDefinition("FIX_WD_PAR", "并行撤回");
		long sourceNodeId = _db.AddNode(flowId, "分叉", 7, 0, _db.Uids("boss"), 1);
		long num = _db.AddNode(flowId, "分支A", 1, 0, _db.Uids("boss"), 2);
		long num2 = _db.AddNode(flowId, "分支B", 1, 0, _db.Uids("colleague"), 3);
		long num3 = _db.AddNode(flowId, "汇聚", 8, 0, _db.Uids("boss"), 4);
		long targetNodeId = _db.AddNode(flowId, "总监", 1, 0, _db.Uids("proxyB"), 5);
		_db.AddLink(flowId, sourceNodeId, num);
		_db.AddLink(flowId, sourceNodeId, num2);
		_db.AddLink(flowId, num, num3);
		_db.AddLink(flowId, num2, num3);
		_db.AddLink(flowId, num3, targetNodeId);
		long applierId = _db.Uid("applier");
		long id = _engine.Start(new WfFlowInstance
		{
			FlowId = flowId,
			Title = "t",
			ApplyUser = "applier",
			ApplyUserId = applierId
		});
		CustomException ex = Assert.Throws<CustomException>(() =>
		{
			_engine.Withdraw(id, applierId);
		});
		Assert.Contains("并行", ex.Message);
		Assert.Equal(0, _db.Db.Queryable<WfFlowInstance>().InSingle(id).Status);
	}

	[Fact]
	public void 并行某分支已审批后撤回_被拒绝()
	{
		long flowId = _db.AddDefinition("FIX_WD_PAR2", "并行撤回2");
		long sourceNodeId = _db.AddNode(flowId, "分叉", 7, 0, _db.Uids("boss"), 1);
		long num = _db.AddNode(flowId, "分支A", 1, 0, _db.Uids("boss"), 2);
		long branchB = _db.AddNode(flowId, "分支B", 1, 0, _db.Uids("colleague"), 3);
		long num2 = _db.AddNode(flowId, "汇聚", 8, 0, _db.Uids("boss"), 4);
		long targetNodeId = _db.AddNode(flowId, "总监", 1, 0, _db.Uids("proxyB"), 5);
		_db.AddLink(flowId, sourceNodeId, num);
		_db.AddLink(flowId, sourceNodeId, branchB);
		_db.AddLink(flowId, num, num2);
		_db.AddLink(flowId, branchB, num2);
		_db.AddLink(flowId, num2, targetNodeId);
		long applierId = _db.Uid("applier");
		long id = _engine.Start(new WfFlowInstance
		{
			FlowId = flowId,
			Title = "t",
			ApplyUser = "applier",
			ApplyUserId = applierId
		});
		WfFlowTask task = GetTask(id, num, "boss");
		_engine.Approve(task.TaskId, "同意", _db.Uid("boss"));
		CustomException ex = Assert.Throws<CustomException>(() =>
		{
			_engine.Withdraw(id, applierId);
		});
		Assert.Contains("并行", ex.Message);
		Assert.True(_db.Db.Queryable<WfFlowTask>().Any((WfFlowTask t) => t.InstanceId == id && t.NodeId == branchB && t.Status == 0));
	}

	[Fact]
	public void 串行当前节点未处理时撤回_正常()
	{
		long flowId = _db.AddDefinition("FIX_WD_SEQ", "串行撤回");
		long nodeId = _db.AddNode(flowId, "主管", 1, 0, _db.Uids("boss"), 1);
		long value = _db.AddNode(flowId, "总监", 1, 0, _db.Uids("colleague"), 2);
		long num = _db.Uid("applier");
		long num2 = _engine.Start(new WfFlowInstance
		{
			FlowId = flowId,
			Title = "t",
			ApplyUser = "applier",
			ApplyUserId = num
		});
		WfFlowTask task = GetTask(num2, nodeId, "boss");
		_engine.Approve(task.TaskId, "同意", _db.Uid("boss"));
		Assert.Equal(value, _db.Db.Queryable<WfFlowInstance>().InSingle(num2).CurrentNodeId);
		_engine.Withdraw(num2, num);
		Assert.Equal(3, _db.Db.Queryable<WfFlowInstance>().InSingle(num2).Status);
	}

	[Fact]
	public void 串行当前节点已审批后撤回_被拒绝()
	{
		long flowId = _db.AddDefinition("FIX_WD_SEQ2", "串行撤回2");
		long nodeId = _db.AddNode(flowId, "主管", 1, 0, _db.Uids("boss"), 1);
		long applierId = _db.Uid("applier");
		long id = _engine.Start(new WfFlowInstance
		{
			FlowId = flowId,
			Title = "t",
			ApplyUser = "applier",
			ApplyUserId = applierId
		});
		WfFlowTask task = GetTask(id, nodeId, "boss");
		_engine.Approve(task.TaskId, "同意", _db.Uid("boss"));
		CustomException ex = Assert.Throws<CustomException>(() =>
		{
			_engine.Withdraw(id, applierId);
		});
		Assert.NotNull(ex.Message);
	}
}
