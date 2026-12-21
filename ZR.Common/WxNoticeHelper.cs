using Infrastructure;
using NLog;
using System;
using System.Collections.Generic;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using ZR.Common.Model;

namespace ZR.Common
{
    public class WxNoticeHelper
    {
        //CorpID  企业ID 
        //AGENTID 应用的ID
        //Secret 应用的ID对应的密钥
        // 每次发送时读取配置，支持运行期热更新（原静态只读字段在类型初始化后不再变化）
        private static string AgentId => AppSettings.App(["WxCorp", "AgentID"]);
        private static string CorpId => AppSettings.App(["WxCorp", "CorpID"]);
        private static string CorpSecret => AppSettings.App(["WxCorp", "CorpSecret"]);
        private static string SendUser => AppSettings.App(["WxCorp", "SendUser"]);
        private const string SendUrl = "https://qyapi.weixin.qq.com/cgi-bin/message/send";
        private const string GetTokenUrl = "https://qyapi.weixin.qq.com/cgi-bin/gettoken";

        /// <summary>发送成功（兼容既有调用方：100=成功，0=失败）</summary>
        public const int SuccessCode = 100;
        public const int FailCode = 0;
        private const int HttpTimeoutSeconds = 10;
        // gettoken 返回 expires_in 通常为 7200 秒，提前 5 分钟过期
        private const int TokenCacheFallbackSeconds = 6900;
        // 企业微信 text/markdown 消息 content 上限 2048 字节（UTF-8）
        private const int MaxContentBytes = 2048;
        private const string TokenCacheKeyPrefix = "wxcorp:access_token:";

        private static readonly Logger Logger = LogManager.GetCurrentClassLogger();
        private static readonly SemaphoreSlim TokenLock = new(1, 1);
        private static int _configWarned;

        /// <summary>
        /// 消息类型
        /// </summary>
        public enum MsgType { markdown, text, textcard, interactive_taskcard }

        /// <summary>
        /// 发送消息公共模板方法（同步）。
        /// 注意：内部为同步等待网络请求，调用方在请求/数据库执行线程上应改用 <see cref="SendMsgBackground"/> 避免阻塞。
        /// </summary>
        /// <param name="toUser">微信好友id，为空时使用配置 WxCorp:SendUser</param>
        /// <param name="title">标题</param>
        /// <param name="content">内容</param>
        /// <param name="msgType">消息类型</param>
        /// <returns></returns>
        public static (int, string) SendMsg(string title, string content, string toUser = "", MsgType msgType = MsgType.text)
        {
            return SendMsgAsync(title, content, toUser, msgType).GetAwaiter().GetResult();
        }

        public static (int, string) SendMsg(string title, string content, string toUser)
        {
            return SendMsg(title, content, toUser, MsgType.markdown);
        }

