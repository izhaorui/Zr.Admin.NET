using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Infrastructure.Attribute;
using Newtonsoft.Json.Linq;
using NLog;
using ZR.Model.AI.Dto;
using ZR.Model.System;
using ZR.Model.System.Dto;
using ZR.ServiceCore.AI;
using ZR.ServiceCore.AI.IService;
using ZR.ServiceCore.Services;
using ZR.Tasks.TaskScheduler;

namespace ZR.Tasks
{
    /// <summary>
    /// AI 助手扩展工具：计划任务只读查询（tasks_list / tasks_runtime）。
    /// 只开放只读能力：启动/停止/立即执行会同时改数据库与 Quartz 内存调度器，
    /// 需要人工确认与更严格的入口（Controller、未来的 MCP 写工具），这里不提供。
    /// 数据范围复用 <see cref="ITaskAccessChecker"/>（与 TasksController 同一口径），
    /// 返回内容不含 SqlText / ApiUrl / 程序集类名等实现细节，避免把内部调用面透给模型。
    /// </summary>
    [AppService(ServiceType = typeof(IAiAssistantToolProvider), ServiceLifetime = LifeTime.Transient)]
    public class AiTaskToolProvider : IAiAssistantToolProvider
    {
        private const string ToolTaskList = "tasks_list";
        private const string ToolTaskRuntime = "tasks_runtime";

        /// <summary>单次最多返回的任务条数，避免把全量任务配置回灌给模型</summary>
        private const int MaxTaskLimit = 20;

        private static readonly Logger logger = LogManager.GetCurrentClassLogger();

        private readonly ISysTasksQzService _tasksQzService;
        private readonly ITaskSchedulerServer _schedulerServer;
        private readonly ISysTasksLogService _tasksLogService;
        private readonly ITaskAccessChecker _accessChecker;

        public AiTaskToolProvider(
            ISysTasksQzService tasksQzService,
            ITaskSchedulerServer schedulerServer,
            ISysTasksLogService tasksLogService,
            ITaskAccessChecker accessChecker)
        {
            _tasksQzService = tasksQzService;
            _schedulerServer = schedulerServer;
            _tasksLogService = tasksLogService;
            _accessChecker = accessChecker;
        }

        public string ProviderName => "tasks";

        public List<AiToolDef> GetToolDefs()
        {
            return new List<AiToolDef>
            {
                new()
                {
                    Name = ToolTaskList,
                    Label = "定时任务查询",
                    Permission = "monitor:job:list",
                    Samples = new List<string>
                    {
                        "系统里有哪些定时任务？",
                        "有哪些定时任务已经停了？",
                        "每天凌晨执行的定时任务有哪些？"
                    },
                    Description = "查询当前账号可见的定时任务列表：任务名、分组、Cron 表达式、启停状态、累计执行次数、最后执行结果与时间。"
                        + "适用于「有哪些定时任务」「哪些任务被停了」「某个任务最近跑成功了吗」等问题。"
                        + "只返回任务配置概况，不含 SQL 语句、接口地址、程序集类名等实现细节；不支持启动、停止、修改、删除任务。",
                    Parameters = new
                    {
                        type = "object",
                        properties = new Dictionary<string, object>
                        {
                            ["queryText"] = new { type = "string", description = "任务名称或分组关键词，可省略" },
                            ["taskType"] = new { type = "integer", description = "任务类型：1 程序集、2 网络请求、3 存储过程，可省略" },
                            ["isStart"] = new { type = "integer", description = "启停状态：1 运行中、0 已停止，可省略" },
                            ["limit"] = new { type = "integer", description = $"最多返回条数，默认 10，最大 {MaxTaskLimit}" }
                        },
                        required = Array.Empty<string>()
                    }
                },
                new()
                {
                    Name = ToolTaskRuntime,
                    Label = "任务运行状态",
                    Permission = "monitor:job:list",
                    Samples = new List<string>
                    {
                        "现在有定时任务正在执行吗？",
                        "定时任务下次什么时候触发？"
                    },
                    Description = "查询调度器内任务的实时状态：是否正在执行、触发器是否暂停、下次/上次触发时间、累计执行次数与耗时。"
                        + "适用于「现在有任务在跑吗」「下次什么时候执行」等问题。只读，不会触发任务执行。",
                    Parameters = new
                    {
                        type = "object",
                        properties = new Dictionary<string, object>
                        {
                            ["ids"] = new { type = "string", description = "任务ID列表，英文逗号分隔；省略表示查询全部" },
                            ["runningOnly"] = new { type = "boolean", description = "仅返回正在执行的任务，默认 false" }
                        },
                        required = Array.Empty<string>()
                    }
                }
            };
        }

        public async Task<AiToolExecResult> ExecuteAsync(string toolName, string argsJson, long userId)
        {
            var isList = string.Equals(toolName, ToolTaskList, StringComparison.OrdinalIgnoreCase);
            var isRuntime = string.Equals(toolName, ToolTaskRuntime, StringComparison.OrdinalIgnoreCase);
            if (!isList && !isRuntime)
            {
                return null;
            }

            if (!AiToolArgs.TryParse(argsJson, out var args, out var argError))
            {
                return argError;
            }

            // 数据范围由 TaskAccessIdentity（租户 + 是否管理员）决定，userId 仅用于接口签名统一
            if (isList)
            {
                return ListTasks(args);
            }

            return await RuntimeAsync(args);
        }

