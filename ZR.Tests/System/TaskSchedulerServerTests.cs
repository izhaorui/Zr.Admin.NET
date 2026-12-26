using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Infrastructure;
using Infrastructure.Model;
using Microsoft.Extensions.Configuration;
using Moq;
using Quartz.Spi;
using Xunit;
using ZR.Model.System;
using ZR.Tasks;
using ZR.Tasks.TaskScheduler;

namespace ZR.Tests;

[Collection("WfTests")]
public class TaskSchedulerServerTests
{
	private static TaskSchedulerServer NewServer()
	{
		Dictionary<string, string> initialData = new Dictionary<string, string>
		{
			{ "Quartz:quartz.serializer.type", "json" },
			{
				"Quartz:quartz.scheduler.instanceName",
				"acc_" + Guid.NewGuid().ToString("N")
			},
			{ "Quartz:quartz.threadPool.threadCount", "2" }
		};
		new AppSettings(InternalApp.Configuration = new ConfigurationBuilder().AddInMemoryCollection(initialData).Build());
		return new TaskSchedulerServer(new Mock<IJobFactory>().Object);
	}

	private static SysTasks NewTask(string id, string group = "acc")
	{
		return new SysTasks
		{
			ID = id,
			Name = "验收任务" + id,
			JobGroup = group,
			Cron = "0 0 0 1 1 ? 2099",
			BeginTime = DateTime.Now,
			EndTime = new DateTime(2100, 1, 1),
			RunTimes = 0,
			IntervalSecond = 10,
			TriggerType = 1
		};
	}

	private static string Msg(ApiResult result)
	{
		return result[ApiResult.MSG_TAG]?.ToString();
	}

	[Fact]
	public async Task 启动调度器_成功_重复启动提示已开启()
	{
		TaskSchedulerServer server = NewServer();
		try
		{
			ApiResult first = await server.StartTaskScheduleAsync();
			Assert.True(first.IsSuccess(), Msg(first));
			ApiResult second = await server.StartTaskScheduleAsync();
			Assert.False(second.IsSuccess());
			Assert.Contains("已经开启", Msg(second));
		}
		finally
		{
			await server.StopTaskScheduleAsync();
		}
	}

	[Fact]
	public async Task 添加_暂停_恢复_删除_全流程成功()
	{
		TaskSchedulerServer server = NewServer();
		SysTasks task = NewTask("acc-1");
		try
		{
			ApiResult add = await server.AddTaskScheduleAsync(task);
			Assert.True(add.IsSuccess(), Msg(add));
			ApiResult pause = await server.PauseTaskScheduleAsync(task);
			Assert.True(pause.IsSuccess(), Msg(pause));
			ApiResult resume = await server.ResumeTaskScheduleAsync(task);
			Assert.True(resume.IsSuccess(), Msg(resume));
			ApiResult del = await server.DeleteTaskScheduleAsync(task);
			Assert.True(del.IsSuccess(), Msg(del));
			ApiResult resumeAgain = await server.ResumeTaskScheduleAsync(task);
			Assert.False(resumeAgain.IsSuccess());
			Assert.Contains("未找到", Msg(resumeAgain));
		}
		finally
		{
			await server.StopTaskScheduleAsync();
		}
	}

	[Fact]
	public async Task 重复添加同一任务_提示已在执行()
	{
		TaskSchedulerServer server = NewServer();
		SysTasks task = NewTask("acc-2");
		try
		{
			ApiResult add = await server.AddTaskScheduleAsync(task);
			Assert.True(add.IsSuccess(), Msg(add));
			ApiResult again = await server.AddTaskScheduleAsync(task);
			Assert.False(again.IsSuccess());
			Assert.Contains("已经在执行", Msg(again));
		}
		finally
		{
			await server.StopTaskScheduleAsync();
		}
	}

	[Fact]
	public async Task 结束时间早于当前_拒绝添加()
	{
		TaskSchedulerServer server = NewServer();
		SysTasks task = NewTask("acc-3");
		task.EndTime = DateTime.Now.AddMinutes(-1.0);
		try
		{
			ApiResult add = await server.AddTaskScheduleAsync(task);
			Assert.False(add.IsSuccess());
			Assert.Contains("结束时间", Msg(add));
		}
		finally
		{
			await server.StopTaskScheduleAsync();
		}
	}

	[Fact]
	public async Task 停止调度器_成功_重复停止提示已停止()
	{
		TaskSchedulerServer server = NewServer();
		ApiResult start = await server.StartTaskScheduleAsync();
		Assert.True(start.IsSuccess(), Msg(start));
		ApiResult stop = await server.StopTaskScheduleAsync();
		Assert.True(stop.IsSuccess(), Msg(stop));
		ApiResult stopAgain = await server.StopTaskScheduleAsync();
		Assert.False(stopAgain.IsSuccess());
		Assert.Contains("已经停止", Msg(stopAgain));
	}

	[Fact]
	public async Task 运行快照_返回已调度任务与下次触发时间()
	{
		TaskSchedulerServer server = NewServer();
		SysTasks task = NewTask("acc-rt");
		try
		{
			ApiResult add = await server.AddTaskScheduleAsync(task);
			Assert.True(add.IsSuccess(), Msg(add));
			TaskRuntimeSnapshot snapshot = await server.GetRuntimeSnapshotAsync();
			Assert.True(snapshot.SchedulerStarted);
			TaskRuntimeInfo info = snapshot.Tasks.Single((TaskRuntimeInfo t) => t.TaskId == task.ID);
			Assert.False(info.IsRunning);
			Assert.NotNull(info.NextFireTime);
			Assert.Equal(1, info.TriggerCount);
			Assert.Equal("acc", info.JobGroup);
		}
		finally
		{
			await server.StopTaskScheduleAsync();
		}
	}

	[Theory]
	[InlineData(new object[] { 0 })]
	[InlineData(new object[] { 1 })]
	[InlineData(new object[] { 2 })]
	public async Task Misfire策略_三种取值都能正常调度(int policy)
	{
		TaskSchedulerServer server = NewServer();
		SysTasks task = NewTask("acc-mf" + policy);
		task.MisfirePolicy = policy;
		try
		{
			ApiResult add = await server.AddTaskScheduleAsync(task);
			Assert.True(add.IsSuccess(), Msg(add));
			TaskRuntimeSnapshot snapshot = await server.GetRuntimeSnapshotAsync(new string[1] { task.ID });
			Assert.Single(snapshot.Tasks);
			Assert.Equal(task.ID, snapshot.Tasks[0].TaskId);
		}
		finally
		{
			await server.StopTaskScheduleAsync();
		}
	}
}
