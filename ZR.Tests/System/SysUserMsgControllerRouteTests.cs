using System;
using System.Linq;
using System.Reflection;
using Microsoft.AspNetCore.Mvc;
using Xunit;
using ZR.Admin.WebApi.Controllers.System;
using ZR.ServiceCore.Middleware;
using ZR.ServiceCore.Services;

namespace ZR.Tests
{
    public class SysUserMsgControllerRouteTests
    {
        [Fact]
        public void 清空接口已移除_指定消息删除权限保留()
        {
            var methods = typeof(SysUserMsgController).GetMethods(BindingFlags.Instance | BindingFlags.Public | BindingFlags.DeclaredOnly);
            Assert.DoesNotContain(methods, method => method.GetCustomAttributes<HttpDeleteAttribute>()
                .Any(attribute => string.Equals(attribute.Template, "clean", StringComparison.OrdinalIgnoreCase)));
            Assert.Null(typeof(ISysUserMsgService).GetMethod("TruncateSysUserMsg"));

            var delete = typeof(SysUserMsgController).GetMethod(nameof(SysUserMsgController.DeleteSysUserMsg));
            Assert.Equal("delete/{ids}", delete.GetCustomAttribute<HttpDeleteAttribute>().Template);
            Assert.Equal("usermsg:delete", delete.GetCustomAttribute<ActionPermissionFilter>().Permission);
        }

        [Fact]
        public void 导出接口和服务方法已移除()
        {
            var methods = typeof(SysUserMsgController).GetMethods(BindingFlags.Instance | BindingFlags.Public | BindingFlags.DeclaredOnly);
            Assert.DoesNotContain(methods, method => method.GetCustomAttributes<HttpGetAttribute>()
                .Any(attribute => string.Equals(attribute.Template, "export", StringComparison.OrdinalIgnoreCase)));
            Assert.Null(typeof(ISysUserMsgService).GetMethod("ExportList"));
        }
    }
}
