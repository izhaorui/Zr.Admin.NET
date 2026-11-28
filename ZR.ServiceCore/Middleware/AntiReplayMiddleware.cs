using Infrastructure.Cache;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using System.Net;
using System.Security.Cryptography;
using System.Text;

namespace ZR.ServiceCore.Middleware
{
    /// <summary>
    /// API 防重放中间件（等保 2.0 抗重放攻击）。
    ///
    /// 安全模型（v2）：
    /// 1. HMAC 签名：对 method|path|query|SHA256(body)|timestamp|nonce 做 HMAC-SHA256 签名，
    ///    攻击者即使替换 nonce+timestamp，没有签名密钥也无法伪造合法请求。
    /// 2. 强制要求：写请求必须带 X-Nonce / X-Timestamp / X-Signature 头，缺任何一项直接拒绝 403，
    ///    仅白名单路径（登录/验证码等无法提前获得密钥的端点）豁免。
    /// 3. 原子去重：通过 CacheStore.TrySet（Redis SET NX / 内存锁）确保 nonce 仅消费一次，消除竞态。
    /// 4. TTL 匹配：nonce 过期时间为窗口 2 倍（10 分钟），防时钟偏差导致窗口内 nonce 提前过期。
    /// 5. 分布式兼容：CacheStore 自动检测 Redis/内存后端，多节点共享 nonce 集合。
    ///
    /// 全局开关：
    /// - appsettings.json 中 "AntiReplay:Enabled": true 开启，默认 false（关闭）。
    /// - 环境变量 AntiReplay__Enabled=true 同理。
    /// - 开关关闭时中间件透传所有请求，不做任何校验。
    /// </summary>
    public class AntiReplayMiddleware
    {
        private readonly RequestDelegate _next;
        private readonly ILogger<AntiReplayMiddleware> _logger;
        private readonly bool _enabled;

        /// <summary>nonce 过期时间（分钟），为时间窗口的 2 倍</summary>
        private const int NonceTtlMinutes = 10;
        /// <summary>时间偏差容忍窗口（分钟）</summary>
        private const double SlidingWindowMinutes = 5;
        private static readonly string NoncePrefix = "ANTIREPLAY_NONCE_";

        private static readonly HashSet<string> SkipMethods = new(StringComparer.OrdinalIgnoreCase)
        {
            HttpMethods.Get, HttpMethods.Head, HttpMethods.Options
        };

        /// <summary>
        /// 白名单路径：这些端点来自匿名入口（登录/验证码/注册/扫码/第三方登录/SSO），
        /// 客户端此时尚未获得签名密钥，无法提供有效签名，直接放行。
        /// 登录路径自身有验证码/锁定/IP 限流等多层防护。
        /// <para>
        /// 注意：上述控制器均无类级 [Route] 前缀，实际路由是根级路径（如 /login、/PhoneLogin），
        /// 不是 /api/login；同时保留带 /api 前缀的条目，兼容反向代理保留前缀的部署。
        /// </para>
        /// </summary>
        private static readonly HashSet<string> WhitelistPaths = new(StringComparer.OrdinalIgnoreCase)
        {
            // 实际根级路由（前端经 /dev-api 代理后即为下列路径）
            "/login",
            "/logout",                       // 注销允许匿名，token 可能已过期但用户需要正常退出
            "/PhoneLogin",
            "/phoneBind",
            "/register",
            "/checkMobile",
            "/verifyScan",
            "/login/2fa/verify",
            "/login/2fa/webauthn/options",
            "/login/2fa/webauthn/verify",
            "/oauth/state",
            "/oauth/login",
            "/sso/token",                    // 外部系统服务端用授权码换用户信息，无法持有签名密钥
            // 兼容反向代理保留 /api 前缀的部署
            "/api/login",
            "/api/logout",
            "/api/phoneLogin",
            "/api/phoneBind",
            "/api/register",
            "/api/checkMobile",
            "/api/verifyScan",
            "/api/login/2fa/verify",
            "/api/login/2fa/webauthn/options",
            "/api/login/2fa/webauthn/verify",
            "/api/oauth/state",
            "/api/oauth/login",
            "/api/sso/token"
        };

