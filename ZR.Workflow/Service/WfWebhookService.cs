using System;
using SqlSugar;
using ZR.Model;
using ZR.Workflow.Helper;
using ZR.Workflow.Model;
using ZR.Workflow.Service.IService;

namespace ZR.Workflow.Service
{
    /// <summary>
    /// 工作流 Webhook 端点配置服务（CRUD）。
    /// 配置为全局共享，节点通过 EnterWebhookId / LeaveWebhookId 引用。
    /// </summary>
    [AppService(ServiceType = typeof(IWfWebhookService))]
    public class WfWebhookService : BaseService<WfWebhook>, IWfWebhookService
    {
        public PagedInfo<WfWebhook> GetList(WfWebhook parm)
        {
            var predicate = Expressionable.Create<WfWebhook>()
                .AndIF(!string.IsNullOrEmpty(parm?.Name), it => it.Name.Contains(parm.Name))
                .AndIF(!string.IsNullOrEmpty(parm?.Url), it => it.Url.Contains(parm.Url));
            var list = Queryable()
                .Where(predicate.ToExpression())
                .OrderByDescending(it => it.Create_time)
                .ToList();
            return new PagedInfo<WfWebhook> { Result = list, PageIndex = 1, PageSize = 50, TotalNum = list.Count };
        }

        /// <summary>
        /// 设计器下拉选择器：返回所有启用的 Webhook（仅 id/name/url/enabled），不含 Secret。
        /// 权限为 common，所有登录用户均可调用，确保设计器节点面板能加载 Webhook 选项。
        /// </summary>
        public List<WfWebhook> GetSelectorList()
        {
            return Queryable()
                .Where(it => it.Enabled == 1)
                .Select(it => new WfWebhook
                {
                    WebhookId = it.WebhookId,
                    Name = it.Name,
                    Url = it.Url,
                    Enabled = it.Enabled
                })
                .OrderBy(it => it.Name)
                .ToList();
        }

        public WfWebhook Add(WfWebhook parm)
        {
            if (Queryable().Any(it => it.Name == parm.Name))
                throw new CustomException(ResultCode.CUSTOM_ERROR, $"Webhook 名称「{parm.Name}」已存在", null);
            if (Queryable().Any(it => it.Url == parm.Url))
                throw new CustomException(ResultCode.CUSTOM_ERROR, "该回调地址已存在", null);

            // SSRF 防护：仅允许公网 http/https，拒绝回环/内网/链路本地/云元数据/CGNAT
            if (!WfAttachmentHelper.IsUrlSafeToFetch(parm.Url))
                throw new CustomException(ResultCode.CUSTOM_ERROR, "回调地址仅支持公网 http/https，不允许指向内网、回环或保留地址", null);

            // HMAC 密钥长度校验（可选字段）
            if (!string.IsNullOrEmpty(parm.Secret) && parm.Secret.Length < 16)
                throw new CustomException(ResultCode.CUSTOM_ERROR, "签名密钥长度不能少于 16 位", null);

            if (parm.Enabled == 0) parm.Enabled = 0; // 允许显式停用
            parm.Enabled = parm.Enabled == 0 ? 0 : 1;
            if (parm.MaxRetry < 1) parm.MaxRetry = WfWebhook.DefaultMaxRetry; // 兜底：非法值回退默认值
            var entity = parm.ToCreate(App.HttpContext);
            return InsertReturnEntity(entity);
        }

        public new int Update(WfWebhook parm)
        {
            var existing = GetFirst(it => it.WebhookId == parm.WebhookId)
                ?? throw new CustomException(ResultCode.CUSTOM_ERROR, "Webhook 配置不存在", null);
            if (Queryable().Any(it => it.WebhookId != parm.WebhookId && it.Name == parm.Name))
                throw new CustomException(ResultCode.CUSTOM_ERROR, $"Webhook 名称「{parm.Name}」已存在", null);
            if (Queryable().Any(it => it.WebhookId != parm.WebhookId && it.Url == parm.Url))
                throw new CustomException(ResultCode.CUSTOM_ERROR, "该回调地址已存在", null);

            // SSRF 防护：仅允许公网 http/https，拒绝回环/内网/链路本地/云元数据/CGNAT
            if (!WfAttachmentHelper.IsUrlSafeToFetch(parm.Url))
                throw new CustomException(ResultCode.CUSTOM_ERROR, "回调地址仅支持公网 http/https，不允许指向内网、回环或保留地址", null);

            // HMAC 密钥长度校验（可选字段）
            if (!string.IsNullOrEmpty(parm.Secret) && parm.Secret.Length < 16)
                throw new CustomException(ResultCode.CUSTOM_ERROR, "签名密钥长度不能少于 16 位", null);

            existing.Name = parm.Name;
            existing.Url = parm.Url;
            existing.Remark = parm.Remark;
            existing.Secret = parm.Secret;
            existing.Enabled = parm.Enabled == 0 ? 0 : 1;
            existing.MaxRetry = parm.MaxRetry < 1 ? WfWebhook.DefaultMaxRetry : parm.MaxRetry;
            existing.ToUpdate(App.HttpContext);
            return Update(existing, true, "修改 Webhook 配置");
        }

        public int Delete(long[] ids)
        {
            if (ids == null || ids.Length == 0)
                return 0;
            return Context.Deleteable<WfWebhook>().Where(it => ids.Contains(it.WebhookId)).ExecuteCommand();
        }
    }
}
