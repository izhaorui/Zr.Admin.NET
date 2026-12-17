namespace ZR.AiMcp
{
    /// <summary>
    /// 远端 MCP 工具（<c>tools/list</c> 原始结果），不做任何面向模型的加工。
    /// </summary>
    internal sealed class McpRemoteTool
    {
        /// <summary>远端工具名（<c>tools/call</c> 必须原样回传）</summary>
        public string Name { get; init; }

        /// <summary>展示标题（MCP 2025-06-18 的 title 字段），可能为空</summary>
        public string Title { get; init; }

        /// <summary>远端描述（给模型看的能力说明），可能为空</summary>
        public string Description { get; init; }

        /// <summary>入参 JSON Schema 原文（可能缺失，调用方需兜底成空 object schema）</summary>
        public JsonElement Schema { get; init; }
    }

    /// <summary>
    /// 一条"模型可见工具名 → 远端服务器 + 远端工具名"的映射。
    /// <para>
    /// 为什么要映射：模型侧工具名必须匹配 <c>^[a-zA-Z0-9_-]{1,64}$</c>，而 MCP 工具名允许
    /// 点号、空格、中文；同时多个 MCP Server 可能暴露同名工具，必须靠前缀区分。
    /// </para>
    /// </summary>
    internal sealed class McpToolRoute
    {
        /// <summary>下发给模型的工具名（全局唯一，已清洗并加服务器前缀）</summary>
        public string ExposedName { get; init; }

        /// <summary>工具所属服务器配置</summary>
        public AiMcpServerOptions Server { get; init; }

        /// <summary>远端原始工具名（执行时必须原样传回）</summary>
        public string RemoteName { get; init; }

        /// <summary>工具展示名（前端"正在调用 XX"），取 title 失败时退化为远端工具名</summary>
        public string Label { get; init; }

        /// <summary>最终下发的工具描述（已截断、已拼服务器上下文与安全提示）</summary>
        public string Description { get; init; }

        /// <summary>清洗后的入参 schema（已移除模型侧不兼容字段）</summary>
        public object Parameters { get; init; }

        /// <summary>生效权限码：服务器级优先，回退全局；为空表示不做清单过滤</summary>
        public string Permission { get; init; }
    }

    /// <summary>MCP 工具名生成与校验规则（模型侧与协议侧共用）。</summary>
    internal static class McpNaming
    {
        /// <summary>模型侧工具名最大长度（OpenAI function calling 限制，qwen 同口径）</summary>
        public const int MaxNameLength = 64;

        /// <summary>是否为合法的工具名字符</summary>
        public static bool IsNameChar(char ch)
        {
            return (ch >= 'a' && ch <= 'z')
                || (ch >= 'A' && ch <= 'Z')
                || (ch >= '0' && ch <= '9')
                || ch == '_' || ch == '-';
        }

        /// <summary>
        /// 把任意标识清洗成工具名片段：非法字符替换为下划线，连续下划线折叠。
        /// 只做字符级替换，不做语义改写，保证同一输入永远得到同一输出（映射可稳定重建）。
        /// </summary>
        public static string Sanitize(string value)
        {
            if (string.IsNullOrWhiteSpace(value)) return "tool";

            var builder = new StringBuilder(value.Length);
            foreach (var ch in value.Trim())
            {
                var mapped = IsNameChar(ch) ? ch : '_';
                // 折叠连续下划线：前缀 + 清洗后的名字容易撞出多段下划线，视觉上无法分辨来源
                if (mapped == '_' && builder.Length > 0 && builder[^1] == '_') continue;
                builder.Append(mapped);
            }

            var text = builder.ToString().Trim('_');
            return text.Length == 0 ? "tool" : text;
        }

        /// <summary>
        /// 生成下发名：<c>{prefix}{sanitized(remoteName)}</c>，超长时截断并追加短哈希。
        /// 追加哈希而不是直接截断，是因为远端常有 <c>get_order_detail</c> / <c>get_order_detail_v2</c>
        /// 这类前缀相同、只在尾部不同的工具名，直接截断会导致两者撞名。
        /// </summary>
        public static string BuildExposedName(string prefix, string remoteName)
        {
            var safePrefix = string.IsNullOrEmpty(prefix) ? "mcp_" : prefix;
            var safeName = Sanitize(remoteName);
            var full = safePrefix + safeName;
            if (full.Length <= MaxNameLength) return full;

            var hash = ShortHash(remoteName);
            var keep = Math.Max(1, MaxNameLength - safePrefix.Length - hash.Length - 1);
            var trimmed = safeName.Length > keep ? safeName[..keep] : safeName;
            return $"{safePrefix}{trimmed}_{hash}";
        }

        /// <summary>8 位稳定短哈希（FNV-1a 变体，仅用于区分截断后的同名工具，不作为安全用途）。</summary>
        public static string ShortHash(string value)
        {
            unchecked
            {
                uint hash = 2166136261;
                foreach (var ch in value ?? string.Empty)
                {
                    hash ^= ch;
                    hash *= 16777619;
                }
                return hash.ToString("x8");
            }
        }
    }

    /// <summary>
    /// MCP 调用可预期失败：<see cref="Exception.Message"/> 记排查详情（含地址/错误码，绝不含密钥），
    /// <see cref="UserMessage"/> 是可回灌给模型的友好文案。
    /// </summary>
    internal sealed class McpException : Exception
    {
        public McpException(string message, string userMessage, string code) : base(message)
        {
            UserMessage = userMessage;
            Code = code;
        }

        /// <summary>面向模型的提示（不含内部地址与堆栈）</summary>
        public string UserMessage { get; }

        /// <summary>错误分类：timeout / unreachable / auth / not_found / rate_limited / server_error / protocol / parse</summary>
        public string Code { get; }
    }

    /// <summary>一次 <c>tools/call</c> 的结果：文本已抽取、已截断前的内容与是否业务失败。</summary>
    internal sealed class McpCallResult
    {
        public bool IsError { get; init; }

        public string Text { get; init; }
    }
}