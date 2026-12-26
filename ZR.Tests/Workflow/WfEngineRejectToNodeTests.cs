using System;
using System.Collections.Generic;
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
public class WfEngineRejectToNodeTests
{
	private readonly WfTestDb _db;

	private readonly WfEngineService _engine;

	public WfEngineRejectToNodeTests(WfTestDb db)
	{
		_db = db;
		_db.Ensure();
		_db.Clean();
		_db.EnsureUsers("alice", "zhangsan", "lisi", "wangwu", "zhaoliu");
		_engine = new WfEngineService(Mock.Of<ISysUserMsgService>(), Mock.Of<IWfWebhookService>(), Mock.Of<IWfAiService>(), Mock.Of<ISmsSender>(), Mock.Of<IEmailSendService>());
	}

	private WfFlowTask GetTask(long instanceId, long nodeId, string user)
	{
		return (from t in _db.Db.Queryable<WfFlowTask>()
			where t.InstanceId == instanceId && t.NodeId == nodeId && t.Assignee == user
			orderby t.TaskId descending
			select t).First();
	}

	private WfFlowInstance GetInstance(long instanceId)
	{
		return _db.Db.Queryable<WfFlowInstance>().InSingle(instanceId);
	}

	private long Start(long flowId)
	{
		return _engine.Start(new WfFlowInstance
		{
			FlowId = flowId,
			Title = "t",
			ApplyUser = "alice",
			ApplyUserId = _db.Uid("alice")
		});
	}

	[Fact]
	public void 策略2_跨步回退到更早节点_而非仅上一节点()
	{
		long flowId = _db.AddDefinition("REJANY", "驳回到任一节点");
		long num = _db.AddNode(flowId, "A审批", 1, 0, _db.Uids("zhangsan"), 1);
		long nodeB = _db.AddNode(flowId, "B审批", 1, 0, _db.Uids("lisi"), 2);
		long nodeId = _db.AddNode(flowId, "C审批", 1, 0, _db.Uids("wangwu"), 3);
		long nodeD = _db.AddNode(flowId, "D审批", 1, 0, _db.Uids("zhaoliu"), 4, 0, 0, null, 0, null, 2, num);
		long id = Start(flowId);
		_engine.Approve(GetTask(id, num, "zhangsan").TaskId, "同意", _db.Uid("zhangsan"));
		_engine.Approve(GetTask(id, nodeB, "lisi").TaskId, "同意", _db.Uid("lisi"));
		_engine.Approve(GetTask(id, nodeId, "wangwu").TaskId, "同意", _db.Uid("wangwu"));
		Assert.Equal(nodeD, GetInstance(id).CurrentNodeId);
		_engine.Reject(GetTask(id, nodeD, "zhaoliu").TaskId, "打回重做", _db.Uid("zhaoliu"));
		WfFlowInstance instance = GetInstance(id);
		Assert.Equal(0, instance.Status);
		Assert.Equal(num, instance.CurrentNodeId);
		Assert.Equal(0, GetTask(id, num, "zhangsan").Status);
		Assert.DoesNotContain((IEnumerable<WfFlowTask>)(from t in _db.Db.Queryable<WfFlowTask>()
			where t.InstanceId == id && t.NodeId == nodeB
			select t).ToList(), (Predicate<WfFlowTask>)((WfFlowTask t) => t.Status == 0));
		Assert.DoesNotContain((IEnumerable<WfFlowTask>)(from t in _db.Db.Queryable<WfFlowTask>()
			where t.InstanceId == id && t.NodeId == nodeD
			select t).ToList(), (Predicate<WfFlowTask>)((WfFlowTask t) => t.Status == 0));
		_engine.Approve(GetTask(id, num, "zhangsan").TaskId, "同意", _db.Uid("zhangsan"));
		Assert.Equal(nodeB, GetInstance(id).CurrentNodeId);
		_engine.Approve(GetTask(id, nodeB, "lisi").TaskId, "同意", _db.Uid("lisi"));
		_engine.Approve(GetTask(id, nodeId, "wangwu").TaskId, "同意", _db.Uid("wangwu"));
		_engine.Approve(GetTask(id, nodeD, "zhaoliu").TaskId, "同意", _db.Uid("zhaoliu"));
		Assert.Equal(1, GetInstance(id).Status);
	}

