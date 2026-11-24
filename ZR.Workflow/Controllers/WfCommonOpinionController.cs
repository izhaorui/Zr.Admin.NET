using Microsoft.AspNetCore.Mvc;

namespace ZR.Workflow.Controllers
{
    /// <summary>
    /// 常用审批意见
    /// </summary>
    [Route("workflow/opinion")]
    [ApiExplorerSettings(GroupName = "workflow")]
    public class WfCommonOpinionController : BaseController
    {
        private readonly IWfCommonOpinionService _service;

        public WfCommonOpinionController(IWfCommonOpinionService service)
        {
            _service = service;
        }

        /// <summary>
        /// 我的常用意见列表
        /// </summary>
        [HttpGet("list")]
        [ActionPermissionFilter(Permission = "common")]
        public IActionResult List()
        {
            return SUCCESS(_service.GetMyList(HttpContext.GetUId()));
        }

        /// <summary>
        /// 保存（新增/修改）常用意见
        /// </summary>
        [HttpPost("save")]
        [ActionPermissionFilter(Permission = "common")]
        [Log(Title = "常用审批意见", BusinessType = BusinessType.UPDATE)]
        public IActionResult Save([FromBody] WfCommonOpinionInput parm)
        {
            return SUCCESS(_service.Save(parm, HttpContext.GetCurrentUser()));
        }

        /// <summary>
        /// 删除常用意见
        /// </summary>
        [HttpDelete("{opinionId}")]
        [ActionPermissionFilter(Permission = "common")]
        [Log(Title = "常用审批意见", BusinessType = BusinessType.DELETE)]
        public IActionResult Delete(long opinionId)
        {
            return SUCCESS(_service.Delete(opinionId, HttpContext.GetUId()));
        }
    }
}
