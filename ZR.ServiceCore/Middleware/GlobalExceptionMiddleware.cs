using Infrastructure;
using Infrastructure.Attribute;
using Infrastructure.Cache;
using Infrastructure.Model;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.Extensions.DependencyInjection;
using NLog;
using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.RegularExpressions;
using ZR.Common;
using ZR.Infrastructure.Helper;
using ZR.Infrastructure.IPTools;
using ZR.Model.System;
using ZR.ServiceCore.Services;
using textJson = System.Text.Json;

namespace ZR.ServiceCore.Middleware
{
    /// <summary>
    /// 全局异常处理中间件
    /// 调用 app.UseMiddlewareGlobalExceptionMiddleware>();
    /// </summary>
    public class GlobalExceptionMiddleware
    {
        private readonly RequestDelegate next;
        // 注意：不要在此处注入 ISysOperLogService。它是瞬态服务，而中间件在应用生命周期内只构造一次，
        // 构造注入会把该实例及其依赖（SqlSugar 上下文）永久捕获并跨请求共享（captive dependency）。
        // 改为在异常处理时从当前请求作用域解析，见 HandleExceptionAsync。

        static readonly Logger Logger = LogManager.GetCurrentClassLogger();
        private static readonly textJson.JsonSerializerOptions JsonOptions = new()
        {
            Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
            PropertyNamingPolicy = textJson.JsonNamingPolicy.CamelCase,
            WriteIndented = true
        };

        /// <summary>
        /// 
        /// </summary>
        /// <param name="next"></param>
        /// <remarks>
        /// 构造函数只接受 next：日志服务是瞬态的，若在此处注入会被中间件永久捕获（captive dependency），
        /// 因此改为在 HandleExceptionAsync 中按请求作用域解析。
        /// </remarks>
        public GlobalExceptionMiddleware(RequestDelegate next)
        {
            this.next = next;
        }

        public async Task Invoke(HttpContext context)
        {
            try
            {
                await next(context);
            }
            catch (Exception ex)
            {
                await HandleExceptionAsync(context, ex);
            }
        }

