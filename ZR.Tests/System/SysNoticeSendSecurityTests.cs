using System;
using System.Collections.Generic;
using System.Linq.Expressions;
using System.Threading;
using System.Threading.Tasks;
using Infrastructure;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.Configuration;
using Moq;
using Xunit;
using ZR.Admin.WebApi.Controllers.System;
using ZR.Model.System;
using ZR.ServiceCore.Services;
using ZR.ServiceCore.Signalr;

namespace ZR.Tests
{
    [Collection("WfTests")]
    public class SysNoticeSendSecurityTests
    {
        private static IConfiguration BuildConfig(bool tenantEnabled)
        {
            return new ConfigurationBuilder()
                .AddInMemoryCollection(new Dictionary<string, string>
                {
                    { "TenantSettings:UseTenant", tenantEnabled ? "true" : "false" }
                })
                .Build();
        }

        private static (SysNoticeController controller, Mock<IHubClients> hubClients, Mock<IClientProxy> clientProxy) CreateController()
        {
            var clientProxy = new Mock<IClientProxy>();
            clientProxy
                .Setup(c => c.SendCoreAsync(It.IsAny<string>(), It.IsAny<object[]>(), It.IsAny<CancellationToken>()))
                .Returns(Task.CompletedTask);

            var hubClients = new Mock<IHubClients>();
            hubClients.Setup(c => c.All).Returns(clientProxy.Object);
            hubClients.Setup(c => c.Group(It.IsAny<string>())).Returns(clientProxy.Object);

            var hubContext = new Mock<IHubContext<MessageHub>>();
            hubContext.Setup(h => h.Clients).Returns(hubClients.Object);

            var noticeService = new Mock<ISysNoticeService>();
            noticeService
                .Setup(s => s.GetFirst(It.IsAny<Expression<Func<SysNotice, bool>>>()))
                .Returns(new SysNotice
                {
                    NoticeId = 1,
                    NoticeTitle = "测试公告",
                    NoticeContent = "内容",
                    Status = 0
                });

            var controller = new SysNoticeController(noticeService.Object, hubContext.Object);
            return (controller, hubClients, clientProxy);
        }

        [Fact]
        public async Task 多租户模式发送公告仅推送到当前租户分组()
        {
            IConfiguration configuration = InternalApp.Configuration;
            string currentTenantId = TenantContext.CurrentTenantId;
            try
            {
                InternalApp.Configuration = BuildConfig(tenantEnabled: true);
                TenantContext.CurrentTenantId = "9";

                var (controller, hubClients, clientProxy) = CreateController();
                await controller.SendNotice(1);

                hubClients.Verify(c => c.Group("tenant_9"), Times.Once);
                hubClients.Verify(c => c.All, Times.Never);
                clientProxy.Verify(
                    c => c.SendCoreAsync(HubsConstant.ReceiveNotice, It.Is<object[]>(a => a.Length == 2), It.IsAny<CancellationToken>()),
                    Times.Once);
            }
            finally
            {
                InternalApp.Configuration = configuration;
                TenantContext.CurrentTenantId = currentTenantId;
            }
        }

        [Fact]
        public async Task 非多租户模式发送公告保持全员广播()
        {
            IConfiguration configuration = InternalApp.Configuration;
            string currentTenantId = TenantContext.CurrentTenantId;
            try
            {
                InternalApp.Configuration = BuildConfig(tenantEnabled: false);
                TenantContext.CurrentTenantId = null;

                var (controller, hubClients, clientProxy) = CreateController();
                await controller.SendNotice(1);

                hubClients.Verify(c => c.All, Times.Once);
                hubClients.Verify(c => c.Group(It.IsAny<string>()), Times.Never);
                clientProxy.Verify(
                    c => c.SendCoreAsync(HubsConstant.ReceiveNotice, It.Is<object[]>(a => a.Length == 2), It.IsAny<CancellationToken>()),
                    Times.Once);
            }
            finally
            {
                InternalApp.Configuration = configuration;
                TenantContext.CurrentTenantId = currentTenantId;
            }
        }
    }
}
