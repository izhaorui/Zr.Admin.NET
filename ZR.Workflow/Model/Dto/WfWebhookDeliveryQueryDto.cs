namespace ZR.Workflow.Model.Dto
{
    /// <summary>
    /// Webhook 投递记录查询参数
    /// </summary>
    public class WfWebhookDeliveryQueryDto : PagerInfo
    {
        /// <summary>投递状态筛选：不传查全部，传 (int)WfWebhookDeliveryStatus.Dead 查死信</summary>
        public int? Status { get; set; }

        /// <summary>Webhook 配置 Id</summary>
        public long? WebhookId { get; set; }

        /// <summary>Webhook 名称模糊搜索</summary>
        public string HookName { get; set; }

        /// <summary>事件类型筛选：node.enter / node.leave</summary>
        public string EventType { get; set; }

        /// <summary>流程实例 Id</summary>
        public long? InstanceId { get; set; }
    }
}