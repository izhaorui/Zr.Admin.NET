using System.Linq;
using System.Threading.Tasks;
using Infrastructure;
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
public class WfEngineAdminOpsTests
{
	private readonly WfTestDb _db;

	private readonly WfEngineService _engine;

	public WfEngineAdminOpsTests(WfTestDb db)
	{
		_db = db;
		_db.Ensure();
		_db.Clean();
		_db.EnsureUsers("alice", "zhangsan", "lisi", "wangwu", "admin");
		_engine = new WfEngineService(Mock.Of<ISysUserMsgService>(), Mock.Of<IWfWebhookService>(), Mock.Of<IWfAiService>(), Mock.Of<ISmsSender>(), Mock.Of<IEmailSendService>());
	}

	private long BuildTwoStepFlow(out long node1, out long node2)
	{
		long num = _db.AddDefinition("ADMINOPS", "管理员运维");
		node1 = _db.AddNode(num, "一级", 1, 0, _db.Uids("zhangsan"), 1);
		node2 = _db.AddNode(num, "二级", 1, 0, _db.Uids("lisi"), 2);
		_db.AddLink(num, node1, node2);
		return num;
	}

	private (long id, long node1) StartRunning()
	{
		BuildTwoStepFlow(out var node1, out var _);
		long flowId = (from n in _db.Db.Queryable<WfFlowNode>()
			where n.NodeId == node1
			select n.FlowId).First();
		long item = _engine.Start(new WfFlowInstance
		{
			FlowId = flowId,
			Title = "t",
			ApplyUser = "alice",
			ApplyUserId = _db.Uid("alice")
		});
		return (id: item, node1: node1);
	}

	private WfFlowTask GetTask(long instanceId, long nodeId, string assignee)
	{
		return _db.Db.Queryable<WfFlowTask>().First((WfFlowTask t) => t.InstanceId == instanceId && t.NodeId == nodeId && t.Assignee == assignee);
	}

	[Fact]
	public async Task AdminTerminate_运行中实例_置终止且待办跳过()
	{
		var (id, node1) = StartRunning();
		await _engine.AdminTerminate(id, _db.Uid("admin"), "违规");
		WfFlowInstance saved = _db.Db.Queryable<WfFlowInstance>().InSingle(id);
		Assert.Equal(5, saved.Status);
		Assert.Equal(2, GetTask(id, node1, "zhangsan").Status);
		WfFlowRecord rec = _db.Db.Queryable<WfFlowRecord>().First((WfFlowRecord r) => r.InstanceId == id && r.Action == 13);
		Assert.NotNull(rec);
		Assert.Equal("违规", rec.Opinion);
	}

	[Fact]
	public async Task AdminTerminate_已终止实例_抛不可重复操作()
	{
		var (id, _) = StartRunning();
		await _engine.AdminTerminate(id, _db.Uid("admin"), "x");
		Assert.Contains("已终止", (await Assert.ThrowsAsync<CustomException>(() => _engine.AdminTerminate(id, _db.Uid("admin"), "x2"))).Message);
	}

	[Fact]
	public async Task AdminSuspend_运行中_置挂起()
	{
		var (id, _) = StartRunning();
		await _engine.AdminSuspend(id, _db.Uid("admin"), "暂停");
		Assert.Equal(4, _db.Db.Queryable<WfFlowInstance>().InSingle(id).Status);
	}

	[Fact]
	public async Task AdminResume_挂起后_恢复运行中()
	{
		var (id, _) = StartRunning();
		await _engine.AdminSuspend(id, _db.Uid("admin"), "暂停");
		await _engine.AdminResume(id, _db.Uid("admin"), "继续");
		Assert.Equal(0, _db.Db.Queryable<WfFlowInstance>().InSingle(id).Status);
	}

