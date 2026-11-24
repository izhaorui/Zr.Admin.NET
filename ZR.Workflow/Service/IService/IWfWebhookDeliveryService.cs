namespace ZR.Workflow.Service.IService
{
    /// <summary>
    /// Webhook 投递记录管理服务（死信查询/重试）。
    /// 投递的核心重试逻辑在 WfEngineService.RetryWebhookDeliveries() 中，
    /// 本服务负责运维层面的死信列表查询与手工重试。
    /// </summary>
    public interface IWfWebhookDeliveryService
    {
        /// <summary>
        /// 分页查询死信投递记录（Status=Dead）。
        /// </summary>
        PagedInfo<WfWebhookDelivery> GetDeadList(WfWebhookDeliveryQueryDto parm);

        /// <summary>
        /// 手工重试单条死信：将 Status 重置为 Pending，RetryCount 归零，
        /// NextRetryTime 置空，使下次 RetryWebhookDeliveries 扫描时立即投递。
        /// </summary>
        /// <returns>更新后的投递记录</returns>
        WfWebhookDelivery RetryDead(long deliveryId);

        /// <summary>
        /// 批量重试死信（按 deliveryId 列表）。
        /// </summary>
        /// <returns>成功重置的数量</returns>
        int RetryDeadBatch(long[] deliveryIds);
    }
}