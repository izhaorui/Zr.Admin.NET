using System;
using System.Collections.Generic;
using System.Reflection;
using Microsoft.AspNetCore.Mvc;
using Xunit;
using ZR.Admin.WebApi.Controllers.monitor;
using ZR.ServiceCore.Middleware;
using ZR.ServiceCore.Signalr;

namespace ZR.Tests
{
    public class SysUserOnlineSecurityTests
    {
        [Fact]
        public void 在线用户列表接口要求列表权限()
        {
            var list = typeof(SysUserOnlineController).GetMethod(nameof(SysUserOnlineController.Index));
            Assert.NotNull(list);
            Assert.Equal("list", list.GetCustomAttribute<HttpGetAttribute>().Template);
            Assert.Equal("monitor:online:list", list.GetCustomAttribute<ActionPermissionFilter>().Permission);
        }

        [Fact]
        public void 在线用户脱敏视图隐藏IP与设备指纹()
        {
            var onlineUser = new OnlineUsers("conn-1", "admin", 1, "192.168.1.100", "Chrome")
            {
                ClientId = "abcdef1234567890",
                Uuid = "WindowsChrome1.2.3.4",
                Location = "上海",
                TenantId = "0"
            };

            var masked = onlineUser.ToSafeView(false);
            Assert.Equal("conn-1", masked.ConnnectionId);
            Assert.Equal(1, masked.Userid);
            Assert.Equal("admin", masked.Name);
            Assert.Equal("192.168.*.*", masked.UserIP);
            Assert.Equal("abcdef****", masked.ClientId);
            Assert.Equal("Window****", masked.Uuid);
            Assert.Equal(onlineUser.LoginTime, masked.LoginTime);

            var withIpPerm = onlineUser.ToSafeView(true);
            Assert.Equal("192.168.1.100", withIpPerm.UserIP);
            // 设备指纹不属于可放宽的敏感权限，始终脱敏
            Assert.Equal("abcdef****", withIpPerm.ClientId);
            Assert.Equal("Window****", withIpPerm.Uuid);
        }

        [Fact]
        public void 在线人数广播载荷脱敏IP与设备指纹()
        {
            var client = new OnlineUsers("conn-1", "admin", 1, "192.168.1.100", "Chrome")
            {
                ClientId = "abcdef1234567890",
                Uuid = "WindowsChrome1.2.3.4"
            };
            var leaveUser = new OnlineUsers("conn-2", "user", 2, "10.0.0.8", "Firefox")
            {
                ClientId = "device-99887766",
                Uuid = "LinuxFirefox10.0.0.8"
            };

            var payload = MessageHub.BuildOnlineNumPayload(new List<OnlineUsers> { client }, leaveUser);

            var onlineClients = (List<OnlineUsers>)payload.GetType().GetProperty("OnlineClients").GetValue(payload);
            var leave = (OnlineUsers)payload.GetType().GetProperty("leaveUser").GetValue(payload);
            Assert.Single(onlineClients);
            Assert.Equal("192.168.*.*", onlineClients[0].UserIP);
            Assert.Equal("abcdef****", onlineClients[0].ClientId);
            Assert.Equal("Window****", onlineClients[0].Uuid);
            Assert.Equal("10.0.*.*", leave.UserIP);
            Assert.Equal("device****", leave.ClientId);
            Assert.Equal("LinuxF****", leave.Uuid);
        }
    }
}