	[Fact]
	public async Task AdminResume_非挂起_抛仅被挂起可恢复()
	{
		var (id, _) = StartRunning();
		Assert.Contains("仅被挂起", (await Assert.ThrowsAsync<CustomException>(() => _engine.AdminResume(id, _db.Uid("admin"), "x"))).Message);
	}

	[Fact]
	public async Task AdminReassign_节点待办_改派给目标用户()
	{
		var (id, node1) = StartRunning();
		await _engine.AdminReassign(id, node1, _db.Uid("wangwu"), _db.Uid("admin"), "换人");
		WfFlowTask t = _db.Db.Queryable<WfFlowTask>().First((WfFlowTask x) => x.InstanceId == id && x.NodeId == node1);
		Assert.Equal(_db.Uid("wangwu"), t.AssigneeId);
		Assert.Equal("wangwu", t.Assignee);
		WfFlowRecord rec = _db.Db.Queryable<WfFlowRecord>().First((WfFlowRecord r) => r.InstanceId == id && r.Action == 14);
		Assert.NotNull(rec);
	}

	[Fact]
	public async Task AdminReassign_节点无未完成任务_抛无可改派()
	{
		var (id, node1) = StartRunning();
		long flowId = _db.Db.Queryable<WfFlowNode>().Where((WfFlowNode n) => n.NodeId == node1).Select((WfFlowNode n) => n.FlowId).First();
		long node2 = _db.Db.Queryable<WfFlowNode>().Where((WfFlowNode n) => n.FlowId == flowId && n.NodeId != node1).Select((WfFlowNode n) => n.NodeId).First();
		Assert.Contains("无可改派", (await Assert.ThrowsAsync<CustomException>(() => _engine.AdminReassign(id, node2, _db.Uid("wangwu"), _db.Uid("admin"), "x"))).Message);
	}

	[Fact]
	public async Task AdminJump_跳到后续节点_原待办跳过且目标节点生成待办()
	{
		(long, long) tuple = StartRunning();
		long id = tuple.Item1;
		long node1 = tuple.Item2;
		long flowId = (from n in _db.Db.Queryable<WfFlowNode>()
			where n.NodeId == node1
			select n.FlowId).First();
		long node2 = (from n in _db.Db.Queryable<WfFlowNode>()
			where n.FlowId == flowId && n.NodeOrder == 2
			select n.NodeId).First();
		await _engine.AdminJump(id, node2, _db.Uid("admin"), "跳过一级");
		Assert.Equal(2, GetTask(id, node1, "zhangsan").Status);
		WfFlowTask t2 = _db.Db.Queryable<WfFlowTask>().First((WfFlowTask x) => x.InstanceId == id && x.NodeId == node2 && x.Assignee == "lisi");
		Assert.Equal(0, t2.Status);
		WfFlowRecord rec = _db.Db.Queryable<WfFlowRecord>().First((WfFlowRecord r) => r.InstanceId == id && r.Action == 15);
		Assert.NotNull(rec);
	}

	[Fact]
	public async Task AdminJump_目标节点不存在_抛跳转目标节点不存在()
	{
		var (id, node1) = StartRunning();
		Assert.Contains("跳转目标节点不存在", (await Assert.ThrowsAsync<CustomException>(() => _engine.AdminJump(id, node1 + 999999, _db.Uid("admin"), "x"))).Message);
	}

