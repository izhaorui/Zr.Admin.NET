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
public class WfEngineAutoSkipDedupTests
{
	private readonly WfTestDb _db;

	private readonly WfEngineService _engine;

	public WfEngineAutoSkipDedupTests(WfTestDb db)
	{
		_db = db;
		_db.Ensure();
		_db.Clean();
		_db.EnsureUsers("applier");
		_engine = new WfEngineService(Mock.Of<ISysUserMsgService>(), Mock.Of<IWfWebhookService>(), Mock.Of<IWfAiService>(), Mock.Of<ISmsSender>(), Mock.Of<IEmailSendService>());
	}

	[Fact]
	public void 条件网关多入边汇聚同一审批空节点_只自动跳过一次()
	{
		long flowId = _db.AddDefinition("SKIP_DEDUP", "自动跳过幂等");
		long sourceNodeId = _db.AddNode(flowId, "条件网关", 4, 0, null, 1);
		long x = _db.AddNode(flowId, "审批人X", 1, 0, "", 2);
		_db.AddLink(flowId, sourceNodeId, x, "{\"field\":\"amount\",\"op\":3,\"value\":\"100\"}", 1);
		_db.AddLink(flowId, sourceNodeId, x, "{\"field\":\"amount\",\"op\":1,\"value\":\"100\"}", 2);
		long id = _engine.Start(new WfFlowInstance
		{
			FlowId = flowId,
			Title = "t",
			ApplyUser = "applier",
			ApplyUserId = _db.Uid("applier"),
			FormContent = "{\"amount\":\"200\"}"
		});
		List<WfFlowTask> list = (from t in _db.Db.Queryable<WfFlowTask>()
			where t.InstanceId == id && t.NodeId == x
			select t).ToList();
		Assert.Single(list);
		Assert.Equal(2, list[0].Status);
		List<WfFlowRecord> collection = (from r in _db.Db.Queryable<WfFlowRecord>()
			where r.InstanceId == id && r.NodeId == (long?)x && r.Action == 8
			select r).ToList();
		Assert.Single(collection);
	}

	[Fact]
	public void 普通条件选路_审批为空的节点_只自动跳过一次()
	{
		long flowId = _db.AddDefinition("SKIP_BASE", "自动跳过基线");
		long sourceNodeId = _db.AddNode(flowId, "条件网关", 4, 0, null, 1);
		long x = _db.AddNode(flowId, "审批人X", 1, 0, "", 2);
		_db.AddLink(flowId, sourceNodeId, x, "{\"field\":\"amount\",\"op\":3,\"value\":\"100\"}", 1);
		_db.AddLink(flowId, sourceNodeId, x, null, 2);
		long id = _engine.Start(new WfFlowInstance
		{
			FlowId = flowId,
			Title = "t",
			ApplyUser = "applier",
			ApplyUserId = _db.Uid("applier"),
			FormContent = "{\"amount\":\"200\"}"
		});
		List<WfFlowTask> list = (from t in _db.Db.Queryable<WfFlowTask>()
			where t.InstanceId == id && t.NodeId == x
			select t).ToList();
		Assert.Single(list);
		Assert.Equal(2, list[0].Status);
		List<WfFlowRecord> collection = (from r in _db.Db.Queryable<WfFlowRecord>()
			where r.InstanceId == id && r.NodeId == (long?)x && r.Action == 8
			select r).ToList();
		Assert.Single(collection);
	}
}
