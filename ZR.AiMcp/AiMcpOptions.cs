namespace ZR.AiMcp
{
    /// <summary>
    /// MCP 插件配置（节点 <c>AiMcp</c>，默认写在 ai.json）。
    /// <para>
    /// 只描述"连哪些 MCP Server"，不描述具体工具：工具清单由远端 <c>tools/list</c> 动态发现，
    /// 避免在配置里手抄一份会随服务端升级而漂移的工具清单。
    /// </para>
    /// <para>
    /// 默认 <see cref="Enable"/>=false：工具不下发模型、前端清单不出现、不发任何外部请求，
    /// 与"未安装本插件"完全等价，删工程引用不会影响现有行为。
    /// </para>
    /// </summary>
    public class AiMcpOptions
    {
        /// <summary>总开关。false（默认）时整个插件静默。</summary>
        public bool Enable { get; set; }

        /// <summary>
        /// 全局权限码：非空时所有 MCP 工具仅对拥有该权限（或管理员）的用户可见。
        /// 服务器可各自覆盖（<see cref="AiMcpServerOptions.Permission"/>），用于"只让某类账号用外部工具"。
        /// </summary>
        public string Permission { get; set; }

        /// <summary>单次 JSON-RPC 请求超时（秒，1-120），服务器级可覆盖。</summary>
        public int TimeoutSeconds { get; set; } = 15;

        /// <summary>
        /// 工具清单缓存时长（秒，10-3600）。工具清单是低频变化的元数据，缓存可避免每次对话
        /// 都同步请求远端（<c>GetToolDefs</c> 在每次构建助手实例时调用）。
        /// </summary>
        public int ToolCacheSeconds { get; set; } = 300;

        /// <summary>
        /// 拉取失败后的退避时长（秒，5-3600）。失败期间不再重试，避免远端故障时每次对话都卡满超时。
        /// </summary>
        public int FailureRetrySeconds { get; set; } = 60;

        /// <summary>单个服务器最多下发的工具数（1-200）：防止大型 MCP Server 把上下文挤爆。</summary>
        public int MaxToolsPerServer { get; set; } = 50;

        /// <summary>工具描述最大字符数（100-2000）：描述直接进模型请求，超长会挤占上下文。</summary>
        public int MaxDescriptionChars { get; set; } = 500;

        /// <summary>工具返回内容回灌给模型的最大字符数（500-20000）。</summary>
        public int MaxResultChars { get; set; } = 6000;

        /// <summary>MCP 协议版本（initialize 握手用）。服务端返回其它版本时以服务端为准。</summary>
        public string ProtocolVersion { get; set; } = "2025-06-18";

        /// <summary>MCP 服务器列表（唯一配置入口，不做顶层单服务器回落）。</summary>
        public List<AiMcpServerOptions> Servers { get; set; } = new();

        /// <summary>生效服务器数量上限：防配置膨胀后工具名冲突、模型选择困难。</summary>
        public const int MaxServers = 20;

        /// <summary>
        /// 解析实际生效的服务器：过滤停用/缺地址项、补 Id、去重、收敛数值区间。
        /// 每次调用重新计算（配置可热更新），纯内存运算无需缓存。
        /// </summary>
        public List<AiMcpServerOptions> BuildServers()
        {
            var configured = (Servers ?? new List<AiMcpServerOptions>())
                .Where(s => s != null && s.Enabled)
                .Take(MaxServers)
                .ToList();

            var result = new List<AiMcpServerOptions>();
            var usedIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (var i = 0; i < configured.Count; i++)
            {
                var item = configured[i];

                // 地址非法的服务器直接跳过：既不能拉工具，也无法执行，留着只会产生噪音日志
                if (!IsHttpEndpoint(item.Endpoint))
                {
                    Logger.Warn($"MCP 服务器 Endpoint 非法已跳过 id={item.Id} endpoint={AiHelper.ClipText(item.Endpoint, 100)}");
                    continue;
                }

                var id = string.IsNullOrWhiteSpace(item.Id) ? $"mcp{i + 1}" : item.Id.Trim();
                // 重复 Id 只保留第一个：Id 是工具名前缀与缓存键，重名会导致工具互相覆盖
                if (!usedIds.Add(id)) continue;

                item.Id = id;
                item.Name = string.IsNullOrWhiteSpace(item.Name) ? id : item.Name.Trim();
                item.Endpoint = item.Endpoint.Trim();
                item.ApiKey = string.IsNullOrWhiteSpace(item.ApiKey) ? null : item.ApiKey.Trim();
                item.Permission = string.IsNullOrWhiteSpace(item.Permission) ? null : item.Permission.Trim();
                item.Description = string.IsNullOrWhiteSpace(item.Description) ? null : item.Description.Trim();
                item.ToolPrefix = NormalizePrefix(item.ToolPrefix, id);
                item.TimeoutSeconds = item.TimeoutSeconds <= 0
                    ? TimeoutSeconds
                    : Math.Clamp(item.TimeoutSeconds, 1, 120);
                item.MaxTools = item.MaxTools <= 0 ? MaxToolsPerServer : Math.Clamp(item.MaxTools, 1, 200);
                result.Add(item);
            }

            return result;
        }

        /// <summary>把全局配置收敛到安全范围（服务器级数值在 <see cref="BuildServers"/> 里收敛）。</summary>
        public AiMcpOptions Normalize()
        {
            TimeoutSeconds = Math.Clamp(TimeoutSeconds <= 0 ? 15 : TimeoutSeconds, 1, 120);
            ToolCacheSeconds = Math.Clamp(ToolCacheSeconds <= 0 ? 300 : ToolCacheSeconds, 10, 3600);
            FailureRetrySeconds = Math.Clamp(FailureRetrySeconds <= 0 ? 60 : FailureRetrySeconds, 5, 3600);
            MaxToolsPerServer = Math.Clamp(MaxToolsPerServer <= 0 ? 50 : MaxToolsPerServer, 1, 200);
            MaxDescriptionChars = Math.Clamp(MaxDescriptionChars <= 0 ? 500 : MaxDescriptionChars, 100, 2000);
            MaxResultChars = Math.Clamp(MaxResultChars <= 0 ? 6000 : MaxResultChars, 500, 20000);
            Permission = string.IsNullOrWhiteSpace(Permission) ? null : Permission.Trim();
            ProtocolVersion = string.IsNullOrWhiteSpace(ProtocolVersion) ? "2025-06-18" : ProtocolVersion.Trim();
            return this;
        }

        /// <summary>只允许 http/https：配置由管理员维护，这里仅拦截笔误与非法 scheme。</summary>
        private static bool IsHttpEndpoint(string endpoint)
        {
            if (string.IsNullOrWhiteSpace(endpoint)) return false;
            return Uri.TryCreate(endpoint.Trim(), UriKind.Absolute, out var uri)
                && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps);
        }

        /// <summary>
        /// 工具名前缀：默认 <c>mcp_{serverId}_</c>。
        /// 模型侧工具名要求 [a-zA-Z0-9_-] 且不超过 64 字符，因此前缀也做同样清洗。
        /// </summary>
        private static string NormalizePrefix(string prefix, string serverId)
        {
            var raw = string.IsNullOrWhiteSpace(prefix) ? $"mcp_{serverId}_" : prefix.Trim();
            var builder = new StringBuilder(raw.Length);
            foreach (var ch in raw)
            {
                builder.Append(McpNaming.IsNameChar(ch) ? ch : '_');
            }
            var normalized = builder.ToString();
            return normalized.Length == 0 ? "mcp_" : normalized;
        }

        private static readonly NLog.Logger Logger = NLog.LogManager.GetCurrentClassLogger();
    }

    /// <summary>
    /// 单个 MCP 服务器配置：连接信息与限制项自带，缺省项用全局默认值。
    /// </summary>
    public class AiMcpServerOptions
    {
        /// <summary>服务器标识（工具名前缀与缓存键）；留空自动补 mcp1/mcp2…，生产建议显式填写。</summary>
        public string Id { get; set; }

        /// <summary>展示名（工具 Label 前缀与日志定位）；留空用 Id。</summary>
        public string Name { get; set; }

        /// <summary>是否启用；下线一个服务器只需改 false。</summary>
        public bool Enabled { get; set; } = true;

        /// <summary>MCP Streamable HTTP 端点（必填），如 https://mcp.example.com/mcp。</summary>
        public string Endpoint { get; set; }

        /// <summary>
        /// 访问密钥（Bearer）。留空表示不传 Authorization 头。
        /// 该密钥是"系统级"凭据：MCP 服务本身不做用户级隔离，用户侧隔离只靠 <see cref="Permission"/>。
        /// </summary>
        public string ApiKey { get; set; }

        /// <summary>附加请求头（如 X-API-Key、租户头），值为空则不发送。</summary>
        public Dictionary<string, string> Headers { get; set; }

        /// <summary>给模型看的一句话用途（如"查询内部工单、发布记录"），拼进工具描述辅助选型。</summary>
        public string Description { get; set; }

        /// <summary>工具名前缀；留空默认 <c>mcp_{Id}_</c>。多个服务器前缀不同才能避免工具名冲突。</summary>
        public string ToolPrefix { get; set; }

        /// <summary>该服务器工具的权限码；留空继承 <see cref="AiMcpOptions.Permission"/>。</summary>
        public string Permission { get; set; }

        /// <summary>单次请求超时（秒）；0 表示继承全局。</summary>
        public int TimeoutSeconds { get; set; }

        /// <summary>最多下发的工具数；0 表示继承全局。</summary>
        public int MaxTools { get; set; }
    }

    /// <summary>
    /// 配置读取入口：每次调用都从 IConfiguration 重新绑定（配置热更新生效）。
    /// 与 <c>AiKnowledgeSettings</c> 保持同一数据源策略：Production 下优先读 ai_config，读失败按"未启用"兜底。
    /// </summary>
    public static class AiMcpSettings
    {
        private const string SectionName = "AiMcp";
        private static readonly NLog.Logger Logger = NLog.LogManager.GetCurrentClassLogger();

        /// <summary>配置解析覆盖点：仅供单元测试注入（生产保持 null，走 IConfiguration）。</summary>
        public static Func<AiMcpOptions> Resolver { get; set; }

        /// <summary>当前生效配置（已 Normalize，永不为 null）。</summary>
        public static AiMcpOptions Current
        {
            get
            {
                try
                {
                    var resolver = Resolver;
                    if (resolver != null)
                    {
                        return (resolver() ?? new AiMcpOptions()).Normalize();
                    }

                    // 与 AiOptions 同一数据源策略（auto 仅在 Production 读库），避免本地调试读到线上服务器地址与密钥
                    if (AiOptionsResolver.IsDatabaseEnabled(out var source))
                    {
                        var fromDatabase = TryReadFromDatabase(out var readFailed);
                        if (fromDatabase != null)
                        {
                            return fromDatabase.Normalize();
                        }

                        // db 模式失败关闭：库故障期绝不能回退文件里的旧地址与旧密钥
                        if (readFailed && string.Equals(source, "db", StringComparison.OrdinalIgnoreCase))
                        {
                            Logger.Error("读取数据库 MCP 配置失败（AiConfig:Source=db），已停止使用 MCP，不回退文件配置");
                            return new AiMcpOptions();
                        }
                    }

                    return (AppSettings.Bind(SectionName, new AiMcpOptions()) ?? new AiMcpOptions()).Normalize();
                }
                catch (Exception ex)
                {
                    // MCP 是可选能力，配置坏了不能影响主流程
                    Logger.Warn(ex, "读取 MCP 配置失败，按未启用处理");
                    return new AiMcpOptions();
                }
            }
        }

        /// <summary>
        /// 读取后台维护的库中配置。
        /// <para>返回 null 且 readFailed=false：未启用库覆盖或库中确无该段（合法空态）→ 可回退文件；</para>
        /// <para>返回 null 且 readFailed=true：读取/解析失败 → 严格模式必须失败关闭。</para>
        /// </summary>
        private static AiMcpOptions TryReadFromDatabase(out bool readFailed)
        {
            readFailed = false;
            IAiConfigStore store;
            try
            {
                store = App.GetService<IAiConfigStore>();
            }
            catch (Exception ex)
            {
                readFailed = true;
                Logger.Warn(ex, "AI 配置存储未就绪，无法读取库中 MCP 配置");
                return null;
            }
            if (store == null)
            {
                readFailed = true;
                Logger.Warn("AI 配置存储未注册，无法读取库中 MCP 配置");
                return null;
            }

            try
            {
                // 必须用 Try 版：GetSectionJson 把"读取失败"和"库里没有配置"都返回 null，无法区分是否应失败关闭
                if (!store.TryGetSectionJson(SectionName, out var json, out var error))
                {
                    readFailed = true;
                    Logger.Warn($"读取库中 MCP 配置失败 error={error}");
                    return null;
                }
                if (string.IsNullOrWhiteSpace(json))
                {
                    return null;
                }

                var options = JsonSerializer.Deserialize<AiMcpOptions>(json,
                    new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
                if (options == null)
                {
                    readFailed = true;
                    Logger.Warn("库中 MCP 配置为空内容，无法解析");
                    return null;
                }
                return options;
            }
            catch (Exception ex)
            {
                readFailed = true;
                Logger.Warn(ex, "解析库中 MCP 配置失败");
                return null;
            }
        }
    }
}