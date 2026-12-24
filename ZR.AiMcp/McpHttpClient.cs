using System.Net;
using System.Net.Http.Headers;
using System.Text.Encodings.Web;

namespace ZR.AiMcp
{
    /// <summary>
    /// 单个 MCP Server 的最小客户端：JSON-RPC 2.0 over Streamable HTTP。
    /// <para>
    /// 只实现 AI 助手需要的三个方法：<c>initialize</c>、<c>tools/list</c>、<c>tools/call</c>；
    /// 不实现 resources / prompts / sampling / elicitation——本插件只做"调工具"，多实现一分就多一分攻击面。
    /// </para>
    /// <para>
    /// 为什么手写而不引官方 SDK：协议部分只有 4 个消息，官方包会带来额外依赖与版本漂移；
    /// 与 <c>ZR.AiKnowledge</c> 的取舍一致（零新增 NuGet），宿主删工程即可完全移除。
    /// </para>
    /// </summary>
    internal sealed class McpHttpClient : IDisposable
    {
        /// <summary>会话头（MCP 2025-06-18）：由 initialize 响应下发，后续请求必须回传</summary>
        private const string SessionHeader = "Mcp-Session-Id";

        /// <summary>协议版本头：2025-06-18 起客户端需在非 initialize 请求上声明</summary>
        private const string ProtocolVersionHeader = "MCP-Protocol-Version";

        /// <summary>单次 tools/list 最多翻页数，防止上游 nextCursor 异常导致死循环</summary>
        private const int MaxListPages = 5;
        private const int MaxResponseBytes = 2 * 1024 * 1024;

        private static readonly NLog.Logger Logger = NLog.LogManager.GetCurrentClassLogger();

        /// <summary>
        /// 静态复用 HttpClient：连接池按上游复用，超时统一用 CancellationToken 控制。
        /// 不设默认 Timeout，避免与调用方取消语义打架（同 ZR.AiKnowledge）。
        /// </summary>
        private static readonly HttpClient Client = new(new SocketsHttpHandler
        {
            PooledConnectionLifetime = TimeSpan.FromMinutes(5),
            ConnectTimeout = TimeSpan.FromSeconds(10)
        })
        {
            Timeout = Timeout.InfiniteTimeSpan
        };

        /// <summary>请求体序列化：中文不转义（减少体积，便于抓包排查）</summary>
        private static readonly JsonSerializerOptions PayloadJson = new()
        {
            Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
        };

        private readonly AiMcpServerOptions _server;
        private readonly AiMcpOptions _options;
        private readonly SemaphoreSlim _initLock = new(1, 1);
        private readonly SemaphoreSlim _recoveryLock = new(1, 1);

        private string _sessionId;
        private string _negotiatedVersion;
        private int _requestId;
        private volatile bool _initialized;

        public McpHttpClient(AiMcpServerOptions server, AiMcpOptions options)
        {
            _server = server;
            _options = options;
        }

