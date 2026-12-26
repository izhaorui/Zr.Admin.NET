using System;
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
public class WfEngineTimeoutTests
{
	private readonly WfTestDb _db;

	private readonly WfEngineService _engine;

	public WfEngineTimeoutTests(WfTestDb db)
	{
		_db = db;
		_db.Clean();
		_db.EnsureUsers("alice", "boss", "carol");
		_engine = new WfEngineService(Mock.Of<ISysUserMsgService>(), Mock.Of<IWfWebhookService>(), Mock.Of<IWfAiService>(), Mock.Of<ISmsSender>(), Mock.Of<IEmailSendService>());
	}

	private long BuildSingleNodeFlow(int timeoutHours, int timeoutAction, long? transferUserId = null)
	{
		long flowId = _db.AddDefinition("T" + Guid.NewGuid().ToString("N").Substring(0, 6), "超时流程");
		_db.AddNode(flowId, "审批", 1, 0, _db.Uids("boss"), 1, 0, 0, null, 0, null, 0, null, 0, null, timeoutHours, timeoutAction, transferUserId);
		return _engine.Start(new WfFlowInstance
		{
			FlowId = flowId,
			Title = "超时测试单",
			ApplyUser = "alice",
			ApplyUserId = _db.Uid("alice")
		});
	}

	private void BackdateDeadline(long instanceId, int minutes)
	{
		WfFlowTask wfFlowTask = _db.Db.Queryable<WfFlowTask>().First((WfFlowTask t) => t.InstanceId == instanceId);
		wfFlowTask.ArriveTime = DateTime.Now.AddMinutes(-(minutes + 1));
		wfFlowTask.DeadlineTime = DateTime.Now.AddMinutes(-minutes);
		_db.Db.Updateable(wfFlowTask).ExecuteCommand();
	}

	[Fact]
	public void 超时_自动通过_推进到通过()
	{
		long startId = BuildSingleNodeFlow(1, 1);
		BackdateDeadline(startId, 2);
		_engine.ProcessTimeoutTasks();
		WfFlowInstance wfFlowInstance = _db.Db.Queryable<WfFlowInstance>().First((WfFlowInstance i) => i.InstanceId == startId);
		Assert.Equal(1, wfFlowInstance.Status);
		WfFlowRecord wfFlowRecord = (from r in _db.Db.Queryable<WfFlowRecord>()
			orderby r.RecordId descending
			select r).First((WfFlowRecord r) => r.InstanceId == startId);
		Assert.Equal("超时自动通过", wfFlowRecord.Opinion);
	}

	[Fact]
	public void 超时_自动驳回_直接驳回()
	{
		long startId = BuildSingleNodeFlow(1, 2);
		BackdateDeadline(startId, 2);
		_engine.ProcessTimeoutTasks();
		WfFlowInstance wfFlowInstance = _db.Db.Queryable<WfFlowInstance>().First((WfFlowInstance i) => i.InstanceId == startId);
		Assert.Equal(2, wfFlowInstance.Status);
	}

	[Fact]
	public void 超时_转交指定人_任务归属转移()
	{
		long startId = BuildSingleNodeFlow(1, 3, _db.Uid("carol"));
		BackdateDeadline(startId, 2);
		_engine.ProcessTimeoutTasks();
		WfFlowTask wfFlowTask = _db.Db.Queryable<WfFlowTask>().First((WfFlowTask t) => t.InstanceId == startId);
		Assert.Equal(_db.Uid("carol"), wfFlowTask.AssigneeId);
		Assert.Equal(0, wfFlowTask.Status);
		WfFlowRecord wfFlowRecord = (from r in _db.Db.Queryable<WfFlowRecord>()
			orderby r.RecordId descending
			select r).First((WfFlowRecord r) => r.InstanceId == startId);
		Assert.StartsWith("超时自动转交", wfFlowRecord.Opinion);
	}

	[Fact]
	public void 超时_转交目标无效_退化为自动通过()
	{
		long startId = BuildSingleNodeFlow(1, 3);
		BackdateDeadline(startId, 2);
		_engine.ProcessTimeoutTasks();
		WfFlowInstance wfFlowInstance = _db.Db.Queryable<WfFlowInstance>().First((WfFlowInstance i) => i.InstanceId == startId);
		Assert.Equal(1, wfFlowInstance.Status);
	}

	[Fact]
	public void 未超时_不触发处理()
	{
		long startId = BuildSingleNodeFlow(2, 1);
		_engine.ProcessTimeoutTasks();
		WfFlowInstance wfFlowInstance = _db.Db.Queryable<WfFlowInstance>().First((WfFlowInstance i) => i.InstanceId == startId);
		Assert.Equal(0, wfFlowInstance.Status);
	}

	[Fact]
	public void 催办_首次成功_24小时内再次失败()
	{
		long startId = BuildSingleNodeFlow(0, 0);
		_engine.Urge(startId, _db.Uid("alice"));
		WfFlowInstance wfFlowInstance = _db.Db.Queryable<WfFlowInstance>().First((WfFlowInstance i) => i.InstanceId == startId);
		Assert.NotNull(wfFlowInstance.LastUrgeTime);
		CustomException ex = Assert.Throws<CustomException>(() =>
		{
			_engine.Urge(startId, _db.Uid("alice"));
		});
		Assert.Contains("24", ex.Message);
	}

	[Fact]
	public void 催办_非申请人被拒()
	{
		long startId = BuildSingleNodeFlow(0, 0);
		Assert.Throws<CustomException>(() =>
		{
			_engine.Urge(startId, _db.Uid("boss"));
		});
	}
}
