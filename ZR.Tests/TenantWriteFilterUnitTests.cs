using System;
using Infrastructure;
using Xunit;
using ZR.Model.AI;
using ZR.Model.System.Tenant;
using ZR.Repository;
using ZR.ServiceCore.SqlSugar;

namespace ZR.Tests
{
    public class TenantWriteFilterUnitTests
    {
        [Fact]
        public void 写入保护清单覆盖所有租户过滤实体()
        {
            var method = typeof(TenantWriteFilters).GetMethod(nameof(TenantWriteFilters.RequiresFilter));
            foreach (var type in TenantFilter.FilteredEntityTypes)
            {
                Assert.True((bool)method.MakeGenericMethod(type).Invoke(null, null), type.Name);
            }
            Assert.False(TenantWriteFilters.RequiresFilter<SysTenant>());
        }

        [Fact]
        public void 策略写入过滤区分租户策略和全局策略()
        {
            var previousTenant = TenantContext.CurrentTenantId;
            try
            {
                var canWrite = TenantFilter.AiAccessPolicyWriteFilter().Compile();
                TenantContext.CurrentTenantId = "t1";
                Assert.True(canWrite(new AiAccessPolicy { TenantId = "t1", ScopeType = "role" }));
                Assert.True(canWrite(new AiAccessPolicy { TenantId = "t1", ScopeType = "user" }));
                Assert.False(canWrite(new AiAccessPolicy { TenantId = "t1", ScopeType = "tenant" }));
                Assert.False(canWrite(new AiAccessPolicy { TenantId = "", ScopeType = "global" }));
                Assert.False(canWrite(new AiAccessPolicy { TenantId = "t2", ScopeType = "role" }));

                TenantContext.CurrentTenantId = App.MainDbConfigId;
                Assert.True(canWrite(new AiAccessPolicy { TenantId = "", ScopeType = "global" }));
                Assert.True(canWrite(new AiAccessPolicy { TenantId = "t2", ScopeType = "tenant" }));
            }
            finally
            {
                TenantContext.CurrentTenantId = previousTenant;
            }
        }
    }
}