        private async Task HandleExceptionAsync(HttpContext context, Exception ex)
        {
            LogLevel logLevel = LogLevel.Info;
            int code = (int)ResultCode.GLOBAL_ERROR;
            string msg;
            string error = string.Empty;
            bool notice = true;
            bool isSystemError = false;
            //自定义异常
            if (ex is CustomException customException)
            {
                code = customException.Code;
                msg = customException.Message;
                error = customException.LogMsg;
                notice = customException.Notice;
            }
            else if (ex is ArgumentException)//参数异常
            {
                code = (int)ResultCode.PARAM_ERROR;
                msg = ex.Message;
            }
            else
            {
                var q1 = "Exception has been thrown by the target of an invocation";
                var an1 = string.Empty;
                if (ex.Message.Contains(q1))
                {
                    an1 = $"====请查看issue：https://gitee.com/izory/ZrAdminNetCore/issues/I6S4DZ";
                }
                msg = "服务器好像出了点问题，请联系系统管理员...";
                error = $"异常原因：{ex.Message}{an1}";
                logLevel = LogLevel.Error;
                isSystemError = true;
                context.Response.StatusCode = 500;
            }

            ApiResult apiResult = new(code, msg);
#if DEBUG
            if (logLevel == LogLevel.Error)
            {
                apiResult.Add("error", error);
            }
#endif
            string responseResult = textJson.JsonSerializer.Serialize(apiResult, JsonOptions);
            string ip = HttpContextExtension.GetClientUserIp(context);
            var ip_info = IpTool.Search(ip);
            string operLocation = ip_info == null ? string.Empty : $"{ip_info.Province} {ip_info.City}";
            string errorMessage = string.IsNullOrWhiteSpace(error) ? msg : error;
            // 写入数据库操作日志 / 推送企业微信时做脱敏，避免泄露连接字符串、凭据及内网 IP
            string safeErrorMessage = SanitizeErrorMessage(errorMessage);

            SysOperLog sysOperLog = new()
            {
                Status = 1,
                OperIp = ip,
                UserId = context.GetUId(),
                OperUrl = HttpContextExtension.GetRequestUrl(context),
                RequestMethod = context.Request.Method,
                JsonResult = responseResult,
                ErrorMsg = safeErrorMessage,
                OperName = HttpContextExtension.GetName(context),
                OperLocation = operLocation,
                OperTime = DateTime.Now,
                OperParam = HttpContextExtension.GetRequestValue(context, context.Request.Method)
            };
            var endpoint = GetEndpoint(context);
            if (endpoint != null)
            {
                var logAttribute = endpoint.Metadata.GetMetadata<LogAttribute>();
                if (logAttribute != null)
                {
                    sysOperLog.BusinessType = (int)logAttribute.BusinessType;
                    sysOperLog.Title = logAttribute?.Title;
                    sysOperLog.OperParam = logAttribute.IsSaveRequestData ? sysOperLog.OperParam : "";
                    sysOperLog.JsonResult = logAttribute.IsSaveResponseData ? sysOperLog.JsonResult : "";
                }
            }
            LogEventInfo ei = new(logLevel, "GlobalExceptionMiddleware", errorMessage)
            {
                Exception = ex,
                Message = errorMessage
            };
            ei.Properties["status"] = 1;//走正常返回都是通过走GlobalExceptionFilter不通过
            ei.Properties["jsonResult"] = responseResult;
            ei.Properties["requestParam"] = sysOperLog.OperParam;
            ei.Properties["user"] = sysOperLog.OperName;

            Logger.Log(ei);
            if (!context.Response.HasStarted)
            {
                context.Response.ContentType = "application/json;charset=utf-8";
                await context.Response.WriteAsync(responseResult, System.Text.Encoding.UTF8);
            }

            try
            {
                // 从当前请求作用域解析：瞬态服务及其依赖按请求创建与释放，不会被中间件长期持有
                context.RequestServices.GetService<ISysOperLogService>()?.InsertOperlog(sysOperLog);
            }
            catch (Exception logEx)
            {
                Logger.Error(logEx, "记录操作日志失败");
            }

            if (!notice) return;
            // 业务校验异常（CustomException/参数异常）默认不推送，避免账号锁、第三方登录未启用等正常业务拒绝刷屏；按需开启
            bool notifyBusiness = GetConfigBool(false, "WxCorp", "NotifyBusinessException");
            if (!isSystemError && !notifyBusiness)
            {
                return;
            }
            // 相同异常冷却去重，避免异常风暴触发企业微信接口限频
            int cooldownMinutes = GetConfigInt(5, "WxCorp", "NotifyCooldownMinutes");
            if (cooldownMinutes > 0)
            {
                string cooldownKey = $"zr:exception:notify:{BuildNoticeCooldownKey(sysOperLog, msg, safeErrorMessage)}";
                if (!CacheStore.Default.TrySet(cooldownKey, 1, cooldownMinutes))
                {
                    Logger.Debug($"重复异常通知处于冷却期，跳过推送：url={sysOperLog.OperUrl}, msg={msg}");
                    return;
                }
            }
            try
            {
                string noticeTitle = isSystemError ? "系统异常" : "业务异常";
                string errorMsg = BuildNoticeContent(sysOperLog, msg, safeErrorMessage, context.TraceIdentifier);
                // 后台发送，避免推送占用异常响应/日志写入线程
                WxNoticeHelper.SendMsgBackground(noticeTitle, errorMsg, msgType: WxNoticeHelper.MsgType.markdown);
            }
            catch (Exception noticeEx)
            {
                Logger.Error(noticeEx, "发送异常通知失败");
            }
        }