	[Fact]
	public async Task AdminJump_跳到条件网关_顺延到后续审批节点生成待办()
	{
		long flowId = _db.AddDefinition("JUMP_COND", "跳转-条件网关");
		long nodeA = _db.AddNode(flowId, "一级", 1, 0, _db.Uids("zhangsan"), 1);
		long cond = _db.AddNode(flowId, "条件", 4, 0, _db.Uids("zhangsan"), 2);
		long nodeB = _db.AddNode(flowId, "二级", 1, 0, _db.Uids("lisi"), 3);
		_db.AddLink(flowId, nodeA, cond);
		_db.AddLink(flowId, cond, nodeB);
		long id = _engine.Start(new WfFlowInstance
		{
			FlowId = flowId,
			Title = "t",
			ApplyUser = "alice",
			ApplyUserId = _db.Uid("alice")
		});
		await _engine.AdminJump(id, cond, _db.Uid("admin"), "跳到条件网关");
		Assert.Equal(2, GetTask(id, nodeA, "zhangsan").Status);
		Assert.Null((from t in _db.Db.Queryable<WfFlowTask>()
			where t.InstanceId == id && t.NodeId == cond
			select t).ToList().FirstOrDefault());
		WfFlowTask tB = (from x in _db.Db.Queryable<WfFlowTask>()
			where x.InstanceId == id && x.NodeId == nodeB && x.Assignee == "lisi"
			select x).ToList().FirstOrDefault();
		Assert.NotNull(tB);
		Assert.Equal(0, tB.Status);
	}

	[Fact]
	public async Task AdminJump_跳到并行分叉网关_fork出全部分支待办()
	{
		long flowId = _db.AddDefinition("JUMP_FORK", "跳转-并行分叉");
		long nodeA = _db.AddNode(flowId, "一级", 1, 0, _db.Uids("zhangsan"), 1);
		long fork = _db.AddNode(flowId, "分叉", 7, 0, _db.Uids("zhangsan"), 2);
		long nodeB = _db.AddNode(flowId, "分支B", 1, 0, _db.Uids("lisi"), 3);
		long nodeC = _db.AddNode(flowId, "分支C", 1, 0, _db.Uids("wangwu"), 4);
		_db.AddLink(flowId, nodeA, fork);
		_db.AddLink(flowId, fork, nodeB);
		_db.AddLink(flowId, fork, nodeC);
		long id = _engine.Start(new WfFlowInstance
		{
			FlowId = flowId,
			Title = "t",
			ApplyUser = "alice",
			ApplyUserId = _db.Uid("alice")
		});
		await _engine.AdminJump(id, fork, _db.Uid("admin"), "跳到分叉");
		Assert.Equal(2, GetTask(id, nodeA, "zhangsan").Status);
		Assert.Null((from t in _db.Db.Queryable<WfFlowTask>()
			where t.InstanceId == id && t.NodeId == fork
			select t).ToList().FirstOrDefault());
		Assert.Equal(0, _db.Db.Queryable<WfFlowTask>().First((WfFlowTask t) => t.InstanceId == id && t.NodeId == nodeB && t.Assignee == "lisi").Status);
		Assert.Equal(0, _db.Db.Queryable<WfFlowTask>().First((WfFlowTask t) => t.InstanceId == id && t.NodeId == nodeC && t.Assignee == "wangwu").Status);
	}

	[Fact]
	public async Task AdminJump_跳到抄送节点_生成抄送并顺延到后续待办()
	{
		long flowId = _db.AddDefinition("JUMP_CC", "跳转-抄送");
		long nodeA = _db.AddNode(flowId, "一级", 1, 0, _db.Uids("zhangsan"), 1);
		long cc = _db.AddNode(flowId, "抄送", 2, 0, _db.Uids("lisi"), 2);
		long nodeB = _db.AddNode(flowId, "二级", 1, 0, _db.Uids("wangwu"), 3);
		_db.AddLink(flowId, nodeA, cc);
		_db.AddLink(flowId, cc, nodeB);
		long id = _engine.Start(new WfFlowInstance
		{
			FlowId = flowId,
			Title = "t",
			ApplyUser = "alice",
			ApplyUserId = _db.Uid("alice")
		});
		await _engine.AdminJump(id, cc, _db.Uid("admin"), "跳到抄送");
		Assert.Equal(2, GetTask(id, nodeA, "zhangsan").Status);
		WfFlowTask ccTask = (from t in _db.Db.Queryable<WfFlowTask>()
			where t.InstanceId == id && t.NodeId == cc
			select t).ToList().FirstOrDefault();
		Assert.NotNull(ccTask);
		Assert.Equal(2, ccTask.Status);
		Assert.Equal(0, _db.Db.Queryable<WfFlowTask>().First((WfFlowTask t) => t.InstanceId == id && t.NodeId == nodeB && t.Assignee == "wangwu").Status);
	}