        /// <summary>任务列表：复用 Controller 同一查询与同一租户判定</summary>
        private AiToolExecResult ListTasks(JObject args)
        {
            var limit = Math.Clamp(AiToolArgs.GetInt(args, "limit") ?? 10, 1, MaxTaskLimit);
            var parm = new TasksQueryDto
            {
                QueryText = AiToolArgs.GetString(args, "queryText"),
                TaskType = AiToolArgs.GetInt(args, "taskType"),
                IsStart = AiToolArgs.GetInt(args, "isStart"),
                PageNum = 1,
                PageSize = limit
            };

            var page = _tasksQzService.SelectTaskList(parm);
            var identity = TaskAccessIdentity.FromCurrentContext();
            // 库级 TenantFilter 已按当前租户过滤；这里再判一次，兜住通配/逗号列表与管理员全量口径
            var list = (page?.Result ?? new List<SysTasks>())
                .Where(x => _accessChecker.CanAccess(x, identity))
                .ToList();

            if (list.Count == 0)
            {
                return AiToolExecResult.Success("没有查询到符合条件的定时任务。");
            }

            var lines = list.Select(x =>
            {
                var type = TaskTypeName(x.TaskType);
                var state = x.IsStart == 1 ? "运行中" : "已停止";
                var lastStatus = x.LastRunStatus switch
                {
                    "0" => "成功",
                    "1" => "失败",
                    _ => "未执行"
                };
                var lastRun = x.LastRunTime == null ? "无记录" : x.LastRunTime.Value.ToString("yyyy-MM-dd HH:mm");
                return $"- {x.Name}（分组 {x.JobGroup}，{type}，Cron {x.Cron}，{state}，累计执行 {x.RunTimes} 次，最后 {lastStatus} {lastRun}）";
            });

            var total = page?.TotalNum ?? list.Count;
            var tail = total > list.Count
                ? $"\n（共 {total} 个任务，仅显示前 {list.Count} 个；可用 queryText / taskType / isStart 缩小范围）"
                : string.Empty;
            return AiToolExecResult.Success($"查询到 {list.Count} 个定时任务：\n{string.Join("\n", lines)}{tail}");
        }

        /// <summary>运行状态：Quartz 实时快照 + 任务配置 + 日志累计耗时</summary>
        private async Task<AiToolExecResult> RuntimeAsync(JObject args)
        {
            var ids = AiToolArgs.GetString(args, "ids");
            var idList = string.IsNullOrWhiteSpace(ids)
                ? null
                : ids.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();

            TaskRuntimeSnapshot snapshot;
            try
            {
                snapshot = await _schedulerServer.GetRuntimeSnapshotAsync(idList);
            }
            catch (Exception ex)
            {
                logger.Warn(ex, $"AI 工具读取定时任务运行状态失败：ids={ids}");
                return AiToolExecResult.Error("读取任务运行状态失败，请稍后重试");
            }

            if (snapshot == null || !snapshot.SchedulerStarted)
            {
                return AiToolExecResult.Success("定时任务调度器当前未启动（宿主未开启 QuartzTask:Enabled 或尚未注册任务），无法读取实时状态。");
            }

            var taskIds = snapshot.Tasks.Where(t => !string.IsNullOrEmpty(t.TaskId)).Select(t => t.TaskId).Distinct().ToList();
            if (taskIds.Count == 0)
            {
                return AiToolExecResult.Success("当前调度器内没有已注册的定时任务（任务可能全部处于停止状态）。");
            }

            var identity = TaskAccessIdentity.FromCurrentContext();
            var taskMap = _tasksQzService
                .GetList(m => taskIds.Contains(m.ID))
                .Where(x => _accessChecker.CanAccess(x, identity))
                .ToDictionary(m => m.ID);

            if (taskMap.Count == 0)
            {
                return AiToolExecResult.Success("当前账号可见的定时任务均未在调度器中注册。");
            }

            var elapsed = await _tasksLogService.GetElapsedSummaryAsync(taskMap.Keys);
            var runningOnly = AiToolArgs.GetBool(args, "runningOnly") == true;
            var rows = snapshot.Tasks.Where(t => t.TaskId != null && taskMap.ContainsKey(t.TaskId));
            if (runningOnly)
            {
                rows = rows.Where(t => t.IsRunning);
            }

            var list = rows.ToList();
            if (list.Count == 0)
            {
                return AiToolExecResult.Success(runningOnly
                    ? "当前没有正在执行的定时任务。"
                    : "没有查询到符合条件的任务运行状态。");
            }

            var lines = list.Select(t =>
            {
                var task = taskMap[t.TaskId];
                var running = t.IsRunning ? "正在执行" : "空闲";
                var paused = t.Paused ? "触发器已暂停" : "触发器正常";
                var next = t.NextFireTime == null ? "无" : t.NextFireTime.Value.ToString("yyyy-MM-dd HH:mm");
                var prev = t.PrevFireTime == null ? "无" : t.PrevFireTime.Value.ToString("yyyy-MM-dd HH:mm");
                var cost = elapsed != null && elapsed.TryGetValue(t.TaskId, out var ms)
                    ? $"，累计耗时 {ms / 1000.0:0.#} 秒"
                    : string.Empty;
                return $"- {task.Name}（{running}，{paused}，下次触发 {next}，上次触发 {prev}，累计执行 {task.RunTimes} 次{cost}）";
            });

            return AiToolExecResult.Success($"查询到 {list.Count} 个任务的运行状态：\n{string.Join("\n", lines)}");
        }

        private static string TaskTypeName(int taskType)
        {
            return taskType switch
            {
                2 => "网络请求",
                3 => "存储过程",
                _ => "程序集"
            };
        }
    }
}