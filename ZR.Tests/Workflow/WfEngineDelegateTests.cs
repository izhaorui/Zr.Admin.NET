using Infrastructure;
using Moq;
using Xunit;
using ZR.ServiceCore.Email;
using ZR.ServiceCore.Services;
using ZR.ServiceCore.Sms;
using ZR.Workflow.Enum;
using ZR.Workflow.Model;
using ZR.Workflow.Service;
using ZR.Workflow.Service.IService;

namespace ZR.Tests;

[Collection("WfTests")]
public class WfEngineDelegateTests
{
	private readonly WfTestDb _db;

	private readonly WfEngineService _engine;

	public WfEngineDelegateTests(WfTestDb db)
	{
		_db = db;
		_db.Ensure();
		_db.Clean();
		_db.EnsureUsers("applier", "boss", "proxyA", "proxyB");
		_engine = new WfEngineService(Mock.Of<ISysUserMsgService>(), Mock.Of<IWfWebhookService>(), Mock.Of<IWfAiService>(), Mock.Of<ISmsSender>(), Mock.Of<IEmailSendService>());
	}

	private WfFlowTask GetTask(long instanceId, long nodeId, string assignee)
	{
		return (from t in _db.Db.Queryable<WfFlowTask>()
			where t.InstanceId == instanceId && t.NodeId == nodeId && t.Assignee == assignee
			orderby t.TaskId descending
			select t).First();
	}

	private WfFlowRecord GetRecord(long instanceId, WfAction action)
	{
		return (from r in _db.Db.Queryable<WfFlowRecord>()
			where r.InstanceId == instanceId && r.Action == (int)action
			orderby r.RecordId descending
			select r).First();
	}

	[Fact]
	public void 委托后任务仍归属原审批人_且记录代审人()
	{
		long flowId = _db.AddDefinition("DELEGATE1", "委托测试");
		long nodeId = _db.AddNode(flowId, "主管审", 1, 0, _db.Uids("boss"), 1);
		long instanceId = _engine.Start(new WfFlowInstance
		{
			FlowId = flowId,
			Title = "t",
			ApplyUser = "applier",
			ApplyUserId = _db.Uid("applier")
		});
		WfFlowTask task = GetTask(instanceId, nodeId, "boss");
		long num = _db.Uid("boss");
		long num2 = _db.Uid("proxyA");
		_engine.Delegate(task.TaskId, num2, "帮我审一下", num);
		WfFlowTask wfFlowTask = _db.Db.Queryable<WfFlowTask>().InSingle(task.TaskId);
		Assert.Equal(num, wfFlowTask.AssigneeId);
		Assert.Equal(num2, wfFlowTask.DelegateId);
		Assert.Equal("proxyA", wfFlowTask.DelegateName);
		WfFlowRecord record = GetRecord(instanceId, WfAction.Delegate);
		Assert.NotNull(record);
		Assert.Equal(num, record.OperatorId);
		Assert.Contains("proxyA", record.Opinion);
	}

	[Fact]
	public void 代审人可代为审批_流转正常且记录标注代审()
	{
		long flowId = _db.AddDefinition("DELEGATE2", "代审通过");
		long nodeId = _db.AddNode(flowId, "主管审", 1, 0, _db.Uids("boss"), 1);
		long num = _db.AddNode(flowId, "总监审", 1, 0, _db.Uids("proxyB"), 2);
		long num2 = _engine.Start(new WfFlowInstance
		{
			FlowId = flowId,
			Title = "t",
			ApplyUser = "applier",
			ApplyUserId = _db.Uid("applier")
		});
		WfFlowTask task = GetTask(num2, nodeId, "boss");
		long operatorId = _db.Uid("boss");
		long num3 = _db.Uid("proxyA");
		_engine.Delegate(task.TaskId, num3, "", operatorId);
		_engine.Approve(task.TaskId, "同意", num3);
		WfFlowTask wfFlowTask = _db.Db.Queryable<WfFlowTask>().InSingle(task.TaskId);
		Assert.Equal(1, wfFlowTask.Status);
		Assert.Equal(num, _db.Db.Queryable<WfFlowInstance>().InSingle(num2).CurrentNodeId);
		Assert.Equal(0, GetTask(num2, num, "proxyB").Status);
		WfFlowRecord record = GetRecord(num2, WfAction.Approve);
		Assert.NotNull(record);
		Assert.Contains("代 boss 审批", record.Opinion);
	}

	[Fact]
	public void 未获委托的他人无法操作委托任务()
	{
		long flowId = _db.AddDefinition("DELEGATE3", "越权防护");
		long nodeId = _db.AddNode(flowId, "主管审", 1, 0, _db.Uids("boss"), 1);
		long instanceId = _engine.Start(new WfFlowInstance
		{
			FlowId = flowId,
			Title = "t",
			ApplyUser = "applier",
			ApplyUserId = _db.Uid("applier")
		});
		WfFlowTask task = GetTask(instanceId, nodeId, "boss");
		_engine.Delegate(task.TaskId, _db.Uid("proxyA"), "", _db.Uid("boss"));
		CustomException ex = Assert.Throws<CustomException>(() =>
		{
			_engine.Approve(task.TaskId, "试试", _db.Uid("proxyB"));
		});
		Assert.Contains("无审批权限", ex.Message);
	}

	[Fact]
	public void 不能委托给自己_且不能重复委托()
	{
		long flowId = _db.AddDefinition("DELEGATE4", "委托校验");
		long nodeId = _db.AddNode(flowId, "主管审", 1, 0, _db.Uids("boss"), 1);
		long instanceId = _engine.Start(new WfFlowInstance
		{
			FlowId = flowId,
			Title = "t",
			ApplyUser = "applier",
			ApplyUserId = _db.Uid("applier")
		});
		WfFlowTask task = GetTask(instanceId, nodeId, "boss");
		long bossId = _db.Uid("boss");
		long targetUserId = _db.Uid("proxyA");
		CustomException ex = Assert.Throws<CustomException>(() =>
		{
			_engine.Delegate(task.TaskId, bossId, "", bossId);
		});
		Assert.Contains("自己", ex.Message);
		_engine.Delegate(task.TaskId, targetUserId, "", bossId);
		CustomException ex2 = Assert.Throws<CustomException>(() =>
		{
			_engine.Delegate(task.TaskId, _db.Uid("proxyB"), "", bossId);
		});
		Assert.Contains("已委托", ex2.Message);
	}
}
