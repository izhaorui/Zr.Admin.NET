using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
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
public class WfEngineConcurrencyTests
{
	private readonly WfTestDb _db;

	private readonly WfEngineService _engine;

	public WfEngineConcurrencyTests(WfTestDb db)
	{
		_db = db;
		_db.Ensure();
		_db.Clean();
		_db.EnsureUsers("applicant", "auditorA", "auditorB", "auditorC", "boss");
		_engine = new WfEngineService(Mock.Of<ISysUserMsgService>(), Mock.Of<IWfWebhookService>(), Mock.Of<IWfAiService>(), Mock.Of<ISmsSender>(), Mock.Of<IEmailSendService>());
	}

	private WfFlowInstance GetInstance(long id)
	{
		return _db.Db.Queryable<WfFlowInstance>().InSingle(id);
	}

	private List<WfFlowTask> GetTasks(long instanceId)
	{
		return (from t in _db.Db.Queryable<WfFlowTask>()
			where t.InstanceId == instanceId
			select t).ToList();
	}

	[Fact]
	public async Task OrSign_三人并发全部通过_流程正常结束且不重复流转()
	{
		long flowId = _db.AddDefinition("CONC_OR", "并发或签");
		long audit = _db.AddNode(flowId, "会签审批", 1, 0, $"{_db.Uid("auditorA")},{_db.Uid("auditorB")},{_db.Uid("auditorC")}", 1);
		long boss = _db.AddNode(flowId, "老板确认", 1, 0, _db.Uids("boss"), 2);
		_db.AddLink(flowId, audit, boss);
		WfFlowInstance instance = new WfFlowInstance
		{
			FlowId = flowId,
			Title = "并发测试",
			ApplyUser = "applicant",
			ApplyUserId = _db.Uid("applicant")
		};
		long id = _engine.Start(instance);
		List<WfFlowTask> tasks = (from wfFlowTask in GetTasks(id)
			where wfFlowTask.NodeId == audit
			select wfFlowTask).ToList();
		Assert.Equal(3, tasks.Count);
		Task exA = Task.Run(() =>
		{
			_engine.Approve(tasks[0].TaskId, "ok", _db.Uid("auditorA"));
		});
		Task exB = Task.Run(() =>
		{
			_engine.Approve(tasks[1].TaskId, "ok", _db.Uid("auditorB"));
		});
		Task exC = Task.Run(() =>
		{
			_engine.Approve(tasks[2].TaskId, "ok", _db.Uid("auditorC"));
		});
		await Task.WhenAll<Task>(Task.WhenAny(exA, Task.Delay(5000)), Task.WhenAny(exB, Task.Delay(5000)), Task.WhenAny(exC, Task.Delay(5000)));
		Task[] array = new Task[3] { exA, exB, exC };
		foreach (Task t in array)
		{
			if (t.IsFaulted)
			{
				Assert.IsType<CustomException>(t.Exception?.InnerException ?? t.Exception);
			}
		}
		List<WfFlowTask> allTasks = GetTasks(id);
		Assert.All(allTasks.Where((WfFlowTask wfFlowTask) => wfFlowTask.NodeId == audit), (WfFlowTask wfFlowTask) =>
		{
			Assert.NotEqual(0, wfFlowTask.Status);
		});
		List<WfFlowTask> bossTasks = allTasks.Where((WfFlowTask wfFlowTask) => wfFlowTask.NodeId != audit).ToList();
		Assert.Single(bossTasks);
		Assert.Equal(0, bossTasks[0].Status);
		Assert.Equal("boss", bossTasks[0].Assignee);
	}

	[Fact]
	public void 同一任务重复提交Approve_第二次必须抛已处理()
	{
		long flowId = _db.AddDefinition("DUP_APPROVE", "重复审批");
		long num = _db.AddNode(flowId, "主管审批", 1, 0, _db.Uids("auditorA"), 1);
		WfFlowInstance instance = new WfFlowInstance
		{
			FlowId = flowId,
			Title = "重复审批测试",
			ApplyUser = "applicant",
			ApplyUserId = _db.Uid("applicant")
		};
		long instanceId = _engine.Start(instance);
		WfFlowTask task = GetTasks(instanceId).Single();
		_engine.Approve(task.TaskId, "通过", _db.Uid("auditorA"));
		CustomException ex = Assert.Throws<CustomException>(() =>
		{
			_engine.Approve(task.TaskId, "通过again", _db.Uid("auditorA"));
		});
		Assert.Contains("已处理", ex.Message);
		Assert.Single(GetTasks(instanceId));
	}

	[Fact]
	public async Task 并发_撤回与审批竞态_撤回后审批必须失败且实例不脏()
	{
		long flowId = _db.AddDefinition("CONC_WD", "撤回竞态");
		_db.AddNode(flowId, "主管审批", 1, 0, _db.Uids("auditorA"), 1);
		WfFlowInstance instance = new WfFlowInstance
		{
			FlowId = flowId,
			Title = "撤回竞态",
			ApplyUser = "applicant",
			ApplyUserId = _db.Uid("applicant")
		};
		long id = _engine.Start(instance);
		WfFlowTask task = GetTasks(id).Single();
		Task withdrawTask = Task.Run(() =>
		{
			_engine.Withdraw(id, _db.Uid("applicant"));
		});
		Task approveTask = Task.Run(() =>
		{
			_engine.Approve(task.TaskId, "通过", _db.Uid("auditorA"));
		});
		await Task.WhenAll<Task>(Task.WhenAny(withdrawTask, Task.Delay(5000)), Task.WhenAny(approveTask, Task.Delay(5000)));
		if (withdrawTask.IsFaulted)
		{
			Assert.IsType<CustomException>(withdrawTask.Exception?.InnerException ?? withdrawTask.Exception);
		}
		if (approveTask.IsFaulted)
		{
			Assert.IsType<CustomException>(approveTask.Exception?.InnerException ?? approveTask.Exception);
		}
		WfFlowInstance saved = GetInstance(id);
		List<WfFlowTask> pendingTasks = (from t in GetTasks(id)
			where t.Status == 0
			select t).ToList();
		if (saved.Status == 3)
		{
			Assert.Empty(pendingTasks);
			return;
		}
		Assert.True(saved.Status == 1 || saved.Status == 0);
		if (saved.Status == 1)
		{
			Assert.Empty(pendingTasks);
		}
		else
		{
			Assert.Single(pendingTasks);
		}
	}
}
