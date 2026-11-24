using SqlSugar;

namespace ZR.Workflow.Service.Engine
{
    /// <summary>
    /// 工作流 IM 通知发送器。负责将行动类通知推送到企业微信/钉钉/飞书。
    /// 当前仅实现了企业微信；钉钉、飞书为预留扩展点，配置 ImChannels 中包含对应渠道时将静默跳过并记录未实现日志。
    /// </summary>
    public interface IWfImNotifier
    {
        /// <summary>
        /// 后台异步发送 IM 通知（fire-and-forget），异常在内部兜底，不抛给调用方。
        /// </summary>
        /// <param name="userId">系统用户ID</param>
        /// <param name="title">通知标题（如"审批待办"）</param>
        /// <param name="content">通知内容</param>
        /// <param name="channel">IM渠道标识（wework/dingtalk/feishu）</param>
        /// <param name="db">当前请求的 SqlSugar 上下文，用于查询用户绑定的 IM 账号</param>
        void Enqueue(long userId, string title, string content, string channel, ISqlSugarClient db);
    }
}