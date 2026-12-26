using System.Linq;
using Moq;
using Newtonsoft.Json;
using Xunit;
using ZR.ServiceCore.Email;
using ZR.ServiceCore.Services;
using ZR.ServiceCore.Sms;
using ZR.Workflow.Model;
using ZR.Workflow.Service;
using ZR.Workflow.Service.IService;

namespace ZR.Tests;

[Collection("WfTests")]
public class WfEngineRejectRollbackScopeTests
{
	private readonly WfTestDb _db;

	private readonly WfEngineService _engine;

	public WfEngineRejectRollbackScopeTests(WfTestDb db)
	{
		_db = db;
		_db.Ensure();
		_db.Clean();
		_db.EnsureUsers("applier", "zhangsan", "lisi", "wangwu");
		_engine = new WfEngineService(Mock.Of<ISysUserMsgService>(), Mock.Of<IWfWebhookService>(), Mock.Of<IWfAiService>(), Mock.Of<ISmsSender>(), Mock.Of<IEmailSendService>());
	}

	private WfFlowTask GetTask(long instanceId, long nodeId, string assignee)
	{
		return (from t in _db.Db.Queryable<WfFlowTask>()
			where t.InstanceId == instanceId && t.NodeId == nodeId && t.Assignee == assignee
			orderby t.TaskId descending
			select t).First();
	}

	private WfFlowTask GetPendingTask(long instanceId, long nodeId, string assignee)
	{
		return (from t in _db.Db.Queryable<WfFlowTask>()
			where t.InstanceId == instanceId && t.NodeId == nodeId && t.Assignee == assignee && t.Status == 0
			orderby t.TaskId descending
			select t).First();
	}

	private WfFlowInstance GetInstance(long instanceId)
	{
		return _db.Db.Queryable<WfFlowInstance>().InSingle(instanceId);
	}

	private long[] ActiveNodeIds(long instanceId)
	{
		string currentNodeIds = GetInstance(instanceId).CurrentNodeIds;
		return string.IsNullOrWhiteSpace(currentNodeIds) ? new long[0] : (from x in JsonConvert.DeserializeObject<long[]>(currentNodeIds)
			orderby x
			select x).ToArray();
	}

	private long Start(long flowId)
	{
		return _engine.Start(new WfFlowInstance
		{
			FlowId = flowId,
			Title = "t",
			ApplyUser = "applier",
			ApplyUserId = _db.Uid("applier")
		});
	}

	[Fact]
	public void 回退到并行分支内节点_低NodeOrder兄弟分支待办一并作废_流程可走完()
	{
		long flowId = _db.AddDefinition("REJ_SIBLING", "回退-并行兄弟分支");
		long sourceNodeId = _db.AddNode(flowId, "分叉", 7, 0, _db.Uids("zhangsan"), 1);
		long nodeA = _db.AddNode(flowId, "分支A", 1, 0, _db.Uids("lisi"), 2);
		long num = _db.AddNode(flowId, "回退目标T", 1, 0, _db.Uids("zhangsan"), 3);
		long nodeB = _db.AddNode(flowId, "分支B", 1, 0, _db.Uids("wangwu"), 4, 0, 0, null, 0, null, 2, num);
		long num2 = _db.AddNode(flowId, "汇聚", 8, 0, _db.Uids("zhangsan"), 5);
		long targetNodeId = _db.AddNode(flowId, "抄送", 2, 0, _db.Uids("zhangsan"), 6);
		_db.AddLink(flowId, sourceNodeId, nodeA);
		_db.AddLink(flowId, sourceNodeId, num);
		_db.AddLink(flowId, num, nodeB);
		_db.AddLink(flowId, nodeA, num2);
		_db.AddLink(flowId, nodeB, num2);
		_db.AddLink(flowId, num2, targetNodeId);
		long id = Start(flowId);
		Assert.Equal(0, GetTask(id, nodeA, "lisi").Status);
		Assert.Equal(0, GetTask(id, num, "zhangsan").Status);
		_engine.Approve(GetTask(id, num, "zhangsan").TaskId, "ok", _db.Uid("zhangsan"));
		Assert.Equal(0, GetTask(id, nodeB, "wangwu").Status);
		Assert.Equal(new long[2] { nodeA, nodeB }.OrderBy((long x) => x).ToArray(), ActiveNodeIds(id));
		_engine.Reject(GetTask(id, nodeB, "wangwu").TaskId, "打回", _db.Uid("wangwu"));
		WfFlowInstance instance = GetInstance(id);
		Assert.Equal(0, instance.Status);
		Assert.Equal(new long[1] { num }, ActiveNodeIds(id));
		Assert.Equal(2, GetTask(id, nodeA, "lisi").Status);
		Assert.False(_db.Db.Queryable<WfFlowTask>().Any((WfFlowTask t) => t.InstanceId == id && t.NodeId == nodeA && t.Status == 0));
		Assert.False(_db.Db.Queryable<WfFlowTask>().Any((WfFlowTask t) => t.InstanceId == id && t.NodeId == nodeB && t.Status == 0));
		_engine.Approve(GetPendingTask(id, num, "zhangsan").TaskId, "ok", _db.Uid("zhangsan"));
		_engine.Approve(GetPendingTask(id, nodeB, "wangwu").TaskId, "ok", _db.Uid("wangwu"));
		Assert.Equal(1, GetInstance(id).Status);
	}

