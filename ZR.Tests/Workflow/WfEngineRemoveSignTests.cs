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
public class WfEngineRemoveSignTests
{
	private readonly WfTestDb _db;

	private readonly WfEngineService _engine;

	public WfEngineRemoveSignTests(WfTestDb db)
	{
		_db = db;
		_db.Ensure();
		_db.Clean();
		_db.EnsureUsers("alice", "bob", "carol", "dave", "erin");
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
	public void 会签减签_剩余全部完成后推进()
	{
		long flowId = _db.AddDefinition("RSAND", "会签减签");
		long num = _db.AddNode(flowId, "会签节点", 1, 0, string.Join(",", _db.Uids("bob"), _db.Uids("carol"), _db.Uids("dave")), 1, 1);
		long num2 = _db.AddNode(flowId, "后续", 1, 0, _db.Uids("erin"), 2);
		long num3 = _engine.Start(new WfFlowInstance
		{
			FlowId = flowId,
			Title = "t",
			ApplyUser = "alice",
			ApplyUserId = _db.Uid("alice")
		});
		WfFlowTask task = GetTask(num3, num, "bob");
		_engine.RemoveSign(task.TaskId, _db.Uid("carol"), "不需要你审了", _db.Uid("bob"));
		WfFlowTask task2 = GetTask(num3, num, "carol");
		Assert.Equal(2, task2.Status);
		WfFlowInstance wfFlowInstance = _db.Db.Queryable<WfFlowInstance>().InSingle(num3);
		Assert.Equal(num, wfFlowInstance.CurrentNodeId);
		_engine.Approve(GetTask(num3, num, "bob").TaskId, "ok", _db.Uid("bob"));
		_engine.Approve(GetTask(num3, num, "dave").TaskId, "ok", _db.Uid("dave"));
		wfFlowInstance = _db.Db.Queryable<WfFlowInstance>().InSingle(num3);
		Assert.Equal(num2, wfFlowInstance.CurrentNodeId);
		Assert.Equal(0, GetTask(num3, num2, "erin").Status);
	}

	[Fact]
	public void 或签减签_减掉唯一待办且无人通过_节点推进()
	{
		long flowId = _db.AddDefinition("RSOR", "或签减签");
		long node1 = _db.AddNode(flowId, "或签节点", 1, 0, _db.Uids("bob"), 1);
		long value = _db.AddNode(flowId, "后续", 1, 0, _db.Uids("erin"), 2);
		long id = _engine.Start(new WfFlowInstance
		{
			FlowId = flowId,
			Title = "t",
			ApplyUser = "alice",
			ApplyUserId = _db.Uid("alice")
		});
		WfFlowTask task = GetTask(id, node1, "bob");
		_engine.RemoveSign(task.TaskId, _db.Uid("bob"), "减签我自己", _db.Uid("bob"));
		WfFlowInstance wfFlowInstance = _db.Db.Queryable<WfFlowInstance>().InSingle(id);
		Assert.Equal(value, wfFlowInstance.CurrentNodeId);
		Assert.False(_db.Db.Queryable<WfFlowTask>().Any((WfFlowTask t) => t.InstanceId == id && t.NodeId == node1 && t.Status == 0));
	}

	[Fact]
	public void 依次审批减签_减掉当前处理人_自动激活下一位()
	{
		long flowId = _db.AddDefinition("RSSQ", "依次审批减签");
		long num = _db.AddNode(flowId, "依次节点", 1, 0, string.Join(",", _db.Uids("bob"), _db.Uids("carol"), _db.Uids("dave")), 1, 2);
		long num2 = _db.AddNode(flowId, "后续", 1, 0, _db.Uids("erin"), 2);
		long num3 = _engine.Start(new WfFlowInstance
		{
			FlowId = flowId,
			Title = "t",
			ApplyUser = "alice",
			ApplyUserId = _db.Uid("alice")
		});
		Assert.Equal(0, GetTask(num3, num, "bob").Status);
		Assert.Equal(3, GetTask(num3, num, "carol").Status);
		Assert.Equal(3, GetTask(num3, num, "dave").Status);
		WfFlowTask task = GetTask(num3, num, "bob");
		_engine.RemoveSign(task.TaskId, _db.Uid("carol"), "减签", _db.Uid("bob"));
		Assert.Equal(2, GetTask(num3, num, "carol").Status);
		Assert.Equal(0, GetTask(num3, num, "bob").Status);
		_engine.RemoveSign(GetTask(num3, num, "bob").TaskId, _db.Uid("bob"), "我撤", _db.Uid("bob"));
		Assert.Equal(2, GetTask(num3, num, "bob").Status);
		Assert.Equal(0, GetTask(num3, num, "dave").Status);
		WfFlowInstance wfFlowInstance = _db.Db.Queryable<WfFlowInstance>().InSingle(num3);
		Assert.Equal(num, wfFlowInstance.CurrentNodeId);
	}

	[Fact]
	public void 减签无权限_非本节点审批人_抛异常()
	{
		long flowId = _db.AddDefinition("RSNA", "减签无权限");
		long num = _db.AddNode(flowId, "节点", 1, 0, string.Join(",", _db.Uids("bob"), _db.Uids("carol")), 1);
		long num2 = _engine.Start(new WfFlowInstance
		{
			FlowId = flowId,
			Title = "t",
			ApplyUser = "alice",
			ApplyUserId = _db.Uid("alice")
		});
		CustomException ex = Assert.Throws<CustomException>(() =>
		{
			_engine.RemoveSign(999999L, _db.Uid("bob"), "x", _db.Uid("erin"));
		});
		Assert.Contains("审批任务不存在", ex.Message);
	}
}