        /// <summary>
        /// 握手：initialize → notifications/initialized。
        /// 双检加锁，避免并发首调时重复握手（重复握手会让服务端反复创建/丢弃会话）。
        /// </summary>
        public async Task EnsureInitializedAsync(CancellationToken cancellationToken)
        {
            if (_initialized) return;

            await _initLock.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                if (_initialized) return;

                _sessionId = null;
                _negotiatedVersion = null;
                var id = NextRequestId();
                var payload = new JsonObject
                {
                    ["jsonrpc"] = "2.0",
                    ["id"] = id,
                    ["method"] = "initialize",
                    ["params"] = new JsonObject
                    {
                        ["protocolVersion"] = _options.ProtocolVersion,
                        // 声明空能力：本客户端不接收 sampling/roots，服务端不应反向请求
                        ["capabilities"] = new JsonObject(),
                        ["clientInfo"] = new JsonObject
                        {
                            ["name"] = "ZRAdmin.AiMcp",
                            ["version"] = "1.0.0"
                        }
                    }
                };

                var result = await SendRawAsync(payload, id, cancellationToken).ConfigureAwait(false);
                if (!result.HasValue || result.Value.ValueKind != JsonValueKind.Object
                    || !result.Value.TryGetProperty("protocolVersion", out var version)
                    || version.ValueKind != JsonValueKind.String || string.IsNullOrWhiteSpace(version.GetString()))
                    throw new McpException("MCP 初始化响应缺少协议版本", "MCP 服务初始化响应无效。", "protocol");

                var negotiated = version.GetString();
                if (negotiated != _options.ProtocolVersion && negotiated != "2025-03-26" && negotiated != "2024-11-05")
                    throw new McpException("MCP 服务选择了不支持的协议版本", "MCP 服务协议版本不受支持。", "protocol");
                _negotiatedVersion = negotiated;

                // 通知类消息无 id、无响应体；部分服务端对 notification 返回 202，个别返回空 200
                var notifyId = 0;
                var notify = new JsonObject
                {
                    ["jsonrpc"] = "2.0",
                    ["method"] = "notifications/initialized"
                };
                await SendRawAsync(notify, notifyId, cancellationToken).ConfigureAwait(false);
                _initialized = true;
            }
            finally
            {
                _initLock.Release();
            }
        }

        /// <summary>拉取工具清单（自动翻页，按 <paramref name="maxTools"/> 截断）。</summary>
        public async Task<List<McpRemoteTool>> ListToolsAsync(int maxTools, CancellationToken cancellationToken)
        {
            var tools = new List<McpRemoteTool>();
            string cursor = null;

            for (var page = 0; page < MaxListPages && tools.Count < maxTools; page++)
            {
                var id = NextRequestId();
                var parameters = new JsonObject();
                if (!string.IsNullOrEmpty(cursor))
                {
                    parameters["cursor"] = cursor;
                }

                var payload = new JsonObject
                {
                    ["jsonrpc"] = "2.0",
                    ["id"] = id,
                    ["method"] = "tools/list",
                    ["params"] = parameters
                };

                var result = await SendAsync(payload, id, cancellationToken).ConfigureAwait(false);
                if (!result.HasValue || result.Value.ValueKind != JsonValueKind.Object)
                {
                    break;
                }

                if (result.Value.TryGetProperty("tools", out var array) && array.ValueKind == JsonValueKind.Array)
                {
                    foreach (var item in array.EnumerateArray())
                    {
                        if (tools.Count >= maxTools) break;
                        var tool = ParseTool(item);
                        if (tool != null) tools.Add(tool);
                    }
                }

                cursor = result.Value.TryGetProperty("nextCursor", out var next) && next.ValueKind == JsonValueKind.String
                    ? next.GetString()
                    : null;
                if (string.IsNullOrEmpty(cursor)) break;
            }

            return tools;
        }

        /// <summary>
        /// 调用远端工具。<paramref name="arguments"/> 必须是 JSON 对象（模型给的参数原文）。
        /// 不自动重试业务调用：工具可能有副作用，重试语义由远端决定。
        /// </summary>
        public async Task<McpCallResult> CallToolAsync(string remoteName, JsonElement arguments, CancellationToken cancellationToken)
        {
            if (arguments.ValueKind != JsonValueKind.Object)
                throw new McpException("MCP 工具参数必须为对象", "MCP 工具参数必须是 JSON 对象。", "protocol");
            var argumentsNode = JsonNode.Parse(arguments.GetRawText());

            var id = NextRequestId();
            var payload = new JsonObject
            {
                ["jsonrpc"] = "2.0",
                ["id"] = id,
                ["method"] = "tools/call",
                ["params"] = new JsonObject
                {
                    ["name"] = remoteName,
                    ["arguments"] = argumentsNode ?? new JsonObject()
                }
            };

            var result = await SendAsync(payload, id, cancellationToken).ConfigureAwait(false);
            if (!result.HasValue || result.Value.ValueKind != JsonValueKind.Object)
            {
                throw new McpException($"MCP tools/call 返回空结果 server={_server.Id} tool={remoteName}",
                    "MCP 工具没有返回结果，请稍后重试。", "protocol");
            }

            var isError = result.Value.TryGetProperty("isError", out var errorFlag)
                && errorFlag.ValueKind == JsonValueKind.True;

            return new McpCallResult
            {
                IsError = isError,
                Text = ExtractContent(result.Value)
            };
        }

