using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;
using Infrastructure;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Moq;
using Quartz;
using Quartz.Impl;
using SqlSugar.IOC;
using Xunit;
using ZR.Common.Email;
using ZR.Model.System;
using ZR.ServiceCore.Email;
using ZR.ServiceCore.Services;
using ZR.Tasks.TaskScheduler;

namespace ZR.Tests;

[Collection("WfTests")]
public class JobDispatcherTests
{
	private readonly WfTestDb _db;

	public JobDispatcherTests(WfTestDb db)
	{
		_db = db;
		_db.Ensure();
		_db.Db.CodeFirst.InitTables(typeof(SysTasks), typeof(SysTasksLog));
		Cleanup();
		BuildServiceProvider();
	}

	private void Cleanup()
	{
		_db.Db.Deleteable<SysTasksLog>().ExecuteCommand();
		_db.Db.Deleteable<SysTasks>().ExecuteCommand();
		_db.Db.Ado.ExecuteCommand("CREATE TABLE IF NOT EXISTS job_probe (Id INTEGER PRIMARY KEY, Val TEXT)");
		_db.Db.Ado.ExecuteCommand("INSERT OR REPLACE INTO job_probe (Id, Val) VALUES (1, 'init')");
	}

	private static void BuildServiceProvider(IEmailSendService emailSendService = null)
	{
		ServiceCollection services = new ServiceCollection();
		services.AddSingleton<ISysTasksQzService, SysTasksQzService>();
		services.AddSingleton<ISysTasksLogService, SysTasksLogService>();
		if (emailSendService != null)
		{
			services.AddSingleton(emailSendService);
		}
		InternalApp.ServiceProvider = services.BuildServiceProvider();
	}

	private string AddTask(string sqlText = null, int taskType = 3, string tenantId = "0", string apiUrl = null, string assemblyName = "ZR.Tasks", string className = "Job_Dispatcher")
	{
		string text = Guid.NewGuid().ToString("N");
		_db.Db.Insertable(new SysTasks
		{
			ID = text,
			Name = "验收任务",
			JobGroup = "acc",
			Cron = "0 0 0 1 1 ? 2099",
			AssemblyName = assemblyName,
			ClassName = className,
			TaskType = taskType,
			TenantId = tenantId,
			SqlText = sqlText,
			ApiUrl = apiUrl,
			RunTimes = 0
		}).ExecuteCommand();
		return text;
	}

	private static (Mock<IJobExecutionContext> Context, Mock<IScheduler> Scheduler) NewContext(string taskId, DateTimeOffset? fireTime = null)
	{
		DateTimeOffset value = fireTime ?? DateTimeOffset.UtcNow;
		JobDetailImpl value2 = new JobDetailImpl(taskId, "acc", typeof(Job_Dispatcher));
		JobDataMap value3 = new JobDataMap
		{
			{ "TaskId", taskId },
			{ "UserName", "tester" },
			{ "TriggerSource", "cron" },
			{ "IsManual", 0 }
		};
		Mock<IScheduler> mock = new Mock<IScheduler>();
		mock.Setup((IScheduler s) => s.DeleteJob(It.IsAny<JobKey>(), It.IsAny<CancellationToken>())).ReturnsAsync(value: true);
		Mock<IJobExecutionContext> mock2 = new Mock<IJobExecutionContext>();
		mock2.SetupGet((IJobExecutionContext c) => c.JobDetail).Returns(value2);
		mock2.SetupGet((IJobExecutionContext c) => c.MergedJobDataMap).Returns(value3);
		mock2.SetupGet((IJobExecutionContext c) => c.ScheduledFireTimeUtc).Returns(value);
		mock2.SetupGet((IJobExecutionContext c) => c.FireTimeUtc).Returns(value);
		mock2.SetupGet((IJobExecutionContext c) => c.Scheduler).Returns(mock.Object);
		return (Context: mock2, Scheduler: mock);
	}

	private static int GetFreePort()
	{
		TcpListener tcpListener = new TcpListener(IPAddress.Loopback, 0);
		tcpListener.Start();
		int port = ((IPEndPoint)tcpListener.LocalEndpoint).Port;
		tcpListener.Stop();
		return port;
	}

	private List<SysTasksLog> Logs(string taskId)
	{
		return (from l in _db.Db.Queryable<SysTasksLog>()
			where l.JobId == taskId
			select l).ToList();
	}

