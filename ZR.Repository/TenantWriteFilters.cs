using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq.Expressions;
using ZR.Model;
using ZR.Model.AI;
using ZR.Model.System;
using ZR.Model.System.Model;

namespace ZR.Repository
{
    /// <summary>
    /// 主库共享表(IMainDbEntity)租户过滤表达式注册表。
    /// SqlSugar 的 QueryFilter 只作用于查询：实体更新不能用 EnableQueryFilter（会抛异常），
    /// 无 Where 条件的 Deleteable 启用过滤器还存在参数缺失问题；
    /// ZR.ServiceCore 的 TenantFilter.Apply 注册后，仓储层写操作可直接复用同一批表达式拼条件。
    /// </summary>
    public static class TenantWriteFilters
    {
        private static readonly ConcurrentDictionary<Type, LambdaExpression> _filters = new();
        private static readonly HashSet<Type> _protectedTypes = new()
        {
            typeof(SysUserMsg), typeof(SysFile), typeof(SysFileGroup), typeof(SysTasks),
            typeof(SysTasksLog), typeof(AiCallLog), typeof(AiAccessPolicy)
        };

        public static bool RequiresFilter<T>() => _protectedTypes.Contains(typeof(T));

        public static void Register<T>(Expression<Func<T, bool>> filter)
        {
            if (filter == null) throw new ArgumentNullException(nameof(filter));
            _filters[typeof(T)] = filter;
        }

        public static bool TryGet<T>(out Expression<Func<T, bool>> filter)
        {
            if (_filters.TryGetValue(typeof(T), out var lambda) && lambda is Expression<Func<T, bool>> typed)
            {
                filter = typed;
                return true;
            }
            filter = null;
            return false;
        }
    }
}
