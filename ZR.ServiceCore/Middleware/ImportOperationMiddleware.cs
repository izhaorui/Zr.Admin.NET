using Infrastructure;
using Infrastructure.Attribute;
using Infrastructure.Enums;
using Infrastructure.Model;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Options;

namespace ZR.ServiceCore.Middleware
{
    /// <summary>
    /// 数据导入全局开关：对标注 [ImportOperation] 的接口统一检查 ImportSettings.Enabled。
    /// 关闭时返回 403，避免每个导入接口各写一份判断，也便于应急关闭全部导入入口。
    /// </summary>
    public class ImportOperationMiddleware
    {
        private static readonly NLog.Logger logger = NLog.LogManager.GetCurrentClassLogger();

        private readonly RequestDelegate _next;
        private readonly IOptionsMonitor<OptionsSetting> _options;

        public ImportOperationMiddleware(RequestDelegate next, IOptionsMonitor<OptionsSetting> options)
        {
            _next = next;
            _options = options;
        }

        public async Task InvokeAsync(HttpContext context)
        {
            var endpoint = context.GetEndpoint();
            if (endpoint?.Metadata.GetMetadata<ImportOperationAttribute>() == null)
            {
                await _next(context);
                return;
            }

            if (_options.CurrentValue?.ImportSettings?.Enabled != false)
            {
                await _next(context);
                return;
            }

            var path = context.Request.Path;
            logger.Warn($"数据导入功能已关闭，拦截请求：path={path}");
            context.Response.StatusCode = StatusCodes.Status403Forbidden;
            await context.Response.WriteAsJsonAsync(ApiResult.Error(ResultCode.FORBIDDEN, "当前系统已关闭数据导入功能"));
        }
    }
}