	[Fact]
	public void 回退到并行分组内节点_目标节点重新生成待办()
	{
		long flowId = _db.AddDefinition("REJ_PGROUP", "回退-并行分组");
		long sourceNodeId = _db.AddNode(flowId, "分叉", 7, 0, _db.Uids("zhangsan"), 1);
		long p1 = _db.AddNode(flowId, "并行1", 1, 0, _db.Uids("lisi"), 2, 0, 1);
		long p2 = _db.AddNode(flowId, "并行2", 1, 0, _db.Uids("wangwu"), 3, 0, 1);
		long num = _db.AddNode(flowId, "汇聚", 8, 0, _db.Uids("zhangsan"), 4);
		long num2 = _db.AddNode(flowId, "终审", 1, 0, _db.Uids("zhangsan"), 5);
		_db.AddLink(flowId, sourceNodeId, p1);
		_db.AddLink(flowId, sourceNodeId, p2);
		_db.AddLink(flowId, p1, num);
		_db.AddLink(flowId, p2, num);
		_db.AddLink(flowId, num, num2);
		long instanceId = Start(flowId);
		(from n in _db.Db.Updateable<WfFlowNode>().SetColumns((WfFlowNode n) => new WfFlowNode
			{
				RejectStrategy = 2,
				RejectTargetNodeId = p2
			})
			where n.NodeId == p1
			select n).ExecuteCommand();
		_engine.Reject(GetTask(instanceId, p1, "lisi").TaskId, "打回", _db.Uid("lisi"));
		WfFlowInstance instance = GetInstance(instanceId);
		Assert.Equal(0, instance.Status);
		Assert.Equal(new long[1] { p2 }, ActiveNodeIds(instanceId));
		Assert.Equal(0, GetPendingTask(instanceId, p2, "wangwu").Status);
		_engine.Approve(GetPendingTask(instanceId, p2, "wangwu").TaskId, "ok", _db.Uid("wangwu"));
		Assert.Equal(0, GetPendingTask(instanceId, num2, "zhangsan").Status);
		_engine.Approve(GetPendingTask(instanceId, num2, "zhangsan").TaskId, "ok", _db.Uid("zhangsan"));
		Assert.Equal(1, GetInstance(instanceId).Status);
	}

	[Fact]
	public void 驳回发起人_终态清空当前节点指针()
	{
		long flowId = _db.AddDefinition("REJ_APPLY", "驳回发起人");
		long num = _db.AddNode(flowId, "A审批", 1, 0, _db.Uids("zhangsan"), 1);
		long num2 = _db.AddNode(flowId, "B审批", 1, 0, _db.Uids("lisi"), 2);
		_db.AddLink(flowId, num, num2);
		long id = Start(flowId);
		_engine.Approve(GetTask(id, num, "zhangsan").TaskId, "ok", _db.Uid("zhangsan"));
		_engine.Reject(GetTask(id, num2, "lisi").TaskId, "驳回", _db.Uid("lisi"), 0);
		WfFlowInstance instance = GetInstance(id);
		Assert.Equal(2, instance.Status);
		Assert.Null(instance.CurrentNodeId);
		Assert.True(string.IsNullOrWhiteSpace(instance.CurrentNodeIds));
		WfFlowTask task = GetTask(id, num2, "lisi");
		Assert.Equal(1, task.Status);
		Assert.Equal(2, task.Action);
		Assert.False(_db.Db.Queryable<WfFlowTask>().Any((WfFlowTask t) => t.InstanceId == id && t.Status == 0));
	}

	[Fact]
	public void 撤回_终态清空当前节点指针()
	{
		long flowId = _db.AddDefinition("WD_APPLY", "撤回");
		_db.AddNode(flowId, "A审批", 1, 0, _db.Uids("zhangsan"), 1);
		long instanceId = Start(flowId);
		_engine.Withdraw(instanceId, _db.Uid("applier"));
		WfFlowInstance instance = GetInstance(instanceId);
		Assert.Equal(3, instance.Status);
		Assert.Null(instance.CurrentNodeId);
		Assert.True(string.IsNullOrWhiteSpace(instance.CurrentNodeIds));
	}
}