	[Fact]
	public async Task AdminJump_跳到结束节点_流程直接结束()
	{
		long flowId = _db.AddDefinition("JUMP_END", "跳转-结束");
		long nodeA = _db.AddNode(flowId, "一级", 1, 0, _db.Uids("zhangsan"), 1);
		long end = _db.AddNode(flowId, "结束", 3, 0, _db.Uids("zhangsan"), 2);
		_db.AddLink(flowId, nodeA, end);
		long id = _engine.Start(new WfFlowInstance
		{
			FlowId = flowId,
			Title = "t",
			ApplyUser = "alice",
			ApplyUserId = _db.Uid("alice")
		});
		await _engine.AdminJump(id, end, _db.Uid("admin"), "跳到结束");
		Assert.Equal(2, GetTask(id, nodeA, "zhangsan").Status);
		Assert.Null((from t in _db.Db.Queryable<WfFlowTask>()
			where t.InstanceId == id && t.NodeId == end
			select t).ToList().FirstOrDefault());
		Assert.Equal(1, _db.Db.Queryable<WfFlowInstance>().InSingle(id).Status);
	}

	[Fact]
	public async Task AdminJump_并行态跳转_清空旧活动集只留目标节点()
	{
		long flowId = _db.AddDefinition("JUMP_PARALLEL", "跳转-并行态");
		long fork = _db.AddNode(flowId, "分叉", 7, 0, _db.Uids("zhangsan"), 1);
		long nodeB = _db.AddNode(flowId, "分支B", 1, 0, _db.Uids("lisi"), 2);
		long nodeC = _db.AddNode(flowId, "分支C", 1, 0, _db.Uids("wangwu"), 3);
		long join = _db.AddNode(flowId, "汇聚", 8, 0, _db.Uids("zhangsan"), 4);
		long nodeD = _db.AddNode(flowId, "二级", 1, 0, _db.Uids("admin"), 5);
		_db.AddLink(flowId, fork, nodeB);
		_db.AddLink(flowId, fork, nodeC);
		_db.AddLink(flowId, nodeB, join);
		_db.AddLink(flowId, nodeC, join);
		_db.AddLink(flowId, join, nodeD);
		long id = _engine.Start(new WfFlowInstance
		{
			FlowId = flowId,
			Title = "t",
			ApplyUser = "alice",
			ApplyUserId = _db.Uid("alice")
		});
		WfFlowInstance before = _db.Db.Queryable<WfFlowInstance>().InSingle(id);
		Assert.Equal(actual: (from x in JsonConvert.DeserializeObject<long[]>(before.CurrentNodeIds)
			orderby x
			select x).ToArray(), expected: new long[2] { nodeB, nodeC }.OrderBy((long x) => x).ToArray());
		await _engine.AdminJump(id, nodeD, _db.Uid("admin"), "跳过并行分支");
		Assert.Equal(2, GetTask(id, nodeB, "lisi").Status);
		Assert.Equal(2, GetTask(id, nodeC, "wangwu").Status);
		Assert.Equal(0, _db.Db.Queryable<WfFlowTask>().First((WfFlowTask t) => t.InstanceId == id && t.NodeId == nodeD && t.Assignee == "admin").Status);
		WfFlowInstance after = _db.Db.Queryable<WfFlowInstance>().InSingle(id);
		Assert.Equal(actual: (from x in JsonConvert.DeserializeObject<long[]>(after.CurrentNodeIds)
			orderby x
			select x).ToArray(), expected: new long[1] { nodeD });
		Assert.Equal(nodeD, after.CurrentNodeId);
	}

