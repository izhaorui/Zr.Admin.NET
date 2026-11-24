namespace ZR.Workflow.Service
{
    /// <summary>
    /// Webhook 投递记录管理服务（死信运维：查询/手工重试）。
    /// </summary>
    [AppService(ServiceType = typeof(IWfWebhookDeliveryService))]
    public class WfWebhookDeliveryService : BaseService<WfWebhookDelivery>, IWfWebhookDeliveryService
    {
        public PagedInfo<WfWebhookDelivery> GetDeadList(WfWebhookDeliveryQueryDto parm)
        {
            var predicate = Expressionable.Create<WfWebhookDelivery>()
                .AndIF(parm.Status.HasValue, it => it.Status == parm.Status.Value)
                .AndIF(parm.WebhookId.HasValue, it => it.WebhookId == parm.WebhookId.Value)
                .AndIF(!string.IsNullOrEmpty(parm.HookName), it => it.HookName.Contains(parm.HookName))
                .AndIF(!string.IsNullOrEmpty(parm.EventType), it => it.EventType == parm.EventType)
                .AndIF(parm.InstanceId.HasValue, it => it.InstanceId == parm.InstanceId.Value);

            int total = 0;
            var list = Queryable()
                .Where(predicate.ToExpression())
                .OrderByDescending(it => it.LastAttemptTime)
                .ToPageList(parm.PageNum, parm.PageSize, ref total);

            return new PagedInfo<WfWebhookDelivery>
            {
                Result = list,
                PageIndex = parm.PageNum,
                PageSize = parm.PageSize,
                TotalNum = total
            };
        }

        public WfWebhookDelivery RetryDead(long deliveryId)
        {
            var delivery = GetFirst(it => it.DeliveryId == deliveryId)
                ?? throw new CustomException(ResultCode.CUSTOM_ERROR, "投递记录不存在", null);

            if (delivery.Status != (int)WfWebhookDeliveryStatus.Dead)
                throw new CustomException(ResultCode.CUSTOM_ERROR, $"仅死信记录可手工重试，当前状态: {delivery.Status}", null);

            ResetForRetry(delivery);
            Context.Updateable(delivery)
                .UpdateColumns(it => new { it.Status, it.Processing, it.RetryCount, it.NextRetryTime, it.LastError, it.LockUntil })
                .Where(it => it.DeliveryId == deliveryId)
                .ExecuteCommand();

            return delivery;
        }

        public int RetryDeadBatch(long[] deliveryIds)
        {
            if (deliveryIds == null || deliveryIds.Length == 0)
                return 0;

            var deadList = Queryable()
                .Where(it => deliveryIds.Contains(it.DeliveryId) && it.Status == (int)WfWebhookDeliveryStatus.Dead)
                .ToList();

            if (deadList.Count == 0)
                return 0;

            foreach (var d in deadList)
                ResetForRetry(d);

            var result = Context.Updateable(deadList)
                .UpdateColumns(it => new { it.Status, it.Processing, it.RetryCount, it.NextRetryTime, it.LastError, it.LockUntil })
                .ExecuteCommand();

            return result;
        }

        /// <summary>
        /// 将死信重置为待投递状态：Status→Pending, RetryCount→0, NextRetryTime→null 立即投递，清除上次错误。
        /// </summary>
        private static void ResetForRetry(WfWebhookDelivery d)
        {
            d.Status = (int)WfWebhookDeliveryStatus.Pending;
            d.Processing = 0;
            d.RetryCount = 0;
            d.NextRetryTime = null;
            d.LastError = null;
            d.LockUntil = null;
        }
    }
}