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
public class WfEngineParallelGroupActiveTests
{
	private readonly WfTestDb _db;

	private readonly WfEngineService _engine;

	public WfEngineParallelGroupActiveTests(WfTestDb db)
	{
		_db = db;
		_db.Ensure();
		_db.Clean();
		_db.EnsureUsers("applier", "zhangsan", "lisi", "wangwu");
		_engine = new WfEngineService(Mock.Of<ISysUserMsgService>(), Mock.Of<IWfWebhookService>(), Mock.Of<IWfAiService>(), Mock.Of<ISmsSender>(), Mock.Of<IEmailSendService>());
	}

	[Fact]
	public void 并行分组fork后_活动集包含全部组内成员()
	{
		long flowId = _db.AddDefinition("PG_ACTIVE", "并行分组-活动集即真相");
		long sourceNodeId = _db.AddNode(flowId, "分叉", 7, 0, _db.Uids("zhangsan"), 1);
		long num = _db.AddNode(flowId, "并行1", 1, 0, _db.Uids("lisi"), 2, 0, 1);
		long num2 = _db.AddNode(flowId, "并行2", 1, 0, _db.Uids("wangwu"), 3, 0, 1);
		long num3 = _db.AddNode(flowId, "汇聚", 8, 0, _db.Uids("zhangsan"), 4);
		long targetNodeId = _db.AddNode(flowId, "抄送", 2, 0, _db.Uids("zhangsan"), 5);
		_db.AddLink(flowId, sourceNodeId, num);
		_db.AddLink(flowId, sourceNodeId, num2);
		_db.AddLink(flowId, num, num3);
		_db.AddLink(flowId, num2, num3);
		_db.AddLink(flowId, num3, targetNodeId);
		long num4 = _engine.Start(new WfFlowInstance
		{
			FlowId = flowId,
			Title = "t",
			ApplyUser = "applier",
			ApplyUserId = _db.Uid("applier")
		});
		Assert.Equal(0, GetTask(num4, num, "lisi").Status);
		Assert.Equal(0, GetTask(num4, num2, "wangwu").Status);
		WfFlowInstance wfFlowInstance = _db.Db.Queryable<WfFlowInstance>().InSingle(num4);
		long[] actual = (from x in JsonConvert.DeserializeObject<long[]>(wfFlowInstance.CurrentNodeIds)
			orderby x
			select x).ToArray();
		Assert.Equal(new long[2] { num, num2 }, actual);
		_engine.Approve(GetTask(num4, num, "lisi").TaskId, "ok", _db.Uid("lisi"));
		_engine.Approve(GetTask(num4, num2, "wangwu").TaskId, "ok", _db.Uid("wangwu"));
		WfFlowInstance wfFlowInstance2 = _db.Db.Queryable<WfFlowInstance>().InSingle(num4);
		Assert.Equal(1, wfFlowInstance2.Status);
		Assert.Null(wfFlowInstance2.CurrentNodeIds);
	}

	private WfFlowTask GetTask(long instanceId, long nodeId, string assignee)
	{
		return _db.Db.Queryable<WfFlowTask>().First((WfFlowTask t) => t.InstanceId == instanceId && t.NodeId == nodeId && t.Assignee == assignee);
	}
}
