using Infrastructure;
using Microsoft.AspNetCore.Http;

namespace ZR.ServiceCore.Middleware
{
    /// <summary>
    /// 演示模式只读闸门（演示环境唯一的写操作拦截点）。
    ///
    /// 为什么不放在 ActionPermissionFilter：
    /// 1) 过滤器只对标注了 [ActionPermissionFilter] 的 Action 生效，未标注的写接口（文件分组新增、
    ///    第三方绑定/解绑、SSO 换码、扫码登录等）完全不受控；
    /// 2) [AllowAnonymous] 端点在 JwtAuthMiddleware 里直接放行且不解析 JWT，过滤器拿到的 LoginUser 恒为 null，
    ///    整段校验被跳过 —— "匿名 + 权限过滤器" 等于不设防；
    /// 3) 过滤器只能靠权限串里是否含 add/edit/remove 等字样猜是不是写操作，改个权限编码即可绕过。
    ///
    /// 本中间件位于 UseRouting 之后、JwtAuthMiddleware 之前，按 HTTP 方法 + 显式路径清单判定，
    /// 对所有端点（含匿名端点）统一生效：
    /// - 写请求（非 GET/HEAD/OPTIONS）：默认拒绝，只放行会话必需接口（登录/登出/验证码/解锁等）；
    /// - 只读请求（GET/HEAD/OPTIONS）：默认放行，但"用 GET 伪装的写接口"与"日志/监控/密钥等敏感数据"由清单拦截。
    ///
    /// 清单可在 appsettings 的 DemoModeSettings 节点追加（内置清单不接受删除，避免配置误清空后失去保护）：
    ///   "DemoModeSettings": { "AllowedWritePaths": [ ... ], "DeniedReadPaths": [ ... ] }
    /// </summary>
    public class DemoModeMiddleware
    {
        private static readonly NLog.Logger logger = NLog.LogManager.GetCurrentClassLogger();

        private readonly RequestDelegate _next;

        /// <summary>
        /// 演示环境也必须能登录，否则演示站不可用。这些接口只操作会话与登录审计/实时连接/只读查询，不修改业务数据。
        /// "/login" 覆盖账号密码登录及 login/2fa/* 各分支。
        /// "/msgHub" 覆盖 SignalR 的 negotiate(POST) 与长轮询；Hub 目前只做在线转发，离线消息尚未持久化，不写库。
        /// </summary>
        private static readonly string[] DefaultAllowedWritePaths =
        [
            "/login",
            "/logout",
            "/msgHub",
            "/phoneLogin",
            "/checkMobile",     // 发送短信验证码：只写短信日志，不改业务数据
            "/verifyScan",      // 扫码状态轮询：只读缓存
            "/unlockscreen",    // 锁屏解锁：仅校验密码
            "/oauth/login",
            "/oauth/state",
            "/sso/token",
            // 字典批量读取：把字典类型集合放进 body 才用 POST（放 URL 会超长），服务端只查不写
            "/system/dict/data/types",
            "/system/dict/data/dicts",
        ];

        /// <summary>
        /// 敏感只读接口：演示账号（通常是 admin）能读到的日志、密钥、库结构类数据必须挡掉。
        /// 前缀匹配到 URL 段边界，"/system/tenant" 不会误伤 "/system/tenantInfo"。
        /// </summary>
        private static readonly string[] DefaultDeniedReadPaths =
        [
            "/monitor",             // 缓存键值、服务器信息、登录/操作/任务日志、在线用户
            "/system/SmscodeLog",   // 短信验证码日志（手机号）
            "/system/user/list",    // 用户列表（手机号、邮箱）
            "/system/dbSync",       // 库结构差异
            "/system/Tasks",        // 任务配置（SQL 文本、API 地址）及 start/stop/run
            "/tool/file",           // 文件管理
            // 代码生成：getDbList 会枚举 CodeGenDbConfig 所连实例上的全部库（Stage 指向内网库），
            // getTableList/column/{tableId} 继续暴露表与字段结构，synchDb 还是 GET 伪装的写接口。
            "/tool/gen"
        ];

        /// <summary>
        /// 用 GET 伪装成只读的写接口。根治需要前端配合改成 POST/PUT/DELETE，
        /// 在此之前按路径兜底，避免演示模式靠 HTTP 方法判定时漏放。
        /// </summary>
        private static readonly string[] DefaultDeniedReadPathsForWriteActions =
        [
            "/sendMsg",              // 企业消息测试：GET 但会真的发出消息
            "/Common/InitSeedData",  // 种子数据初始化（Debug）
            "/Common/UpdateSeedData",// 种子数据更新（Debug）
        ];