	[Fact]
	public async Task AdminJump_跳转并行分组节点_只激活目标分支不整组重新fork()
	{
		long flowId = _db.AddDefinition("JUMP_PGROUP", "跳转-并行分组");
		long fork = _db.AddNode(flowId, "分叉", 7, 0, _db.Uids("zhangsan"), 1);
		long p1 = _db.AddNode(flowId, "并行1", 1, 0, _db.Uids("lisi"), 2, 0, 1);
		long p2 = _db.AddNode(flowId, "并行2", 1, 0, _db.Uids("wangwu"), 3, 0, 1);
		long join = _db.AddNode(flowId, "并行汇聚", 8, 0, _db.Uids("zhangsan"), 4);
		long cc = _db.AddNode(flowId, "抄送1", 2, 0, _db.Uids("admin"), 5);
		_db.AddLink(flowId, fork, p1);
		_db.AddLink(flowId, fork, p2);
		_db.AddLink(flowId, p1, join);
		_db.AddLink(flowId, p2, join);
		_db.AddLink(flowId, join, cc);
		long id = _engine.Start(new WfFlowInstance
		{
			FlowId = flowId,
			Title = "t",
			ApplyUser = "alice",
			ApplyUserId = _db.Uid("alice")
		});
		Assert.Equal(0, GetTask(id, p1, "lisi").Status);
		Assert.Equal(0, GetTask(id, p2, "wangwu").Status);
		await _engine.AdminJump(id, p1, _db.Uid("admin"), "重走并行1");
		Assert.Equal(0, _db.Db.Queryable<WfFlowTask>().First((WfFlowTask t) => t.InstanceId == id && t.NodeId == p1 && t.Assignee == "lisi" && t.Status == 0).Status);
		Assert.False(_db.Db.Queryable<WfFlowTask>().Any((WfFlowTask t) => t.InstanceId == id && t.NodeId == p2 && t.Status == 0));
		WfFlowInstance inst = _db.Db.Queryable<WfFlowInstance>().InSingle(id);
		Assert.Equal(0, inst.Status);
		Assert.Equal(actual: (from x in JsonConvert.DeserializeObject<long[]>(inst.CurrentNodeIds)
			orderby x
			select x).ToArray(), expected: new long[1] { p1 });
		Assert.Equal(p1, inst.CurrentNodeId);
		WfFlowTask p1Task = _db.Db.Queryable<WfFlowTask>().First((WfFlowTask t) => t.InstanceId == id && t.NodeId == p1 && t.Assignee == "lisi" && t.Status == 0);
		_engine.Approve(p1Task.TaskId, "ok", _db.Uid("lisi"));
		WfFlowInstance done = _db.Db.Queryable<WfFlowInstance>().InSingle(id);
		Assert.Equal(1, done.Status);
		WfFlowTask ccTask = _db.Db.Queryable<WfFlowTask>().First((WfFlowTask t) => t.InstanceId == id && t.NodeId == cc);
		Assert.Equal(2, ccTask.Status);
	}

	[Fact]
	public async Task AdminJump_挂起态跳转_持久化恢复为审批中()
	{
		var (id, node1) = StartRunning();
		await _engine.AdminSuspend(id, _db.Uid("admin"), "暂停");
		long flowId = (from n in _db.Db.Queryable<WfFlowNode>()
			where n.NodeId == node1
			select n.FlowId).First();
		long node2 = (from n in _db.Db.Queryable<WfFlowNode>()
			where n.FlowId == flowId && n.NodeOrder == 2
			select n.NodeId).First();
		await _engine.AdminJump(id, node2, _db.Uid("admin"), "挂起后跳转");
		WfFlowInstance saved = _db.Db.Queryable<WfFlowInstance>().InSingle(id);
		Assert.Equal(0, saved.Status);
		Assert.Equal(0, _db.Db.Queryable<WfFlowTask>().First((WfFlowTask t) => t.InstanceId == id && t.NodeId == node2 && t.Assignee == "lisi").Status);
	}
}
