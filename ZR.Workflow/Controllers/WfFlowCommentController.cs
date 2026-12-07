using Microsoft.AspNetCore.Mvc;

namespace ZR.Workflow.Controllers
{
    /// <summary>
    /// 审批评论 / 批注（独立于审批动作，不推进流程）
    /// </summary>
    [Route("workflow/comment")]
    [ApiExplorerSettings(GroupName = "workflow")]
    public class WfFlowCommentController : BaseController
    {
        private readonly IWfFlowCommentService _service;

        public WfFlowCommentController(IWfFlowCommentService service)
        {
            _service = service;
        }

        /// <summary>
        /// 评论列表（按流程实例，可选按节点）
        /// </summary>
        [HttpGet("list")]
        [ActionPermissionFilter(Permission = "common")]
        public IActionResult QueryList([FromQuery] WfFlowCommentQueryDto parm)
        {
            // 登录即放行（与实例详情同口径），但数据范围由服务层按实例读取权限收敛：
            // 只有管理员/申请人/审批人(含代审)/抄送人能读该实例的意见，避免凭 InstanceId 越权拉取。
            var viewerId = HttpContext.GetUId();
            var adminView = HttpContext.IsAdmin();
            return SUCCESS(_service.GetList(parm, viewerId, adminView));
        }

        /// <summary>
        /// 新增评论
        /// </summary>
        [HttpPost("add")]
        [ActionPermissionFilter(Permission = "workflow:comment:add")]
        [Log(Title = "审批评论", BusinessType = BusinessType.INSERT)]
        public IActionResult Add([FromBody] WfFlowCommentInput parm)
        {
            var loginUser = HttpContext.GetCurrentUser();
            _service.Add(parm, loginUser);
            return SUCCESS(1);
        }
    }
}