        private static string[] _allowedWritePaths;
        private static string[] _deniedReadPaths;
        private static readonly object _pathsLock = new();

        public DemoModeMiddleware(RequestDelegate next)
        {
            _next = next;
        }

        public async Task InvokeAsync(HttpContext context)
        {
            if (!AppSettings.Get<bool>("DemoMode"))
            {
                await _next(context);
                return;
            }

            // 未匹配到端点的请求（404）没有可保护的资源
            if (context.GetEndpoint() == null)
            {
                await _next(context);
                return;
            }

            var path = context.Request.Path;
            var method = context.Request.Method;
            var ip = HttpContextExtension.GetClientUserIp(context);

            if (IsReadMethod(method))
            {
                if (IsSensitiveRead(path))
                {
                    logger.Warn($"演示模式拦截敏感读取：method={method}, path={path}, ip={ip}");
                    await WriteForbidden(context, "演示模式 , 不允许查看该数据", jumpStatus: false);
                    return;
                }
            }
            else if (!MatchesAny(path, GetAllowedWritePaths()))
            {
                logger.Warn($"演示模式拦截写请求：method={method}, path={path}, ip={ip}");
                await WriteForbidden(context, "演示模式 , 不允许操作", jumpStatus: true);
                return;
            }

            await _next(context);
        }

        /// <summary>
        /// 只有 GET/HEAD/OPTIONS 视为幂等读取；其余方法（含 PATCH、TRACE 等）一律按写请求处理。
        /// </summary>
        private static bool IsReadMethod(string method)
            => HttpMethods.IsGet(method) || HttpMethods.IsHead(method) || HttpMethods.IsOptions(method);

        private static bool IsSensitiveRead(PathString path)
        {
            if (MatchesAny(path, GetDeniedReadPaths())) return true;

            // "保存排序" 在各模块都是 GET 写接口（菜单/文件分组/文章分类等）
            var value = path.Value ?? string.Empty;
            return value.EndsWith("/ChangeSort", StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>
        /// 前缀匹配按 URL 段边界，避免 "/login" 命中 "/logininfor" 这类同前缀不同段的路径。
        /// </summary>
        private static bool MatchesAny(PathString path, string[] prefixes)
        {
            foreach (var prefix in prefixes)
            {
                if (path.StartsWithSegments(prefix, StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }
            return false;
        }

        private static string[] GetAllowedWritePaths()
        {
            if (_allowedWritePaths != null) return _allowedWritePaths;

            lock (_pathsLock)
            {
                return _allowedWritePaths ??= MergeWithConfig("DemoModeSettings:AllowedWritePaths", DefaultAllowedWritePaths);
            }
        }

        private static string[] GetDeniedReadPaths()
        {
            if (_deniedReadPaths != null) return _deniedReadPaths;

            lock (_pathsLock)
            {
                return _deniedReadPaths ??= MergeWithConfig(
                    "DemoModeSettings:DeniedReadPaths",
                    [.. DefaultDeniedReadPaths, .. DefaultDeniedReadPathsForWriteActions]);
            }
        }

        /// <summary>
        /// 配置项为追加语义：内置清单始终生效，配置文件只能加不能减。
        /// </summary>
        private static string[] MergeWithConfig(string key, string[] defaults)
        {
            var extra = AppSettings.Get<string[]>(key);
            if (extra == null || extra.Length == 0) return defaults;

            // PathString.StartsWithSegments 要求前缀非空且以 '/' 开头，配置漏写斜杠会直接抛异常
            var normalized = extra
                .Where(p => !string.IsNullOrWhiteSpace(p))
                .Select(p => p.Trim())
                .Select(p => p.StartsWith('/') ? p : "/" + p)
                .Select(p => p.Length > 1 ? p.TrimEnd('/') : p);

            return defaults
                .Concat(normalized)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToArray();
        }

        /// <summary>
        /// 返回体与 ActionPermissionFilter 保持同一形状（HTTP 200 + body.code=403），
        /// 前端据此只提示不跳 403 页；jumpStatus 与原有语义一致：写操作 true、只读 false。
        /// </summary>
        private static Task WriteForbidden(HttpContext context, string msg, bool jumpStatus)
        {
            context.Response.StatusCode = StatusCodes.Status200OK;
            context.Response.ContentType = "application/json; charset=utf-8";
            return context.Response.WriteAsJsonAsync(new
            {
                code = (int)ResultCode.FORBIDDEN,
                msg,
                jumpStatus
            });
        }
    }
}