        /// <summary>发送需要响应的请求：未握手先握手，会话失效时重建会话并重试一次。</summary>
        private async Task<JsonElement?> SendAsync(JsonObject payload, int requestId, CancellationToken cancellationToken)
        {
            if (!_initialized)
            {
                await EnsureInitializedAsync(cancellationToken).ConfigureAwait(false);
            }

            var session = _sessionId;
            try
            {
                return await SendRawAsync(payload, requestId, cancellationToken, session).ConfigureAwait(false);
            }
            catch (McpException ex) when (ex.Code == "session_expired")
            {
                await _recoveryLock.WaitAsync(cancellationToken).ConfigureAwait(false);
                try
                {
                    if (string.Equals(session, _sessionId, StringComparison.Ordinal))
                    {
                        Logger.Warn($"MCP 会话失效，重新初始化 server={_server.Id}");
                        _initialized = false;
                        _sessionId = null;
                        await EnsureInitializedAsync(cancellationToken).ConfigureAwait(false);
                    }
                }
                finally
                {
                    _recoveryLock.Release();
                }

                var retryId = NextRequestId();
                payload["id"] = retryId;
                return await SendRawAsync(payload, retryId, cancellationToken, _sessionId).ConfigureAwait(false);
            }
        }

        /// <summary>
        /// 真正发 HTTP 的一层：负责超时、鉴权头、会话头、状态码分类与 JSON-RPC 响应解析。
        /// 返回 <c>result</c> 节点（已 Clone，调用方无需关心 JsonDocument 生命周期）；通知类返回 null。
        /// </summary>
        private async Task<JsonElement?> SendRawAsync(JsonObject payload, int requestId, CancellationToken cancellationToken, string sentSession = null)
        {
            var method = payload["method"]?.GetValue<string>();
            if (method == "notifications/initialized") sentSession = _sessionId;
            var timeout = Math.Clamp(
                _server.TimeoutSeconds > 0 ? _server.TimeoutSeconds : _options.TimeoutSeconds, 1, 120);
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            cts.CancelAfter(TimeSpan.FromSeconds(timeout));

            using var request = new HttpRequestMessage(HttpMethod.Post, _server.Endpoint)
            {
                Content = new StringContent(payload.ToJsonString(PayloadJson), Encoding.UTF8, "application/json")
            };
            // 必须同时接受 JSON 与 SSE：Streamable HTTP 允许服务端以任一形式返回
            request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
            request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("text/event-stream"));
            if (!string.Equals(method, "initialize", StringComparison.Ordinal))
                request.Headers.TryAddWithoutValidation(ProtocolVersionHeader, _negotiatedVersion ?? _options.ProtocolVersion);

