using System.Collections.Generic;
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
public class WfEngineCountersignBranchTests
{
	private readonly WfTestDb _db;

	private readonly WfEngineService _engine;

	public WfEngineCountersignBranchTests(WfTestDb db)
	{
		_db = db;
		_db.Ensure();
		_db.Clean();
		_db.EnsureUsers("alice", "bob", "carol", "dave", "erin", "frank");
		_engine = new WfEngineService(Mock.Of<ISysUserMsgService>(), Mock.Of<IWfWebhookService>(), Mock.Of<IWfAiService>(), Mock.Of<ISmsSender>(), Mock.Of<IEmailSendService>());
	}

	private WfFlowTask GetTask(long id, long node, string user)
	{
		return (from t in _db.Db.Queryable<WfFlowTask>()
			where t.InstanceId == id && t.NodeId == node && t.Assignee == user
			orderby t.TaskId descending
			select t).First();
	}

	private WfFlowInstance GetInstance(long id)
	{
		return _db.Db.Queryable<WfFlowInstance>().InSingle(id);
	}

	private int CountTasks(long id, long node, WfTaskStatus status)
	{
		return _db.Db.Queryable<WfFlowTask>().Count((WfFlowTask t) => t.InstanceId == id && t.NodeId == node && t.Status == (int)status);
	}

	[Fact]
	public void 会签_部分通过不推进_最后一人通过后流转()
	{
		long flowId = _db.AddDefinition("CS_BASE", "会签基础");
		long num = _db.AddNode(flowId, "会签节点", 1, 0, $"{_db.Uids("bob")},{_db.Uids("carol")},{_db.Uids("dave")}", 1, 1);
		long num2 = _db.AddNode(flowId, "后续节点", 1, 0, _db.Uids("erin"), 2);
		long id = _engine.Start(new WfFlowInstance
		{
			FlowId = flowId,
			Title = "t",
			ApplyUser = "alice",
			ApplyUserId = _db.Uid("alice")
		});
		Assert.Equal(3, CountTasks(id, num, WfTaskStatus.Pending));
		_engine.Approve(GetTask(id, num, "bob").TaskId, "ok1", _db.Uid("bob"));
		Assert.Equal(num, GetInstance(id).CurrentNodeId);
		_engine.Approve(GetTask(id, num, "carol").TaskId, "ok2", _db.Uid("carol"));
		Assert.Equal(num, GetInstance(id).CurrentNodeId);
		Assert.Equal(0, GetTask(id, num, "dave").Status);
		_engine.Approve(GetTask(id, num, "dave").TaskId, "ok3", _db.Uid("dave"));
		WfFlowInstance instance = GetInstance(id);
		Assert.Equal(num2, instance.CurrentNodeId);
		Assert.Equal(0, GetTask(id, num2, "erin").Status);
	}

	[Fact]
	public void 会签_任一人驳回_整实例驳回并作废其余待办()
	{
		long flowId = _db.AddDefinition("CS_REJECT", "会签驳回");
		long node = _db.AddNode(flowId, "会签节点", 1, 0, $"{_db.Uids("bob")},{_db.Uids("carol")},{_db.Uids("dave")}", 1, 1);
		long node2 = _db.AddNode(flowId, "后续节点", 1, 0, _db.Uids("erin"), 2);
		long id = _engine.Start(new WfFlowInstance
		{
			FlowId = flowId,
			Title = "t",
			ApplyUser = "alice",
			ApplyUserId = _db.Uid("alice")
		});
		_engine.Approve(GetTask(id, node, "bob").TaskId, "同意", _db.Uid("bob"));
		_engine.Reject(GetTask(id, node, "carol").TaskId, "不同意", _db.Uid("carol"));
		WfFlowInstance instance = GetInstance(id);
		Assert.Equal(2, instance.Status);
		Assert.Null(instance.CurrentNodeId);
		Assert.Equal(0, CountTasks(id, node, WfTaskStatus.Pending));
		Assert.False(_db.Db.Queryable<WfFlowTask>().Any((WfFlowTask t) => t.InstanceId == id && t.NodeId == node2));
	}