        /// <summary>
        /// 构造企业微信 markdown 异常通知内容：字段值做 markdown 转义与空值兜底，
        /// 错误详情仅在摘要与原文不一致时追加（避免 "错误信息" 重复两遍）。
        /// </summary>
        private static string BuildNoticeContent(SysOperLog operLog, string msg, string detail, string traceId)
        {
            var sb = new StringBuilder();
            sb.AppendLine($"> 时间：{DateTime.Now:yyyy-MM-dd HH:mm:ss}");
            string operName = string.IsNullOrWhiteSpace(operLog.OperName) ? "未登录/匿名" : operLog.OperName;
            sb.AppendLine($"> 操作人：{WxNoticeHelper.EscapeMarkdown(operName)}");

            string ip = string.IsNullOrWhiteSpace(operLog.OperIp) ? "未知" : operLog.OperIp;
            string location = string.IsNullOrWhiteSpace(operLog.OperLocation) ? "" : $"({operLog.OperLocation})";
            sb.AppendLine($"> 操作地区：{WxNoticeHelper.EscapeMarkdown(ip + location)}");

            string module = string.IsNullOrWhiteSpace(operLog.Title) ? "-" : operLog.Title;
            sb.AppendLine($"> 操作模块：{WxNoticeHelper.EscapeMarkdown(module)}");

            string method = string.IsNullOrWhiteSpace(operLog.RequestMethod) ? "" : $"{operLog.RequestMethod} ";
            string url = string.IsNullOrWhiteSpace(operLog.OperUrl) ? "-" : operLog.OperUrl;
            sb.AppendLine($"> 操作地址：{WxNoticeHelper.EscapeMarkdown($"{method}{url}")}");
            sb.AppendLine($"> 错误信息：{WxNoticeHelper.EscapeMarkdown(msg)}");
            if (!string.IsNullOrWhiteSpace(traceId))
            {
                sb.AppendLine($"> 请求标识：{WxNoticeHelper.EscapeMarkdown(traceId)}");
            }

            if (!string.Equals(detail, msg, StringComparison.Ordinal))
            {
                const int detailMaxBytes = 800;
                string trimmed = WxNoticeHelper.TruncateUtf8(detail, detailMaxBytes);
                string[] lines = trimmed.Replace("\r\n", "\n").Split('\n');
                for (int i = 0; i < lines.Length; i++)
                {
                    string line = WxNoticeHelper.EscapeMarkdown(lines[i], singleLine: false);
                    sb.AppendLine(i == 0 ? $"> 错误详情：{line}" : $"> {line}");
                }
            }
            return sb.ToString().TrimEnd();
        }

        private static bool GetConfigBool(bool defaultValue, params string[] sections)
        {
            return bool.TryParse(AppSettings.App(sections), out bool result) ? result : defaultValue;
        }

        private static int GetConfigInt(int defaultValue, params string[] sections)
        {
            return int.TryParse(AppSettings.App(sections), out int result) ? result : defaultValue;
        }

        private static string BuildNoticeCooldownKey(SysOperLog operLog, string msg, string detail)
        {
            string raw = $"{operLog.RequestMethod}|{operLog.OperUrl}|{msg}|{detail}";
            byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes(raw));
            return Convert.ToHexString(hash, 0, 8).ToLowerInvariant();
        }

        /// <summary>
        /// 脱敏异常信息：抹掉连接字符串中的敏感键值(密码/账号/库名等)、内网 IP，
        /// 防止数据库连不上等异常将 Server=xxx;Password=xxx 或内网地址泄露到操作日志/通知中。
        /// 服务端 NLog 仍记录完整信息用于排错。
        /// </summary>
        private static readonly Regex ConnStrKeyRegex = new(
            @"(\b(?:Server|Data\s*Source|Address|Addr|Network\s*Address|Database|Initial\s*Catalog|User\s*ID|Uid|User|Password|Pwd|Integrated\s*Security)\s*=\s*)([^;""']+)",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        private static readonly Regex IpRegex = new(
            @"\b(?:\d{1,3}\.){3}\d{1,3}(?::\d+)?\b",
            RegexOptions.Compiled);

        private static readonly Regex PhoneRegex = new(
            @"(?<!\d)1[3-9]\d{9}(?!\d)",
            RegexOptions.Compiled);

        private static readonly Regex EmailRegex = new(
            @"[A-Za-z0-9._%+-]+@[A-Za-z0-9.-]+\.[A-Za-z]{2,}",
            RegexOptions.Compiled);

        private static string SanitizeErrorMessage(string message)
        {
            if (string.IsNullOrWhiteSpace(message)) return message;
            message = ConnStrKeyRegex.Replace(message, m => $"{m.Groups[1].Value}***");
            message = IpRegex.Replace(message, "***.***.***.***");
            message = PhoneRegex.Replace(message, m => MaskUtil.MaskPhone(m.Value));
            message = EmailRegex.Replace(message, m => MaskUtil.MaskEmail(m.Value));
            return message;
        }

        public static Endpoint GetEndpoint(HttpContext context)
        {
            if (context == null)
            {
                throw new ArgumentNullException(nameof(context));
            }

            return context.Features.Get<IEndpointFeature>()?.Endpoint;
        }
    }
}