            if (!string.IsNullOrEmpty(sentSession))
            {
                request.Headers.TryAddWithoutValidation(SessionHeader, sentSession);
            }
            if (!string.IsNullOrEmpty(_server.ApiKey))
            {
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _server.ApiKey);
            }
            if (_server.Headers != null)
            {
                foreach (var (key, value) in _server.Headers)
                {
                    if (!string.IsNullOrWhiteSpace(key) && !string.IsNullOrWhiteSpace(value))
                    {
                        request.Headers.TryAddWithoutValidation(key.Trim(), value.Trim());
                    }
                }
            }

            HttpResponseMessage response;
            try
            {
                // ResponseHeadersRead：SSE 场景必须边读边解析，不能等整个响应体读完
                response = await Client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cts.Token)
                    .ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                throw new McpException($"MCP 请求超时 server={_server.Id} timeout={timeout}s",
                    $"MCP 服务响应超时（{timeout} 秒），请稍后重试。", "timeout");
            }
            catch (HttpRequestException)
            {
                throw new McpException($"MCP 请求失败 server={_server.Id}",
                    "MCP 服务连接失败，请稍后重试或联系管理员。", "unreachable");
            }

            using (response)
            {
                // 会话失效：MCP Streamable HTTP 规定服务端对未知/过期会话返回 404
                if (response.StatusCode == HttpStatusCode.NotFound && !string.IsNullOrEmpty(sentSession))
                {
                    throw new McpException($"MCP 会话已失效 server={_server.Id}",
                        "MCP 服务会话已失效，请重试。", "session_expired");
                }

                // 通知已接收，无响应体
                if (response.StatusCode == HttpStatusCode.Accepted || response.StatusCode == HttpStatusCode.NoContent)
                {
                    return null;
                }

                // 从 initialize 响应头记录会话（服务端可不提供，则后续请求不带会话头）
                if (method == "initialize" && response.IsSuccessStatusCode && response.Headers.TryGetValues(SessionHeader, out var sessionValues))
                {
                    var session = sessionValues.FirstOrDefault();
                    if (!string.IsNullOrWhiteSpace(session))
                    {
                        _sessionId = session.Trim();
                    }
                }

                if (!response.IsSuccessStatusCode)
                {
                    Logger.Warn($"MCP 返回非成功状态 server={_server.Id} status={(int)response.StatusCode}");
                    throw new McpException(
                        $"MCP HTTP {(int)response.StatusCode} server={_server.Id}",
                        MapUserMessage((int)response.StatusCode),
                        MapErrorCode((int)response.StatusCode));
                }

                var mediaType = response.Content.Headers.ContentType?.MediaType;
                string json;
                try
                {
                    if (string.Equals(mediaType, "text/event-stream", StringComparison.OrdinalIgnoreCase))
                    {
                        var sse = await ReadSseAsync(response, requestId, cts.Token).ConfigureAwait(false);
                        return sse.HasValue ? ExtractResult(sse.Value) : null;
                    }
                    json = await SafeReadAsync(response, cts.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
                {
                    throw new McpException($"MCP 响应读取超时 server={_server.Id} timeout={timeout}s",
                        $"MCP 服务响应超时（{timeout} 秒），请稍后重试。", "timeout");
                }
                catch (IOException)
                {
                    throw new McpException($"MCP 响应读取失败 server={_server.Id}", "MCP 服务响应读取失败，请稍后重试。", "unreachable");
                }
                if (string.IsNullOrWhiteSpace(json))
                {
                    return null;
                }

                JsonElement root;
                try
                {
                    using var document = JsonDocument.Parse(json);
                    root = document.RootElement.Clone();
                }
                catch (JsonException ex)
                {
                    Logger.Error(ex, $"MCP 响应不是合法 JSON server={_server.Id}");
                    throw new McpException("MCP 响应格式非法", "MCP 服务返回内容无法识别，请检查服务端配置。", "parse");
                }

                if (requestId != 0 && (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("id", out var responseId) || !IdMatches(responseId, requestId)))
                    throw new McpException("MCP 响应 ID 不匹配", "MCP 服务返回内容无法识别。", "protocol");
                return ExtractResult(root);
            }
        }

        /// <summary>
        /// 读取 SSE 流并挑出与本次请求 id 匹配的响应。
        /// 流中可能混有 progress 通知、服务端日志等无关消息，必须按 id 过滤，不能取第一条 data。
        /// </summary>
        private async Task<JsonElement?> ReadSseAsync(HttpResponseMessage response, int requestId, CancellationToken cancellationToken)
        {
            await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
            using var bounded = new McpBoundedStream(stream, MaxResponseBytes);
            using var reader = new StreamReader(bounded, Encoding.UTF8);

            var data = new StringBuilder();
            while (true)
            {
                // 用 ReadLineAsync 返回 null 判断流结束：EndOfStream 在异步流上会同步阻塞（CA2024）
                var line = await reader.ReadLineAsync(cancellationToken).ConfigureAwait(false);
                if (line == null) break;

                if (line.Length == 0)
                {
                    var matched = TryMatchSseEvent(data.ToString(), requestId);
                    data.Clear();
                    if (matched.HasValue) return matched;
                    continue;
                }

                if (!line.StartsWith("data:", StringComparison.Ordinal)) continue;
                // SSE 规范：data: 后可有一个可选空格
                data.AppendLine(line[5..].TrimStart());
            }

            // 流末尾可能没有空行分隔
            return TryMatchSseEvent(data.ToString(), requestId);
        }

        /// <summary>从一条 SSE data 中解析 JSON-RPC 消息；非本次请求的响应/通知返回 null。</summary>
        private static JsonElement? TryMatchSseEvent(string payload, int requestId)
        {
            if (string.IsNullOrWhiteSpace(payload)) return null;

            JsonElement root;
            try
            {
                using var document = JsonDocument.Parse(payload);
                root = document.RootElement.Clone();
            }
            catch (JsonException)
            {
                // 非 JSON 的 data 直接忽略：SSE 通道可能承载心跳/日志
                return null;
            }

            if (root.ValueKind != JsonValueKind.Object) return null;
            if (!root.TryGetProperty("id", out var idElement)) return null;
            if (!IdMatches(idElement, requestId)) return null;

            return root;
        }

        /// <summary>JSON-RPC id 可能是数字或字符串，两种都按原文比较。</summary>
        private static bool IdMatches(JsonElement idElement, int requestId)
        {
            return idElement.ValueKind switch
            {
                JsonValueKind.Number => idElement.TryGetInt32(out var number) && number == requestId,
                JsonValueKind.String => string.Equals(idElement.GetString(), requestId.ToString(), StringComparison.Ordinal),
                _ => false
            };
        }

        /// <summary>把 JSON-RPC 响应拆成 result / error：error 转成可预期的 <see cref="McpException"/>。</summary>
        private JsonElement? ExtractResult(JsonElement root)
        {
            if (root.ValueKind != JsonValueKind.Object)
            {
                throw new McpException("MCP 响应不是 JSON-RPC 对象", "MCP 服务返回内容无法识别。", "protocol");
            }

            if (root.TryGetProperty("error", out var error))
            {
                var code = error.TryGetProperty("code", out var codeElement) && codeElement.TryGetInt32(out var parsed)
                    ? parsed
                    : 0;
                Logger.Warn($"MCP JSON-RPC 错误 server={_server.Id} code={code}");
                throw new McpException($"MCP JSON-RPC 错误 code={code}",
                    code == -32601
                        ? "MCP 服务不支持该操作（方法不存在），请检查服务端配置。"
                        : "MCP 服务返回错误，请稍后重试或联系管理员。",
                    code == -32601 ? "not_found" : "protocol");
            }

            return root.TryGetProperty("result", out var result) ? result.Clone() : null;
        }

        /// <summary>解析单个工具定义：缺名或非对象的项直接丢弃（无法下发给模型）。</summary>
        private static McpRemoteTool ParseTool(JsonElement item)
        {
            if (item.ValueKind != JsonValueKind.Object) return null;

            var name = item.TryGetProperty("name", out var nameElement) && nameElement.ValueKind == JsonValueKind.String
                ? nameElement.GetString()
                : null;
            if (string.IsNullOrWhiteSpace(name)) return null;

            var title = item.TryGetProperty("title", out var titleElement) && titleElement.ValueKind == JsonValueKind.String
                ? titleElement.GetString()
                : null;
            var description = item.TryGetProperty("description", out var descriptionElement)
                && descriptionElement.ValueKind == JsonValueKind.String
                    ? descriptionElement.GetString()
                    : null;

            var schema = item.TryGetProperty("inputSchema", out var schemaElement)
                ? schemaElement.Clone()
                : default;

            return new McpRemoteTool
            {
                Name = name.Trim(),
                Title = string.IsNullOrWhiteSpace(title) ? null : title.Trim(),
                Description = string.IsNullOrWhiteSpace(description) ? null : description.Trim(),
                Schema = schema
            };
        }

        /// <summary>
        /// 从 tools/call 结果中抽取文本。只取 text 类内容，图片/音频用占位说明，
        /// 避免把 base64 塞进上下文（既贵又无意义）。
        /// </summary>
        private static string ExtractContent(JsonElement result)
        {
            var builder = new StringBuilder();

            if (result.TryGetProperty("content", out var content) && content.ValueKind == JsonValueKind.Array)
            {
                foreach (var item in content.EnumerateArray())
                {
                    if (item.ValueKind != JsonValueKind.Object) continue;

                    var type = item.TryGetProperty("type", out var typeElement) && typeElement.ValueKind == JsonValueKind.String
                        ? typeElement.GetString()
                        : null;

                    switch (type)
                    {
                        case "text":
                            if (item.TryGetProperty("text", out var textElement) && textElement.ValueKind == JsonValueKind.String)
                            {
                                builder.AppendLine(textElement.GetString());
                            }
                            break;
                        case "image":
                            builder.AppendLine("[图片内容：当前环境不支持展示]");
                            break;
                        case "audio":
                            builder.AppendLine("[音频内容：当前环境不支持展示]");
                            break;
                        case "resource":
                            builder.AppendLine(FormatResource(item));
                            break;
                        default:
                            // 未知类型保留原文摘要，便于排查服务端新增内容类型
                            builder.AppendLine(AiHelper.ClipText(item.GetRawText(), 200));
                            break;
                    }
                }
            }

            // 结构化结果（MCP 2025-06-18）：无可读 text 时退化为 JSON，比让模型猜字段好
            if (builder.Length == 0 && result.TryGetProperty("structuredContent", out var structured))
            {
                builder.AppendLine(structured.GetRawText());
            }

            if (builder.Length == 0)
            {
                builder.AppendLine(AiHelper.ClipText(result.GetRawText(), 500));
            }

            return builder.ToString().Trim();
        }

        /// <summary>resource 内容：优先内嵌文本，其次 URI（不尝试下载，避免引入额外 SSRF 面）。</summary>
        private static string FormatResource(JsonElement item)
        {
            if (item.TryGetProperty("resource", out var resource) && resource.ValueKind == JsonValueKind.Object)
            {
                if (resource.TryGetProperty("text", out var text) && text.ValueKind == JsonValueKind.String)
                {
                    return text.GetString();
                }
                if (resource.TryGetProperty("uri", out var uri) && uri.ValueKind == JsonValueKind.String)
                {
                    return $"[资源链接：{uri.GetString()}]";
                }
            }
            return "[资源内容]";
        }

        /// <summary>有界读取响应，读取失败和取消由调用方处理。</summary>
        private static async Task<string> SafeReadAsync(HttpResponseMessage response, CancellationToken cancellationToken)
        {
            await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
            using var bounded = new McpBoundedStream(stream, MaxResponseBytes);
            using var reader = new StreamReader(bounded, Encoding.UTF8);
            return await reader.ReadToEndAsync(cancellationToken).ConfigureAwait(false);
        }

        /// <summary>HTTP 状态码 → 面向模型的中文提示（不暴露上游细节与地址）。</summary>
        private static string MapUserMessage(int statusCode) => statusCode switch
        {
            401 or 403 => "MCP 服务鉴权失败，请检查访问密钥配置。",
            404 => "MCP 服务接口地址不存在，请检查端点配置。",
            429 => "MCP 服务调用过于频繁，请稍后再试。",
            >= 500 => "MCP 服务暂时不可用，请稍后重试。",
            _ => "MCP 服务调用失败，请稍后重试或联系管理员。"
        };

        /// <summary>HTTP 状态码 → 稳定错误分类（用于日志统计，与提示文案解耦）。</summary>
        private static string MapErrorCode(int statusCode) => statusCode switch
        {
            401 or 403 => "auth",
            404 => "not_found",
            429 => "rate_limited",
            >= 500 => "server_error",
            _ => "http_error"
        };

        private int NextRequestId() => Interlocked.Increment(ref _requestId);

        public void Dispose()
        {
            _initLock.Dispose();
            _recoveryLock.Dispose();
        }
    }
}