	[Fact]
	public void 条件命中会签分支_仅激活命中分支且会签未完成不汇聚()
	{
		long flowId = _db.AddDefinition("CS_COND", "条件+会签");
		long sourceNodeId = _db.AddNode(flowId, "条件网关", 4, 0, _db.Uids("bob"), 1);
		long num = _db.AddNode(flowId, "分支A(会签3人)", 1, 0, $"{_db.Uids("bob")},{_db.Uids("carol")},{_db.Uids("dave")}", 2, 1);
		long num2 = _db.AddNode(flowId, "分支B(会签2人)", 1, 0, _db.Uids("erin") + "," + _db.Uids("frank"), 3, 1);
		long tail = _db.AddNode(flowId, "汇聚尾节点", 1, 0, _db.Uids("frank"), 4);
		_db.AddLink(flowId, sourceNodeId, num, "{\"field\":\"amount\",\"op\":3,\"value\":\"1000\"}");
		_db.AddLink(flowId, sourceNodeId, num2, null, 1);
		_db.AddLink(flowId, num, tail);
		_db.AddLink(flowId, num2, tail);
		long id = _engine.Start(new WfFlowInstance
		{
			FlowId = flowId,
			Title = "t",
			ApplyUser = "alice",
			ApplyUserId = _db.Uid("alice"),
			FormContent = "{\"amount\":\"2000\"}"
		});
		Assert.Equal(3, CountTasks(id, num, WfTaskStatus.Pending));
		Assert.Equal(0, CountTasks(id, num2, WfTaskStatus.Pending));
		_engine.Approve(GetTask(id, num, "bob").TaskId, "ok1", _db.Uid("bob"));
		_engine.Approve(GetTask(id, num, "carol").TaskId, "ok2", _db.Uid("carol"));
		Assert.Equal(num, GetInstance(id).CurrentNodeId);
		Assert.False(_db.Db.Queryable<WfFlowTask>().Any((WfFlowTask t) => t.InstanceId == id && t.NodeId == tail));
		_engine.Approve(GetTask(id, num, "dave").TaskId, "ok3", _db.Uid("dave"));
		Assert.Equal(tail, GetInstance(id).CurrentNodeId);
		Assert.Equal(0, GetTask(id, tail, "frank").Status);
		Assert.Equal(0, CountTasks(id, num2, WfTaskStatus.Pending));
	}

	[Fact]
	public void 比例会签_达到比例即推进_剩余待办置跳过()
	{
		long flowId = _db.AddDefinition("CS_RATIO", "比例会签");
		WfTestDb db = _db;
		string approverId = $"{_db.Uids("bob")},{_db.Uids("carol")},{_db.Uids("dave")},{_db.Uids("erin")}";
		decimal? passRatio = 0.5m;
		long num = db.AddNode(flowId, "50%会签", 1, 0, approverId, 1, 3, 0, null, 0, null, 0, null, 0, null, 0, 0, null, null, passRatio);
		long num2 = _db.AddNode(flowId, "后续节点", 1, 0, _db.Uids("frank"), 2);
		long id = _engine.Start(new WfFlowInstance
		{
			FlowId = flowId,
			Title = "t",
			ApplyUser = "alice",
			ApplyUserId = _db.Uid("alice")
		});
		Assert.Equal(4, CountTasks(id, num, WfTaskStatus.Pending));
		_engine.Approve(GetTask(id, num, "bob").TaskId, "ok1", _db.Uid("bob"));
		Assert.Equal(num, GetInstance(id).CurrentNodeId);
		_engine.Approve(GetTask(id, num, "carol").TaskId, "ok2", _db.Uid("carol"));
		Assert.Equal(num2, GetInstance(id).CurrentNodeId);
		Assert.Equal(2, GetTask(id, num, "dave").Status);
		Assert.Equal(2, GetTask(id, num, "erin").Status);
		Assert.Equal(0, GetTask(id, num2, "frank").Status);
	}

	[Fact]
	public void 比例会签_一票否决_未达比例前驳回即整实例驳回()
	{
		long flowId = _db.AddDefinition("CS_VETO", "比例会签一票否决");
		WfTestDb db = _db;
		string approverId = $"{_db.Uids("bob")},{_db.Uids("carol")},{_db.Uids("dave")},{_db.Uids("erin")}";
		decimal? passRatio = 0.5m;
		long node = db.AddNode(flowId, "50%会签", 1, 0, approverId, 1, 3, 0, null, 0, null, 0, null, 0, null, 0, 0, null, null, passRatio);
		long node2 = _db.AddNode(flowId, "后续节点", 1, 0, _db.Uids("frank"), 2);
		long id = _engine.Start(new WfFlowInstance
		{
			FlowId = flowId,
			Title = "t",
			ApplyUser = "alice",
			ApplyUserId = _db.Uid("alice")
		});
		_engine.Approve(GetTask(id, node, "bob").TaskId, "同意", _db.Uid("bob"));
		_engine.Reject(GetTask(id, node, "carol").TaskId, "不同意", _db.Uid("carol"));
		Assert.Equal(2, GetInstance(id).Status);
		Assert.Equal(0, CountTasks(id, node, WfTaskStatus.Pending));
		Assert.False(_db.Db.Queryable<WfFlowTask>().Any((WfFlowTask t) => t.InstanceId == id && t.NodeId == node2));
	}

