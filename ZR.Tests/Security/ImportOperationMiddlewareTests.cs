using Infrastructure.Attribute;
using Infrastructure.Model;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Options;
using Moq;
using Xunit;
using ZR.Admin.WebApi.Controllers;
using ZR.Admin.WebApi.Controllers.Content;
using ZR.Admin.WebApi.Controllers.System;
using ZR.Infrastructure.Attribute;
using ZR.Mall.Controllers;
using ZR.ServiceCore.Middleware;

namespace ZR.Tests;

public class ImportOperationMiddlewareTests
{
    [Fact]
    public async Task 导入开关关闭_标注导入接口返回403且不继续执行()
    {
        var nextCalled = false;
        var middleware = CreateMiddleware(() => nextCalled = true, enabled: false);
        var context = CreateContext(withImportAttribute: true);

        await middleware.InvokeAsync(context);

        Assert.False(nextCalled);
        Assert.Equal(StatusCodes.Status403Forbidden, context.Response.StatusCode);
    }

    [Fact]
    public async Task 导入开关开启_标注导入接口正常放行()
    {
        var nextCalled = false;
        var middleware = CreateMiddleware(() => nextCalled = true, enabled: true);
        var context = CreateContext(withImportAttribute: true);

        await middleware.InvokeAsync(context);

        Assert.True(nextCalled);
    }

    [Fact]
    public async Task 导入开关关闭_普通接口不受影响()
    {
        var nextCalled = false;
        var middleware = CreateMiddleware(() => nextCalled = true, enabled: false);
        var context = CreateContext(withImportAttribute: false);

        await middleware.InvokeAsync(context);

        Assert.True(nextCalled);
    }

    [Fact]
    public void 导入开关默认开启()
    {
        Assert.True(new OptionsSetting().ImportSettings.Enabled);
    }

    [Theory]
    [InlineData(typeof(SysUserController), "ImportData")]
    [InlineData(typeof(CommonLangController), "ImportData")]
    [InlineData(typeof(ArticleController), "ImportData")]
    [InlineData(typeof(OrderController), "ImportData")]
    public void 所有导入接口均已标注ImportOperation(Type controllerType, string methodName)
    {
        var method = controllerType.GetMethod(methodName);

        Assert.NotNull(method);
        Assert.NotNull(method.GetCustomAttributes(typeof(ImportOperationAttribute), true).FirstOrDefault());
    }

    private static ImportOperationMiddleware CreateMiddleware(Action onNext, bool enabled)
    {
        var options = new Mock<IOptionsMonitor<OptionsSetting>>();
        options.SetupGet(x => x.CurrentValue).Returns(new OptionsSetting
        {
            ImportSettings = new ImportSettings { Enabled = enabled }
        });

        return new ImportOperationMiddleware(_ =>
        {
            onNext();
            return Task.CompletedTask;
        }, options.Object);
    }

    private static DefaultHttpContext CreateContext(bool withImportAttribute)
    {
        var context = new DefaultHttpContext();
        context.Request.Path = "/system/user/importData";
        context.Response.Body = new MemoryStream();

        var metadata = withImportAttribute
            ? new EndpointMetadataCollection(new ImportOperationAttribute())
            : new EndpointMetadataCollection();
        context.SetEndpoint(new Endpoint(_ => Task.CompletedTask, metadata, "import-test"));
        return context;
    }
}
