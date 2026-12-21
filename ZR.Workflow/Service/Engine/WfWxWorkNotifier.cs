using NLog;
using SqlSugar;
using ZR.Common;
using ZR.Model.System;

namespace ZR.Workflow.Service.Engine
{
    /// <summary>
    /// 企业微信应用消息推送。通过 sys_third_account 查询用户绑定的企业微信 UserId，
    /// 然后调用 WxNoticeHelper 发送消息。发送走后台线程，失败不影响主流程。
    /// </summary>
    public class WfWxWorkNotifier : IWfImNotifier
    {
        private static readonly Logger logger = LogManager.GetCurrentClassLogger();

        public void Enqueue(long userId, string title, string content, string channel, ISqlSugarClient db)
        {
            if (channel != "wework") return;

            Task.Run(() => SendAsync(userId, title, content, db))
                .ContinueWith(t => logger.Warn(t.Exception, $"企业微信通知后台异常 userId={userId}"), TaskContinuationOptions.OnlyOnFaulted);
        }

        private async Task SendAsync(long userId, string title, string content, ISqlSugarClient db)
        {
            try
            {
                var wxUserId = GetWxUserId(userId, db);
                if (string.IsNullOrWhiteSpace(wxUserId))
                {
                    logger.Debug($"企业微信通知跳过：用户未绑定企业微信 userId={userId}");
                    return;
                }

                var (code, msg) = await WxNoticeHelper.SendMsgAsync(title, content, wxUserId, WxNoticeHelper.MsgType.text).ConfigureAwait(false);
                if (code == WxNoticeHelper.SuccessCode)
                    logger.Info($"企业微信通知已发送 userId={userId} wxUserId={wxUserId}");
                else
                    logger.Warn($"企业微信通知发送失败 userId={userId} wxUserId={wxUserId} errmsg={msg}");
            }
            catch (Exception ex)
            {
                logger.Warn(ex, $"企业微信通知异常 userId={userId}");
            }
        }

        /// <summary>
        /// 从 sys_third_account 查用户绑定的企业微信 UserId。
        /// AuthSource='WECHAT_ENTERPRISE', Status=0(Normal), ThirdKey 即为企微 UserId。
        /// </summary>
        private static string GetWxUserId(long userId, ISqlSugarClient db)
        {
            return db.Queryable<SysThirdAccount>()
                .Where(a => a.UserId == userId
                         && a.AuthSource == "WECHAT_ENTERPRISE"
                         && a.Status == ThirdAccountStatus.Normal)
                .Select(a => a.ThirdKey)
                .First();
        }
    }

    /// <summary>
    /// 空实现：钉钉消息推送尚未接入。有需要时新建 WfDingTalkNotifier 替换此引用。
    /// </summary>
    public class WfDingTalkNotifier : IWfImNotifier
    {
        private static readonly Logger logger = LogManager.GetCurrentClassLogger();

        public void Enqueue(long userId, string title, string content, string channel, ISqlSugarClient db)
        {
            if (channel != "dingtalk") return;
            logger.Info($"钉钉通知尚未接入，跳过 userId={userId}");
        }
    }

    /// <summary>
    /// 空实现：飞书消息推送尚未接入。有需要时新建 WfFeishuNotifier 替换此引用。
    /// </summary>
    public class WfFeishuNotifier : IWfImNotifier
    {
        private static readonly Logger logger = LogManager.GetCurrentClassLogger();

        public void Enqueue(long userId, string title, string content, string channel, ISqlSugarClient db)
        {
            if (channel != "feishu") return;
            logger.Info($"飞书通知尚未接入，跳过 userId={userId}");
        }
    }
}