	[Fact]
	public void 比例容忍_驳回后仍可达标_继续等待且最终推进()
	{
		long flowId = _db.AddDefinition("CS_TOLERATE", "比例容忍");
		WfTestDb db = _db;
		string approverId = $"{_db.Uids("bob")},{_db.Uids("carol")},{_db.Uids("dave")},{_db.Uids("erin")}";
		decimal? passRatio = 0.5m;
		long num = db.AddNode(flowId, "50%会签-容忍", 1, 0, approverId, 1, 3, 0, null, 0, null, 0, null, 0, null, 0, 0, null, null, passRatio, 1);
		long value = _db.AddNode(flowId, "后续节点", 1, 0, _db.Uids("frank"), 2);
		long id = _engine.Start(new WfFlowInstance
		{
			FlowId = flowId,
			Title = "t",
			ApplyUser = "alice",
			ApplyUserId = _db.Uid("alice")
		});
		_engine.Reject(GetTask(id, num, "carol").TaskId, "我有异议", _db.Uid("carol"));
		WfFlowInstance instance = GetInstance(id);
		Assert.Equal(0, instance.Status);
		Assert.Equal(num, instance.CurrentNodeId);
		WfFlowTask task = GetTask(id, num, "carol");
		Assert.Equal(1, task.Status);
		Assert.Equal(2, task.Action);
		Assert.Equal(3, CountTasks(id, num, WfTaskStatus.Pending));
		_engine.Approve(GetTask(id, num, "bob").TaskId, "ok1", _db.Uid("bob"));
		Assert.Equal(num, GetInstance(id).CurrentNodeId);
		_engine.Approve(GetTask(id, num, "dave").TaskId, "ok2", _db.Uid("dave"));
		Assert.Equal(value, GetInstance(id).CurrentNodeId);
		Assert.Equal(2, GetTask(id, num, "erin").Status);
		Assert.Equal(2, GetTask(id, num, "carol").Action);
	}

	[Fact]
	public void 会签加签_新审批人纳入完成判定_未审完不推进()
	{
		long flowId = _db.AddDefinition("CS_ADDSIGN", "会签加签");
		long node1 = _db.AddNode(flowId, "会签节点", 1, 0, $"{_db.Uids("bob")},{_db.Uids("carol")},{_db.Uids("dave")}", 1, 1);
		long num = _db.AddNode(flowId, "后续节点", 1, 0, _db.Uids("erin"), 2);
		long id = _engine.Start(new WfFlowInstance
		{
			FlowId = flowId,
			Title = "t",
			ApplyUser = "alice",
			ApplyUserId = _db.Uid("alice")
		});
		_engine.Approve(GetTask(id, node1, "bob").TaskId, "ok1", _db.Uid("bob"));
		_engine.Approve(GetTask(id, node1, "carol").TaskId, "ok2", _db.Uid("carol"));
		_engine.AddSign(GetTask(id, node1, "dave").TaskId, new List<long> { _db.Uid("frank") }, "帮忙一起看", _db.Uid("dave"));
		Assert.Equal(0, GetTask(id, node1, "frank").Status);
		Assert.Equal(node1, GetInstance(id).CurrentNodeId);
		CustomException ex = Assert.Throws<CustomException>(() =>
		{
			_engine.AddSign(GetTask(id, node1, "dave").TaskId, new List<long> { _db.Uid("carol") }, "", _db.Uid("dave"));
		});
		Assert.Contains("加签人已在该节点审批人中", ex.Message);
		_engine.Approve(GetTask(id, node1, "dave").TaskId, "ok3", _db.Uid("dave"));
		Assert.Equal(node1, GetInstance(id).CurrentNodeId);
		Assert.Equal(0, GetTask(id, node1, "frank").Status);
		_engine.Approve(GetTask(id, node1, "frank").TaskId, "ok4", _db.Uid("frank"));
		Assert.Equal(num, GetInstance(id).CurrentNodeId);
		Assert.Equal(0, GetTask(id, num, "erin").Status);
	}

	[Fact]
	public void 会签驳回_策略回退上一节点_会签待办整体作废()
	{
		long flowId = _db.AddDefinition("CS_REJ_PREV", "会签回退上一节点");
		long num = _db.AddNode(flowId, "A审批", 1, 0, _db.Uids("bob"), 1);
		long node = _db.AddNode(flowId, "B会签", 1, 0, $"{_db.Uids("carol")},{_db.Uids("dave")},{_db.Uids("erin")}", 2, 1, 0, null, 0, null, 1);
		long nodeC = _db.AddNode(flowId, "C审批", 1, 0, _db.Uids("frank"), 3);
		long id = _engine.Start(new WfFlowInstance
		{
			FlowId = flowId,
			Title = "t",
			ApplyUser = "alice",
			ApplyUserId = _db.Uid("alice")
		});
		_engine.Approve(GetTask(id, num, "bob").TaskId, "同意", _db.Uid("bob"));
		Assert.Equal(3, CountTasks(id, node, WfTaskStatus.Pending));
		_engine.Reject(GetTask(id, node, "carol").TaskId, "退回上一步", _db.Uid("carol"));
		WfFlowInstance instance = GetInstance(id);
		Assert.Equal(0, instance.Status);
		Assert.Equal(num, instance.CurrentNodeId);
		Assert.Equal(0, GetTask(id, num, "bob").Status);
		Assert.Equal(0, CountTasks(id, node, WfTaskStatus.Pending));
		Assert.False(_db.Db.Queryable<WfFlowTask>().Any((WfFlowTask t) => t.InstanceId == id && t.NodeId == nodeC));
	}
}