        /// <summary>
        /// 白名单路径前缀：SignalR 的协商与传输走 POST，由 signalr 客户端驱动，
        /// 无法附带自定义签名头，必须整体放行。
        /// </summary>
        private static readonly string[] WhitelistPrefixes = { "/msgHub" };

        // HMAC 签名密钥：服务启动时懒加载生成（32 字节 CSPRNG），重启后重新生成，
        // 已登录客户端需重新登录获取新密钥。
        private static byte[]? _hmacKey;
        private static readonly object _hmacLock = new();

        /// <summary>
        /// 当前生效的 HMAC 签名密钥（Base64）。
        /// 供登录、GetInfo 等接口返回给客户端，客户端用此密钥签名后续写请求。
        /// </summary>
        public static string HmacKeyBase64
        {
            get
            {
                if (_hmacKey != null) return Convert.ToBase64String(_hmacKey);
                lock (_hmacLock)
                {
                    if (_hmacKey != null) return Convert.ToBase64String(_hmacKey);
                    _hmacKey = new byte[32];
                    RandomNumberGenerator.Fill(_hmacKey);
                    return Convert.ToBase64String(_hmacKey);
                }
            }
        }

        public AntiReplayMiddleware(RequestDelegate next, ILogger<AntiReplayMiddleware> logger, IConfiguration configuration)
        {
            _next = next;
            _logger = logger;
            _enabled = configuration.GetValue("AntiReplay:Enabled", false);
        }

        public async Task Invoke(HttpContext context)
        {
            // 0) 全局开关：关闭时透传所有请求
            if (!_enabled)
            {
                await _next(context);
                return;
            }

            // 1) 幂等方法（GET/HEAD/OPTIONS）放行
            if (SkipMethods.Contains(context.Request.Method))
            {
                await _next(context);
                return;
            }

            // 2) 白名单路径放行（登录/验证码等无法提前获得签名密钥的匿名端点、
            //    以及 SignalR 这类无法自定义请求头的传输）
            string requestPath = context.Request.Path.Value ?? string.Empty;
            if (WhitelistPaths.Contains(requestPath)
                || WhitelistPrefixes.Any(prefix => requestPath.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)))
            {
                await _next(context);
                return;
            }

            // 3) 读取防重放请求头——缺任何一项直接拒绝（不再有"无头放行"兜底）
            string reqNonce = context.Request.Headers["X-Nonce"].FirstOrDefault() ?? string.Empty;
            string reqTimestamp = context.Request.Headers["X-Timestamp"].FirstOrDefault() ?? string.Empty;
            string reqSignature = context.Request.Headers["X-Signature"].FirstOrDefault() ?? string.Empty;

            if (string.IsNullOrEmpty(reqNonce) || string.IsNullOrEmpty(reqTimestamp) || string.IsNullOrEmpty(reqSignature))
            {
                _logger.LogWarning("AntiReplay: 缺少防重放头 method={Method} path={Path}",
                    context.Request.Method, context.Request.Path);
                await WriteReject(context, HttpStatusCode.Forbidden, "缺少防重放请求头 (X-Nonce / X-Timestamp / X-Signature)");
                return;
            }

            // 4) nonce 格式校验
            if (!Guid.TryParse(reqNonce, out Guid nonce) || nonce == Guid.Empty)
            {
                _logger.LogWarning("AntiReplay: nonce 格式无效 path={Path}", context.Request.Path);
                await WriteReject(context, HttpStatusCode.BadRequest, "nonce 格式无效，需要 UUID v4");
                return;
            }

