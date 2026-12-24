using Infrastructure;
using Infrastructure.Attribute;
using ZR.Infrastructure.AI;
using ZR.Model.AI;
// ServiceCore 全局引入了 Newtonsoft.Json，这里显式指向 System.Text.Json
using JsonException = System.Text.Json.JsonException;
using JsonSerializer = System.Text.Json.JsonSerializer;

namespace ZR.ServiceCore.AI.Governance
{
    /// <summary>
    /// AI 渠道读取实现：按环境取启用渠道，解密密钥、解析候选模型，并按优先级排序。
    /// <para>
    /// 同一 Provider 可能有多行（生产 Key / 备用 Key）：<b>全部保留</b>并按
    /// Priority 降序 → Sort 升序 → Weight 降序 → Id 升序 排好，
    /// 调用方按列表顺序取用，首条即当前生效渠道，其后的同厂商渠道用于失败换 Key。
    /// </para>
    /// <para>每次解析从数据库读取，以便多实例在提交后使用最新渠道。</para>
    /// </summary>
    [AppService(ServiceType = typeof(IAiProviderStore), ServiceLifetime = LifeTime.Transient)]
    public class AiProviderStore : BaseService<AiProvider>, IAiProviderStore
    {
        private static readonly NLog.Logger Logger = NLog.LogManager.GetCurrentClassLogger();

        public IReadOnlyList<AiProviderSnapshot> GetEnabledProviders()
        {
            var environment = ResolveEnvironment();
            IReadOnlyList<AiProviderSnapshot> items;
            try
            {
                // 环境过滤下推到 SQL：只取「当前环境 + * 通配」的启用行，避免把所有环境的渠道都拉进内存
                var rows = Context.Queryable<AiProvider>()
                    .Where(x => x.Status == 0 && (x.Environment == environment || x.Environment == "*"))
                    .ToList();

                items = rows
                    .OrderByDescending(x => x.Priority)
                    .ThenBy(x => x.Sort)
                    .ThenByDescending(x => x.Weight)
                    .ThenBy(x => x.Id)
                    .Select(ToSnapshot)
                    .Where(x => x != null && !string.IsNullOrWhiteSpace(x.Provider))
                    // 不按 Provider 去重：同一厂商的多行（生产 Key / 备用 Key）全部保留，
                    // 顺序即候选顺序，首条为当前生效渠道，其余供失败换 Key 使用。
                    .ToList();
                if (rows.Count > 0 && items.Count == 0)
                {
                    throw new InvalidOperationException("当前环境的启用渠道均不可用");
                }
            }
            catch (Exception ex)
            {
                Logger.Warn(ex, $"读取 AI 渠道失败 env={environment}");
                throw;
            }

            return items;
        }

        /// <summary>行 → 运行时投影；单行解密失败只跳过该行，不影响其它渠道。</summary>
        private static AiProviderSnapshot ToSnapshot(AiProvider row)
        {
            List<string> models;
            try
            {
                models = string.IsNullOrWhiteSpace(row.ModelsJson)
                    ? new List<string>()
                    : JsonSerializer.Deserialize<List<string>>(row.ModelsJson) ?? new List<string>();
            }
            catch (JsonException)
            {
                models = new List<string>();
            }

            string apiKey = null;
            if (!string.IsNullOrWhiteSpace(row.ApiKeyCipher))
            {
                try
                {
                    apiKey = AiConfigProtector.Unprotect(row.ApiKeyCipher);
                }
                catch (Exception ex)
                {
                    Logger.Warn(ex, $"渠道密钥解密失败，该渠道本次不参与路由 provider={row.Provider} name={row.Name}");
                    return null;
                }
            }

            return new AiProviderSnapshot
            {
                Id = row.Id,
                Provider = row.Provider,
                Name = row.Name,
                BaseUrl = row.BaseUrl,
                ChatEndpoint = row.ChatEndpoint,
                ApiKey = apiKey,
                Model = row.Model,
                VisionModel = row.VisionModel,
                Models = models,
                TimeoutSeconds = row.TimeoutSeconds,
                Priority = row.Priority,
                Weight = row.Weight
            };
        }

        /// <summary>当前进程环境名（未初始化宿主时按 Production，与 ASP.NET Core 默认一致）。</summary>
        public static string ResolveEnvironment()
            => InternalApp.WebHostEnvironment?.EnvironmentName ?? "Production";
    }
}
