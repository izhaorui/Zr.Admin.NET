using Microsoft.AspNetCore.Mvc;

namespace ZR.Workflow.Controllers
{
    /// <summary>
    /// 工作流 Webhook 投递记录管理（死信运维）。
    /// </summary>
    [Route("workflow/webhook/delivery")]
    [ApiExplorerSettings(GroupName = "workflow")]
    public class WfWebhookDeliveryController : BaseController
    {
        private readonly IWfWebhookDeliveryService _service;

        public WfWebhookDeliveryController(IWfWebhookDeliveryService service)
        {
            _service = service;
        }

        /// <summary>
        /// 死信列表（分页查询 Status=Dead 的投递记录）
        /// </summary>
        [HttpGet("deadlist")]
        [ActionPermissionFilter(Permission = "workflow:webhook:list")]
        public IActionResult DeadList([FromQuery] WfWebhookDeliveryQueryDto parm)
        {
            // 强制只看死信，避免误用
            parm.Status = (int)WfWebhookDeliveryStatus.Dead;
            return SUCCESS(_service.GetDeadList(parm));
        }

        /// <summary>
        /// 手工重试单条死信：重置为 Pending，下次定时任务扫描时立即投递
        /// </summary>
        [HttpPost("retry/{deliveryId}")]
        [Log(Title = "Webhook死信重试", BusinessType = BusinessType.UPDATE)]
        [ActionPermissionFilter(Permission = "workflow:webhook:edit")]
        public IActionResult RetryDead(long deliveryId)
        {
            var delivery = _service.RetryDead(deliveryId);
            return SUCCESS(new { delivery.DeliveryId, delivery.EventType, delivery.HookName, delivery.Status });
        }

        /// <summary>
        /// 批量重试死信
        /// </summary>
        [HttpPost("retrybatch")]
        [Log(Title = "Webhook死信批量重试", BusinessType = BusinessType.UPDATE)]
        [ActionPermissionFilter(Permission = "workflow:webhook:edit")]
        public IActionResult RetryDeadBatch([FromBody] long[] deliveryIds)
        {
            var count = _service.RetryDeadBatch(deliveryIds);
            return SUCCESS(new { count });
        }
    }
}