	[Fact]
	public async Task 程序集任务_执行成功_数据落库并写成功日志与统计()
	{
		string taskId = AddTask(taskType: 1, assemblyName: "ZR.Tests", className: "JobDispatcherProbeSuccessJob");
		var (context, _) = NewContext(taskId);
		await new Job_Dispatcher().Execute(context.Object);
		Assert.Equal("done", _db.Db.Ado.GetString("SELECT Val FROM job_probe WHERE Id = 1"));
		List<SysTasksLog> logs = Logs(taskId);
		Assert.Single(logs);
		Assert.Equal("0", logs[0].Status);
		Assert.Equal("0", logs[0].TenantId);
		Assert.Equal("ZR.Tests.JobDispatcherProbeSuccessJob", logs[0].InvokeTarget);
		SysTasks task = _db.Db.Queryable<SysTasks>().InSingle(taskId);
		Assert.Equal(1, task.RunTimes);
		Assert.Equal("0", task.LastRunStatus);
		Assert.NotNull(task.LastSuccessTime);
	}

	[Fact]
	public async Task Sql任务_直接SQL被拒绝_不执行并记失败日志()
	{
		string taskId = AddTask("DROP TABLE job_probe");
		var (context, _) = NewContext(taskId);
		await new Job_Dispatcher().Execute(context.Object);
		Assert.Equal("init", _db.Db.Ado.GetString("SELECT Val FROM job_probe WHERE Id = 1"));
		List<SysTasksLog> logs = Logs(taskId);
		Assert.Single(logs);
		Assert.Equal("1", logs[0].Status);
		Assert.Contains("仅支持调用存储过程", logs[0].JobMessage);
		SysTasks task = _db.Db.Queryable<SysTasks>().InSingle(taskId);
		Assert.Equal("1", task.LastRunStatus);
		Assert.NotNull(task.LastFailTime);
	}

	[Fact]
	public async Task Http任务_非http协议_被拒绝并记失败日志()
	{
		string taskId = AddTask(null, 2, "0", "file:///etc/passwd");
		var (context, _) = NewContext(taskId);
		await new Job_Dispatcher().Execute(context.Object);
		List<SysTasksLog> logs = Logs(taskId);
		Assert.Single(logs);
		Assert.Equal("1", logs[0].Status);
		Assert.Contains("仅支持 http/https", logs[0].JobMessage);
	}

	[Fact]
	public async Task 模板不存在_删除孤儿调度并记失败日志()
	{
		string taskId = Guid.NewGuid().ToString("N");
		var (context, scheduler) = NewContext(taskId);
		await new Job_Dispatcher().Execute(context.Object);
		List<SysTasksLog> logs = Logs(taskId);
		Assert.Single(logs);
		Assert.Equal("1", logs[0].Status);
		Assert.Contains("模板不存在", logs[0].JobMessage);
		Assert.Equal(taskId, logs[0].JobName);
		Assert.Equal("acc", logs[0].JobGroup);
		scheduler.Verify((IScheduler s) => s.DeleteJob(It.IsAny<JobKey>(), It.IsAny<CancellationToken>()), Times.Once);
	}

	[Fact]
	public async Task 多租户任务_按租户逐个执行_每个租户一条日志()
	{
		string taskId = AddTask(null, 2, "0,1", "file:///x");
		var (context, _) = NewContext(taskId);
		await new Job_Dispatcher().Execute(context.Object);
		List<SysTasksLog> logs = Logs(taskId);
		Assert.Equal(2, logs.Count);
		Assert.Equal<string[]>(new string[2] { "0", "1" }, (from l in logs
			select l.TenantId into x
			orderby x
			select x).ToArray());
		Assert.All(logs, (SysTasksLog l) =>
		{
			Assert.Equal("1", l.Status);
		});
	}

