using Microsoft.AspNetCore.Mvc;

namespace ZR.Workflow.Controllers
{
    /// <summary>
    /// 审批代理设置（请假/出差期间待办自动委托给代理人）
    /// </summary>
    [Route("workflow/agent")]
    [ApiExplorerSettings(GroupName = "workflow")]
    public class WfUserAgentController : BaseController
    {
        private readonly IWfUserAgentService _service;

        public WfUserAgentController(IWfUserAgentService service)
        {
            _service = service;
        }

        /// <summary>
        /// 我的代理设置列表
        /// </summary>
        [HttpGet("list")]
        [ActionPermissionFilter(Permission = "common")]
        public IActionResult List()
        {
            return SUCCESS(_service.GetMyList(HttpContext.GetUId()));
        }

        /// <summary>
        /// 保存（新增/修改）代理设置
        /// </summary>
        [HttpPost("save")]
        [ActionPermissionFilter(Permission = "common")]
        [Log(Title = "审批代理设置", BusinessType = BusinessType.UPDATE)]
        public IActionResult Save([FromBody] WfUserAgentInput parm)
        {
            return SUCCESS(_service.Save(parm, HttpContext.GetCurrentUser()));
        }

        /// <summary>
        /// 删除代理设置
        /// </summary>
        [HttpDelete("{agentId}")]
        [ActionPermissionFilter(Permission = "common")]
        [Log(Title = "审批代理设置", BusinessType = BusinessType.DELETE)]
        public IActionResult Delete(long agentId)
        {
            return SUCCESS(_service.Delete(agentId, HttpContext.GetUId()));
        }
    }
}
