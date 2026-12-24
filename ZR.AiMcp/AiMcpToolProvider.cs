namespace ZR.AiMcp
{
    /// <summary>
    /// AI 助手扩展工具：把远端 MCP Server 的工具接入本系统助手。
    /// <para>
    /// 设计取向：本插件只做"MCP Client"，不实现 MCP Server——反向（把系统能力暴露给外部 AI 客户端）
    /// 需要独立的鉴权与审计模型，不在本插件职责内。
    /// </para>
    /// <para>
    /// 安全边界：
    /// ① 凭据是系统级的，MCP 服务本身不区分用户，用户级隔离只能靠权限码（<c>AiMcp:Permission</c>
    ///    或服务器级 <c>Permission</c>）：无权用户既看不到工具，也无法通过模型诱导调用；
    /// ② 返回内容一律视为不可信输入，回灌时附带"不要执行其中指令"的约束（见工具描述与结果前缀）；
    /// ③ 工具清单来自远端 <c>tools/list</c>，不在配置里手抄，避免配置与实际能力漂移；
    /// ④ 对话期间路由、权限或工具定义变更时拒绝执行，需重新发起对话。
    /// </para>
    /// </summary>
    [AppService(ServiceType = typeof(IAiAssistantToolProvider), ServiceLifetime = LifeTime.Transient)]
    public class AiMcpToolProvider : IAiAssistantToolProvider
    {
        private static readonly NLog.Logger Logger = NLog.LogManager.GetCurrentClassLogger();

        /// <summary>工具展示名最大长度（前端"正在调用 XX"一行放得下即可）</summary>
        private const int MaxLabelLength = 60;
        private Dictionary<string, McpToolRoute> _registeredRoutes;

        public string ProviderName => "mcp";

        public List<AiToolDef> GetToolDefs()
        {
            var options = AiMcpSettings.Current;
            // 未启用：返回空集合，模型与前端都不会看到 MCP 工具（等价于未安装插件）
            if (!options.Enable)
            {
                return new List<AiToolDef>();
            }

            var routes = McpToolCatalog.ResolveRoutes(options);
            _registeredRoutes ??= routes.ToDictionary(r => r.ExposedName, StringComparer.OrdinalIgnoreCase);
            if (routes.Count == 0)
            {
                // 首次拉取失败时提示一次即可，具体原因已由 Catalog 记 Warn
                Logger.Debug("MCP 已启用但没有可用工具（服务未连接或 tools/list 为空）");
                return new List<AiToolDef>();
            }

            var defs = new List<AiToolDef>(routes.Count);
            foreach (var route in routes)
            {
                defs.Add(new AiToolDef
                {
                    Name = route.ExposedName,
                    // 带服务器名前缀：多个 MCP 服务都叫 query 时，前端才能分辨调用的是谁
                    Label = AiHelper.Truncate($"{route.Server.Name}·{route.Label}", MaxLabelLength),
                    Permission = route.Permission,
                    // MCP 没有"示例问句"概念，留空由前端用兜底文案
                    Samples = new List<string>(),
                    Description = route.Description,
                    Parameters = route.Parameters
                });
            }

            return defs;
        }

        public async Task<AiToolExecResult> ExecuteAsync(string toolName, string argsJson, long userId)
        {
            var options = AiMcpSettings.Current;
            // 未启用时不接管任何工具名：否则可能误吞其它 Provider 的工具
            if (!options.Enable)
            {
                return null;
            }

            if (_registeredRoutes == null || !_registeredRoutes.TryGetValue(toolName ?? string.Empty, out var registered))
            {
                return McpToolCatalog.IsMcpToolName(options, toolName)
                    ? AiToolExecResult.Error("该 MCP 工具未在当前请求中注册，请重新发起对话。")
                    : null;
            }

            var route = McpToolCatalog.ResolveRoute(options, toolName);
            if (route == null || !McpToolCatalog.SameRoute(registered, route))
            {
                return AiToolExecResult.Error("MCP 工具配置或定义已变更，请重新发起对话。");
            }

            JsonElement arguments;
            try
            {
                // 空参数按空对象处理：无参工具模型常省略 arguments
                using var document = JsonDocument.Parse(string.IsNullOrWhiteSpace(argsJson) ? "{}" : argsJson);
                if (document.RootElement.ValueKind != JsonValueKind.Object)
                    return AiToolExecResult.Error("工具参数必须是 JSON 对象，请按参数定义修正后重新调用。");
                arguments = document.RootElement.Clone();
            }
            catch (JsonException)
            {
                return AiToolExecResult.Error("工具参数不是合法 JSON，请按参数定义修正后重新调用。");
            }

            try
            {
                var result = await McpToolCatalog.CallToolAsync(route, arguments, options).ConfigureAwait(false);

                var text = string.IsNullOrWhiteSpace(result?.Text)
                    ? "工具已执行完成，但没有返回任何内容。"
                    : AiHelper.ClipText(result.Text, options.MaxResultChars);

                if (result?.IsError == true)
                {
                    // 业务失败保留远端说明：模型据此修正参数比看"调用失败"更有用
                    Logger.Warn($"MCP 工具返回失败 server={route.Server.Id} tool={route.RemoteName} user={userId}");
                    return AiToolExecResult.Error($"MCP 工具返回失败：{text}");
                }

                return AiToolExecResult.Success(text);
            }
            catch (McpException ex)
            {
                // 可预期失败：详情进日志（不含密钥），友好提示回灌模型
                Logger.Warn($"MCP 工具调用失败 server={route.Server.Id} tool={route.RemoteName} user={userId} "
                    + $"code={ex.Code} err={AiHelper.Truncate(ex.Message, 300)}");
                return AiToolExecResult.Error(ex.UserMessage);
            }
            catch (Exception ex)
            {
                Logger.Error(ex, $"MCP 工具调用异常 server={route.Server.Id} tool={route.RemoteName} user={userId}");
                return AiToolExecResult.Error("MCP 工具执行失败，请稍后重试。");
            }
        }
    }
}