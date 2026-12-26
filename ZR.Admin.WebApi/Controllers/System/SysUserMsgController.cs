using Microsoft.AspNetCore.Mvc;
using ZR.Model.Dto;

//创建时间：2024-05-08
namespace ZR.Admin.WebApi.Controllers.System
{
    /// <summary>
    /// 用户系统消息
    /// </summary>
    [Route("SysUserMsg")]
    [ApiExplorerSettings(GroupName = "sys")]
    public class SysUserMsgController : BaseController
    {
        /// <summary>
        /// 用户系统消息接口
        /// </summary>
        private readonly ISysUserMsgService _SysUserMsgService;

        public SysUserMsgController(ISysUserMsgService SysUserMsgService)
        {
            _SysUserMsgService = SysUserMsgService;
        }

        /// <summary>
        /// 查询用户系统消息列表
        /// </summary>
        /// <param name="parm"></param>
        /// <returns></returns>
        [HttpGet("list")]
        [ActionPermissionFilter(Permission = "usermsg:list")]
        public IActionResult QuerySysUserMsg([FromQuery] SysUserMsgQueryDto parm)
        {
            var response = _SysUserMsgService.GetList(parm);
            return SUCCESS(response);
        }

        /// <summary>
        /// 查询我的系统消息
        /// </summary>
        /// <param name="parm"></param>
        /// <returns></returns>
        [HttpGet("mylist")]
        [ActionPermissionFilter(Permission = "common")]
        public IActionResult QueryMySysUserMsg([FromQuery] SysUserMsgQueryDto parm)
        {
            parm.UserId = HttpContext.GetUId();
            var response = _SysUserMsgService.GetList(parm);
            return SUCCESS(response);
        }

        /// <summary>
        /// 查询我的未读消息数（租户由 DataPermi 全局过滤）
        /// </summary>
        /// <param name="parm"></param>
        /// <returns></returns>
        [HttpGet("myMsgNum")]
        [ActionPermissionFilter(Permission = "common")]
        public IActionResult QueryMyUnReadMsg([FromQuery] SysUserMsgQueryDto parm)
        {
            parm.UserId = HttpContext.GetUId();
            var response = _SysUserMsgService
                .Queryable()
                .Where(f => f.IsRead == 0 && f.UserId == parm.UserId)
                .ToList();
            var data = from a in response
                       group a by new { a.MsgType } into grp
                       select new
                       {
                           msgType = grp.Key.MsgType,
                           num = grp.Count(),
                           d = 3
                       };
            var lastSysMsgInfo = _SysUserMsgService
                .Queryable()
                .Where(f => f.UserId == parm.UserId && f.MsgType == UserMsgType.SYSTEM)
                .OrderByDescending(x => x.MsgId)
                .First();

            return SUCCESS(new { data, lastSysMsgInfo });
        }

        /// <summary>
        /// 删除用户系统消息
        /// </summary>
        /// <returns></returns>
        [HttpDelete("delete/{ids}")]
        [ActionPermissionFilter(Permission = "usermsg:delete")]
        [Log(Title = "用户系统消息", BusinessType = BusinessType.DELETE)]
        public IActionResult DeleteSysUserMsg([FromRoute] string ids)
        {
            var idArr = Tools.SplitAndConvert<long>(ids);

            return ToResponse(_SysUserMsgService.Delete(idArr));
        }

        /// <summary>
        /// 已读消息
        /// </summary>
        /// <param name="msgId"></param>
        /// <param name="msgType"></param>
        /// <returns></returns>
        [HttpPost("read/{msgId}/{msgType}")]
        [ActionPermissionFilter(Permission = "common")]
        public IActionResult ReadMsg([FromRoute] long msgId, [FromRoute] UserMsgType msgType)
        {
            var userId = HttpContext.GetUId();
            var response = _SysUserMsgService.ReadMsg(userId, msgId, msgType);

            return SUCCESS(response);
        }

        /// <summary>
        /// 当前用户全部消息标记为已读
        /// </summary>
        /// <returns></returns>
        [HttpPost("readAll")]
        [ActionPermissionFilter(Permission = "common")]
        public IActionResult ReadAllMsg()
        {
            var userId = HttpContext.GetUId();
            var response = _SysUserMsgService.ReadAll(userId);

            return SUCCESS(response);
        }

    }
}