        /// <summary>
        /// 发送消息（异步）。成功返回 SuccessCode=100，失败返回 FailCode=0。
        /// </summary>
        public static async Task<(int, string)> SendMsgAsync(string title, string content, string toUser = "", MsgType msgType = MsgType.text)
        {
            if (string.IsNullOrEmpty(title))
            {
                return (FailCode, "title不能为空");
            }
            if (!EnsureConfig(out string corpId, out string corpSecret, out string agentId))
            {
                return (FailCode, "请完成企业微信通知配置");
            }
            if (string.IsNullOrEmpty(toUser))
            {
                toUser = SendUser;
            }
            if (string.IsNullOrEmpty(toUser))
            {
                return (FailCode, "接收人不能为空");
            }

            if (msgType is not (MsgType.text or MsgType.markdown))
            {
                return (FailCode, $"暂不支持的消息类型：{msgType}");
            }
            string postData = JsonSerializer.Serialize(BuildMessage(title, content, toUser, agentId, msgType));

            // 返回结果示例：{"errcode":0,"errmsg":"ok","invaliduser":""}
            // 首次发送若 token 失效（被其他实例顶掉/过期），刷新后重试一次
            for (int attempt = 0; attempt < 2; attempt++)
            {
                WxTokenResult tokenResult = await GetAccessTokenAsync(corpId, corpSecret, forceRefresh: attempt > 0).ConfigureAwait(false);
                if (tokenResult == null || tokenResult.errcode != 0 || string.IsNullOrEmpty(tokenResult.access_token))
                {
                    return (FailCode, tokenResult?.errmsg ?? "获取access_token失败");
                }

                string msgUrl = $"{SendUrl}?access_token={tokenResult.access_token}";
                string msgResult;
                try
                {
                    msgResult = await HttpHelper.HttpPostAsync(msgUrl, postData, "application/json", HttpTimeoutSeconds).ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    Logger.Warn(ex, $"企业微信发送消息异常：title={title}");
                    return (FailCode, "发送请求异常");
                }

                WxTokenResult sendResult = DeserializeSafe<WxTokenResult>(msgResult);
                if (sendResult == null)
                {
                    Logger.Warn($"企业微信发送消息失败：title={title}, 响应无法解析");
                    return (FailCode, "响应无法解析");
                }
                if (sendResult.errcode == 0)
                {
                    Logger.Debug($"企业微信消息发送成功：title={title}");
                    return (SuccessCode, sendResult.errmsg);
                }
                if (attempt == 0 && IsTokenInvalid(sendResult.errcode))
                {
                    Logger.Debug($"企业微信 access_token 已失效，刷新后重试：errcode={sendResult.errcode}");
                    continue;
                }
                Logger.Warn($"企业微信消息发送失败：title={title}, errcode={sendResult.errcode}, errmsg={sendResult.errmsg}");
                return (FailCode, sendResult.errmsg);
            }
            return (FailCode, "发送失败");
        }

        /// <summary>
        /// 后台发送消息：不阻塞调用线程，异常与失败只记日志（用于异常处理、数据库 AOP 等不能拖慢主链路的场景）。
        /// </summary>
        public static void SendMsgBackground(string title, string content, string toUser = "", MsgType msgType = MsgType.text)
        {
            _ = Task.Run(async () =>
            {
                try
                {
                    var (code, msg) = await SendMsgAsync(title, content, toUser, msgType).ConfigureAwait(false);
                    if (code != SuccessCode)
                    {
                        Logger.Warn($"企业微信消息发送失败：title={title}, errmsg={msg}");
                    }
                }
                catch (Exception ex)
                {
                    Logger.Error(ex, $"企业微信消息发送异常：title={title}");
                }
            });
        }

        /// <summary>
        /// 获取访问token（带缓存与并发保护）
        /// </summary>
        private static async Task<WxTokenResult> GetAccessTokenAsync(string corpId, string corpSecret, bool forceRefresh = false)
        {
            string cacheKey = $"{TokenCacheKeyPrefix}{corpId}";
            if (!forceRefresh && CacheHelper.GetCache(cacheKey) is WxTokenResult cached)
            {
                return cached;
            }

            await TokenLock.WaitAsync().ConfigureAwait(false);
            try
            {
                if (!forceRefresh && CacheHelper.GetCache(cacheKey) is WxTokenResult cachedAfterLock)
                {
                    return cachedAfterLock;
                }
                if (forceRefresh)
                {
                    CacheHelper.Remove(cacheKey);
                }

                string getTokenUrl = $"{GetTokenUrl}?corpid={corpId}&corpsecret={corpSecret}";
                string getTokenResult = await HttpHelper.HttpGetAsync(getTokenUrl, null, HttpTimeoutSeconds).ConfigureAwait(false);
                WxTokenResult tokenResult = DeserializeSafe<WxTokenResult>(getTokenResult);
                if (tokenResult == null)
                {
                    Logger.Warn("企业微信获取 access_token 失败：响应无法解析");
                    return null;
                }
                if (tokenResult.errcode != 0 || string.IsNullOrEmpty(tokenResult.access_token))
                {
                    Logger.Warn($"企业微信获取 access_token 失败：errcode={tokenResult.errcode}, errmsg={tokenResult.errmsg}");
                    return tokenResult;
                }

                int cacheSeconds = tokenResult.expires_in > 300 ? tokenResult.expires_in - 300 : TokenCacheFallbackSeconds;
                CacheHelper.SetCaches(cacheKey, tokenResult, Math.Max(60, cacheSeconds));
                return tokenResult;
            }
            catch (Exception ex)
            {
                Logger.Warn(ex, "企业微信获取 access_token 异常");
                return null;
            }
            finally
            {
                TokenLock.Release();
            }
        }

