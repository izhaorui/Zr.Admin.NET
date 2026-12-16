using System;
using Infrastructure;
using Infrastructure.Extensions;
using ZR.Model.System;

namespace ZR.Tasks
{
    /// <summary>
    /// 计划任务访问身份。显式承载"当前是谁在访问任务"，而不是把身份隐式藏在 HttpContext 里：
    /// 有 HttpContext 的入口（Controller、站内 AI 对话）可从上下文构造；
    /// 后台线程、AI 工具、未来的 MCP 服务端等入口按可信来源（登录上下文 / Token 解析结果）显式传入。
    /// </summary>
    public sealed class TaskAccessIdentity
    {
        /// <summary>当前租户标识（未启用多租户时为系统库 ConfigId，通常为 "0"）</summary>
        public string TenantId { get; }

        /// <summary>是否平台管理员（可跨租户查看任务）</summary>
        public bool IsAdmin { get; }

        public TaskAccessIdentity(string tenantId, bool isAdmin)
        {
            TenantId = tenantId;
            IsAdmin = isAdmin;
        }

        /// <summary>
        /// 从当前请求/登录上下文构造。仅适用于确有 HttpContext 的入口；
        /// 无 HttpContext 的场景（定时线程、MCP stdio 等）请用构造函数显式传入已校验的身份，
        /// 否则会退化成"空租户 + 非管理员"，把所有任务都判成无权访问。
        /// </summary>
        public static TaskAccessIdentity FromCurrentContext()
        {
            return new TaskAccessIdentity(App.GetCurrentTenantId(), App.HttpContext?.IsAdmin() == true);
        }
    }

    /// <summary>
    /// 计划任务访问校验：管理员放行；否则按 租户精确匹配 / 通配 "*" / 逗号列表 判定。
    /// 规则从 TasksController 抽出，供 Controller 与 AI 工具（以及后续 MCP 工具）共用，
    /// 避免各入口各写一份导致租户隔离口径漂移。
    /// 说明：这是库级 TenantFilter 之外的第二层判定——逗号列表（"t1,t2"）无法翻译成 SQL 表达式，
    /// 只能由这里在内存里判断，两者口径需保持一致（见 TenantFilter.SysTasksTenantFilter）。
    /// </summary>
    public interface ITaskAccessChecker
    {
        /// <summary>判断任务对给定身份是否可见</summary>
        bool CanAccess(SysTasks task, TaskAccessIdentity identity);

        /// <summary>校验不通过时抛 CustomException（任务不存在 / 无权访问当前租户任务）</summary>
        void EnsureAccess(SysTasks task, TaskAccessIdentity identity);
    }
}