	[Fact]
	public void 策略2_目标不存在_退化为驳回发起人()
	{
		long flowId = _db.AddDefinition("REJGHOST", "驳回目标悬空");
		long nodeId = _db.AddNode(flowId, "A审批", 1, 0, _db.Uids("zhangsan"), 1);
		long num = _db.AddNode(flowId, "B审批", 1, 0, _db.Uids("lisi"), 2, 0, 0, null, 0, null, 2, 999999L);
		long instanceId = Start(flowId);
		_engine.Approve(GetTask(instanceId, nodeId, "zhangsan").TaskId, "同意", _db.Uid("zhangsan"));
		Assert.Equal(num, GetInstance(instanceId).CurrentNodeId);
		_engine.Reject(GetTask(instanceId, num, "lisi").TaskId, "驳回", _db.Uid("lisi"));
		Assert.Equal(2, GetInstance(instanceId).Status);
	}

	[Fact]
	public void 策略2_目标为自身_退化为驳回发起人()
	{
		long flowId = _db.AddDefinition("REJSELF", "驳回目标为自身");
		long nodeId = _db.AddNode(flowId, "A审批", 1, 0, _db.Uids("zhangsan"), 1);
		long nodeB = _db.AddNode(flowId, "B审批", 1, 0, _db.Uids("lisi"), 2);
		(from n in _db.Db.Updateable<WfFlowNode>().SetColumns((WfFlowNode n) => new WfFlowNode
			{
				RejectStrategy = 2,
				RejectTargetNodeId = nodeB
			})
			where n.NodeId == nodeB
			select n).ExecuteCommand();
		long instanceId = Start(flowId);
		_engine.Approve(GetTask(instanceId, nodeId, "zhangsan").TaskId, "同意", _db.Uid("zhangsan"));
		_engine.Reject(GetTask(instanceId, nodeB, "lisi").TaskId, "驳回", _db.Uid("lisi"));
		Assert.Equal(2, GetInstance(instanceId).Status);
	}

	[Fact]
	public void 策略2_目标非审批节点_退化为驳回发起人()
	{
		long flowId = _db.AddDefinition("REJCC", "驳回目标非审批");
		long nodeId = _db.AddNode(flowId, "A审批", 1, 0, _db.Uids("zhangsan"), 1);
		long value = _db.AddNode(flowId, "抄送", 2, 0, _db.Uids("wangwu"), 3);
		long nodeId2 = _db.AddNode(flowId, "B审批", 1, 0, _db.Uids("lisi"), 2, 0, 0, null, 0, null, 2, value);
		long instanceId = Start(flowId);
		_engine.Approve(GetTask(instanceId, nodeId, "zhangsan").TaskId, "同意", _db.Uid("zhangsan"));
		_engine.Reject(GetTask(instanceId, nodeId2, "lisi").TaskId, "驳回", _db.Uid("lisi"));
		Assert.Equal(2, GetInstance(instanceId).Status);
	}

	[Fact]
	public void 超时自动驳回_策略2_回退到目标节点而非终止()
	{
		long flowId = _db.AddDefinition("REJTO", "超时驳回回退");
		long num = _db.AddNode(flowId, "A审批", 1, 0, _db.Uids("zhangsan"), 1);
		long num2 = _db.AddNode(flowId, "B审批", 1, 0, _db.Uids("lisi"), 2, 0, 0, null, 0, null, 2, num, 0, null, 1, 2);
		long instanceId = Start(flowId);
		_engine.Approve(GetTask(instanceId, num, "zhangsan").TaskId, "同意", _db.Uid("zhangsan"));
		Assert.Equal(num2, GetInstance(instanceId).CurrentNodeId);
		WfFlowTask task = GetTask(instanceId, num2, "lisi");
		task.ArriveTime = DateTime.Now.AddHours(-2.0);
		task.DeadlineTime = DateTime.Now.AddHours(-1.0);
		_db.Db.Updateable(task).ExecuteCommand();
		_engine.ProcessTimeoutTasks();
		WfFlowInstance instance = GetInstance(instanceId);
		Assert.Equal(0, instance.Status);
		Assert.Equal(num, instance.CurrentNodeId);
		Assert.Equal(0, GetTask(instanceId, num, "zhangsan").Status);
	}
}