        private static bool EnsureConfig(out string corpId, out string corpSecret, out string agentId)
        {
            corpId = CorpId;
            corpSecret = CorpSecret;
            agentId = AgentId;
            if (!string.IsNullOrWhiteSpace(corpId) && !string.IsNullOrWhiteSpace(corpSecret) && !string.IsNullOrWhiteSpace(agentId))
            {
                return true;
            }
            if (Interlocked.Exchange(ref _configWarned, 1) == 0)
            {
                Logger.Warn("如需企业微信接收异常消息，请完成 WxCorp 配置（CorpID/CorpSecret/AgentID）");
            }
            return false;
        }

        private static bool IsTokenInvalid(int errcode)
        {
            return errcode is 40014 or 42001 or 41001;
        }

        private static T DeserializeSafe<T>(string json) where T : class
        {
            if (string.IsNullOrWhiteSpace(json))
            {
                return null;
            }
            try
            {
                return JsonSerializer.Deserialize<T>(json);
            }
            catch (JsonException ex)
            {
                Logger.Debug(ex, "企业微信接口响应 JSON 解析失败");
                return null;
            }
        }

        /// <summary>
        /// 组装 text / markdown 消息体。
        /// </summary>
        private static Dictionary<string, object> BuildMessage(string title, string content, string toUser, string agentId, MsgType msgType)
        {
            bool isMarkdown = msgType == MsgType.markdown;
            string contentKey = isMarkdown ? "markdown" : "text";
            string text = TruncateUtf8(isMarkdown ? $"**{title}**\n\n{content}" : $"{title}\n\n{content}", MaxContentBytes);
            return new Dictionary<string, object>
            {
                { "msgtype", contentKey },
                { "touser", toUser },
                { "agentid", agentId },
                { "enable_duplicate_check", 1 },
                { contentKey, new Dictionary<string, string> { { "content", text } } }
            };
        }

        /// <summary>
        /// 按 UTF-8 字节数截断字符串（企业微信内容上限按字节计算），不会截断代理对。
        /// </summary>
        public static string TruncateUtf8(string value, int maxBytes, string suffix = "...（已截断）")
        {
            if (string.IsNullOrEmpty(value) || maxBytes <= 0)
            {
                return value;
            }
            if (Encoding.UTF8.GetByteCount(value) <= maxBytes)
            {
                return value;
            }
            suffix ??= string.Empty;
            int budget = Math.Max(0, maxBytes - Encoding.UTF8.GetByteCount(suffix));
            var sb = new StringBuilder();
            int used = 0;
            foreach (var rune in value.EnumerateRunes())
            {
                int bytes = rune.Utf8SequenceLength;
                if (used + bytes > budget)
                {
                    break;
                }
                sb.Append(rune.ToString());
                used += bytes;
            }
            return sb.ToString() + suffix;
        }

        /// <summary>
        /// 转义企业微信 markdown 特殊字符，避免字段值里含 * &gt; # [ ] 等破坏消息排版。
        /// 企业微信 markdown 不支持反斜杠转义，这里替换为全角字符保证可读且不生效。
        /// </summary>
        /// <param name="value">原始值</param>
        /// <param name="singleLine">true 时把换行折叠为空格（用于单行字段）</param>
        public static string EscapeMarkdown(string value, bool singleLine = true)
        {
            if (string.IsNullOrEmpty(value))
            {
                return string.Empty;
            }
            var sb = new StringBuilder(value.Length);
            foreach (char c in value)
            {
                if (singleLine && (c == '\r' || c == '\n'))
                {
                    if (c == '\n') sb.Append(' ');
                    continue;
                }
                sb.Append(c switch
                {
                    '*' => '＊',
                    '_' => '＿',
                    '`' => '｀',
                    '~' => '～',
                    '[' => '［',
                    ']' => '］',
                    '#' => '＃',
                    '>' => '＞',
                    '|' => '｜',
                    '<' => '＜',
                    '\\' => '＼',
                    '&' => '＆',
                    _ => c
                });
            }
            return sb.ToString();
        }
    }
}
