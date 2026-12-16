using Newtonsoft.Json.Linq;
using ZR.Model.AI.Dto;

namespace ZR.ServiceCore.AI
{
    /// <summary>
    /// AI 工具参数公共解析：模型 function calling 的 arguments 是一段字符串，可能为空、也可能不是合法 JSON。
    /// 约定：空/空白按空对象处理；非法 JSON 返回 Ok=false 的明确错误而不是抛异常——
    /// 抛出的异常会被编排层兜成笼统的"该操作执行失败"，模型无从得知是自己参数写错了，
    /// 而返回明确错误后由 SysAiChatService.AppendToolResult 提示"请按该工具 schema 修正参数后再次调用"。
    /// </summary>
    public static class AiToolArgs
    {
        /// <summary>
        /// 解析工具参数。返回 false 时 error 非空，调用方应直接把它作为工具结果返回。
        /// </summary>
        public static bool TryParse(string argsJson, out JObject args, out AiToolExecResult error)
        {
            if (string.IsNullOrWhiteSpace(argsJson))
            {
                args = new JObject();
                error = null;
                return true;
            }

            try
            {
                args = JObject.Parse(argsJson);
                error = null;
                return true;
            }
            catch (Exception ex)
            {
                args = null;
                error = AiToolExecResult.Error($"工具参数不是合法 JSON：{ex.Message}");
                return false;
            }
        }

        /// <summary>
        /// 读取可空整数参数。模型常把数字写成字符串（"1"），这里按文本解析；
        /// 类型不符或无法解析一律返回 null（按"未传"处理），不抛异常。
        /// </summary>
        public static int? GetInt(JObject args, string name)
        {
            var token = args?[name];
            if (token == null || token.Type == JTokenType.Null) return null;
            return int.TryParse(token.ToString(), out var value) ? value : null;
        }

        /// <summary>读取可空布尔参数，无法解析返回 null（按"未传"处理）。</summary>
        public static bool? GetBool(JObject args, string name)
        {
            var token = args?[name];
            if (token == null || token.Type == JTokenType.Null) return null;
            return bool.TryParse(token.ToString(), out var value) ? value : null;
        }

        /// <summary>读取字符串参数，空串按未传处理。</summary>
        public static string GetString(JObject args, string name)
        {
            var value = args?[name]?.ToString();
            return string.IsNullOrWhiteSpace(value) ? null : value.Trim();
        }
    }
}