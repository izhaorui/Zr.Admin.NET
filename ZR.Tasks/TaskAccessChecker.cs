using System;
using System.Linq;
using Infrastructure;
using Infrastructure.Attribute;
using ZR.Model.System;

namespace ZR.Tasks
{
    /// <summary>
    /// 计划任务访问校验实现。判定顺序与 TasksController 原逻辑保持一致：
    /// 管理员全量 → 租户精确匹配 → 通配 "*" → 逗号列表包含。
    /// 注意 task.TenantId 为空时仅管理员可见（与原行为一致）。
    /// </summary>
    [AppService(ServiceType = typeof(ITaskAccessChecker), ServiceLifetime = LifeTime.Transient)]
    public class TaskAccessChecker : ITaskAccessChecker
    {
        public bool CanAccess(SysTasks task, TaskAccessIdentity identity)
        {
            if (task == null || identity == null) return false;
            if (identity.IsAdmin) return true;

            // 精确匹配：未启用多租户时任务与身份都落在系统库 ConfigId 上
            if (string.Equals(task.TenantId, identity.TenantId, StringComparison.OrdinalIgnoreCase)) return true;

            // 通配任务：所有租户可见
            if (task.TenantId == "*") return true;

            // 逗号列表（"t1,t2"）：SQL 表达式无法翻译，只能内存判定
            if (task.TenantId != null && identity.TenantId != null)
            {
                var parts = task.TenantId.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
                if (parts.Contains(identity.TenantId, StringComparer.OrdinalIgnoreCase)) return true;
            }

            return false;
        }

        public void EnsureAccess(SysTasks task, TaskAccessIdentity identity)
        {
            if (task == null) throw new CustomException("任务不存在");
            if (!CanAccess(task, identity)) throw new CustomException("无权访问当前租户任务");
        }
    }
}