            // 5) 时间戳窗口校验
            if (!long.TryParse(reqTimestamp, out long clientTs))
            {
                _logger.LogWarning("AntiReplay: timestamp 格式无效 path={Path}", context.Request.Path);
                await WriteReject(context, HttpStatusCode.BadRequest, "timestamp 格式无效，需要 Unix 毫秒");
                return;
            }

            long serverTs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            double diffMinutes = Math.Abs(serverTs - clientTs) / 60_000.0;
            if (diffMinutes > SlidingWindowMinutes)
            {
                _logger.LogWarning("AntiReplay: timestamp 偏差过大 diff={Diff:F1}min path={Path}",
                    diffMinutes, context.Request.Path);
                await WriteReject(context, HttpStatusCode.BadRequest, "请求时间戳偏差过大（±5 分钟内）");
                return;
            }

            // 6) 计算请求体 SHA256（需要 EnableBuffering 以便后续模型绑定可重新读取）
            string bodyHash = await ComputeBodyHashAsync(context);

            // 7) 验证 HMAC-SHA256 签名
            //    签名串：method|path|query|SHA256(body)|timestamp|nonce
            string payload = string.Concat(
                context.Request.Method.ToUpperInvariant(), "|",
                context.Request.Path.Value ?? "", "|",
                context.Request.QueryString.Value ?? "", "|",
                bodyHash, "|",
                reqTimestamp, "|",
                reqNonce);

            string expectedSig = ComputeHmac(payload);
            if (!CryptographicEquals(reqSignature, expectedSig))
            {
                _logger.LogWarning("AntiReplay: 签名校验失败 path={Path}", context.Request.Path);
                await WriteReject(context, HttpStatusCode.Forbidden, "请求签名校验失败");
                return;
            }

            // 8) 原子 nonce 去重：CacheStore.TrySet 在 Redis 端为 SET NX EX，内存端持锁串行
            string cacheKey = $"{NoncePrefix}{nonce}";
            if (!CacheStore.Default.TrySet(cacheKey, "1", NonceTtlMinutes))
            {
                _logger.LogWarning("AntiReplay: nonce 已消费（重放） path={Path}", context.Request.Path);
                await WriteReject(context, HttpStatusCode.Conflict, "请求重放");
                return;
            }

            await _next(context);
        }

        /// <summary>
        /// 计算请求体的 SHA256 哈希。
        /// 启用 request buffering 以保证后续模型绑定可以重新读取 Body 流。
        /// </summary>
        private static async Task<string> ComputeBodyHashAsync(HttpContext context)
        {
            context.Request.EnableBuffering();
            if (context.Request.ContentLength == null || context.Request.ContentLength == 0)
                return string.Empty;

            var hash = await SHA256.HashDataAsync(context.Request.Body);
            context.Request.Body.Position = 0;
            return HexEncode(hash);
        }

        /// <summary>
        /// 计算 HMAC-SHA256 签名并返回小写 hex。
        /// </summary>
        private string ComputeHmac(string payload)
        {
            byte[] hash = HMACSHA256.HashData(Convert.FromBase64String(HmacKeyBase64), Encoding.UTF8.GetBytes(payload));
            return HexEncode(hash);
        }

        /// <summary>
        /// 常量时间字符串比较，防时序侧信道。
        /// </summary>
        private static bool CryptographicEquals(string a, string b)
        {
            if (a.Length != b.Length) return false;
            int diff = 0;
            for (int i = 0; i < a.Length; i++)
                diff |= a[i] ^ b[i];
            return diff == 0;
        }

        private static string HexEncode(byte[] bytes)
        {
            return BitConverter.ToString(bytes).Replace("-", "").ToLowerInvariant();
        }

        private static async Task WriteReject(HttpContext context, HttpStatusCode code, string msg)
        {
            context.Response.StatusCode = (int)code;
            context.Response.ContentType = "application/json";
            var body = JsonConvert.SerializeObject(new { code = (int)code, msg });
            await context.Response.WriteAsync(body);
        }
    }
}