	[Fact]
	public async Task 失败任务_按配置重试_日志记录重试次数()
	{
		IConfiguration previousConfig = InternalApp.Configuration;
		try
		{
			InternalApp.Configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string>
			{
				{ "QuartzTask:MaxRetryCount", "2" },
				{ "QuartzTask:RetryIntervalSeconds", "0" }
			}).Build();
			string taskId = AddTask("DROP TABLE job_probe");
			var (context, _) = NewContext(taskId);
			await new Job_Dispatcher().Execute(context.Object);
			List<SysTasksLog> logs = Logs(taskId);
			Assert.Single(logs);
			Assert.Equal("1", logs[0].Status);
			Assert.Contains("已重试 2 次", logs[0].JobMessage);
		}
		finally
		{
			InternalApp.Configuration = previousConfig;
		}
	}

	private static IConfiguration NotifyConfig(string cooldownMinutes = "30")
	{
		return new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string>
		{
			{ "QuartzTask:NotifyOnFailure", "true" },
			{ "QuartzTask:NotifyChannels:0", "email" },
			{ "QuartzTask:NotifyEmails", "ops@test.local" },
			{ "QuartzTask:NotifyCooldownMinutes", cooldownMinutes }
		}).Build();
	}

	[Fact]
	public async Task 失败通知_冷却窗口内同一任务只通知一次()
	{
		Mock<IEmailSendService> emailMock = new Mock<IEmailSendService>();
		BuildServiceProvider(emailMock.Object);
		IConfiguration previousConfig = InternalApp.Configuration;
		try
		{
			InternalApp.Configuration = NotifyConfig();
			string taskId = AddTask("DROP TABLE job_probe");
			DateTimeOffset baseTime = DateTimeOffset.UtcNow;
			await new Job_Dispatcher().Execute(NewContext(taskId, baseTime).Context.Object);
			await new Job_Dispatcher().Execute(NewContext(taskId, baseTime.AddSeconds(10.0)).Context.Object);
			await Task.Delay(800);
			emailMock.Verify((IEmailSendService s) => s.EnqueueDetached(It.IsAny<EmailMessage>(), It.IsAny<string>()), Times.Once);
		}
		finally
		{
			InternalApp.Configuration = previousConfig;
			BuildServiceProvider();
		}
	}

	[Fact]
	public async Task 任务恢复后_再次失败可立即再次通知()
	{
		Mock<IEmailSendService> emailMock = new Mock<IEmailSendService>();
		BuildServiceProvider(emailMock.Object);
		IConfiguration previousConfig = InternalApp.Configuration;
		try
		{
			InternalApp.Configuration = NotifyConfig();
			string taskId = AddTask("DROP TABLE job_probe");
			DateTimeOffset baseTime = DateTimeOffset.UtcNow;
			await new Job_Dispatcher().Execute(NewContext(taskId, baseTime).Context.Object);
			(from t in _db.Db.Updateable<SysTasks>().SetColumns((SysTasks t) => new SysTasks
				{
					TaskType = 1,
					AssemblyName = "ZR.Tests",
					ClassName = "JobDispatcherProbeSuccessJob",
					SqlText = null
				})
				where t.ID == taskId
				select t).ExecuteCommand();
			await new Job_Dispatcher().Execute(NewContext(taskId, baseTime.AddSeconds(10.0)).Context.Object);
			(from t in _db.Db.Updateable<SysTasks>().SetColumns((SysTasks t) => new SysTasks
				{
					TaskType = 3,
					AssemblyName = "ZR.Tasks",
					ClassName = "Job_Dispatcher",
					SqlText = "DROP TABLE job_probe"
				})
				where t.ID == taskId
				select t).ExecuteCommand();
			await new Job_Dispatcher().Execute(NewContext(taskId, baseTime.AddSeconds(20.0)).Context.Object);
			await Task.Delay(800);
			emailMock.Verify((IEmailSendService s) => s.EnqueueDetached(It.IsAny<EmailMessage>(), It.IsAny<string>()), Times.Exactly(2));
		}
		finally
		{
			InternalApp.Configuration = previousConfig;
			BuildServiceProvider();
		}
	}

	[Fact]
	public async Task Http任务_超过全局超时_记为超时失败()
	{
		int port = GetFreePort();
		HttpListener listener = new HttpListener();
		listener.Prefixes.Add($"http://127.0.0.1:{port}/");
		listener.Start();
		Task.Run(async () =>
		{
			try
			{
				HttpListenerContext ctx = await listener.GetContextAsync();
				await Task.Delay(3000);
				ctx.Response.StatusCode = 200;
				ctx.Response.Close();
			}
			catch (Exception)
			{
			}
		});
		IConfiguration previousConfig = InternalApp.Configuration;
		try
		{
			InternalApp.Configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string> { { "QuartzTask:TimeoutSeconds", "1" } }).Build();
			string taskId = AddTask(null, 2, "0", $"http://127.0.0.1:{port}/slow");
			await new Job_Dispatcher().Execute(NewContext(taskId).Context.Object);
			List<SysTasksLog> logs = Logs(taskId);
			Assert.Single(logs);
			Assert.Equal("1", logs[0].Status);
			Assert.Contains("HTTP 请求超时", logs[0].JobMessage);
		}
		finally
		{
			InternalApp.Configuration = previousConfig;
			listener.Stop();
			listener.Close();
		}
	}
}

public class JobDispatcherProbeSuccessJob : IJob
{
	public Task Execute(IJobExecutionContext context)
	{
		DbScoped.SugarScope.GetConnectionScope("0").Ado.ExecuteCommand("UPDATE job_probe SET Val = 'done' WHERE Id = 1");
		return Task.CompletedTask;
	}
}
