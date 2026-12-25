using Microsoft.AspNetCore.Mvc;
using ZR.Model.Dto;

//创建时间：2023-11-19
namespace ZR.Admin.WebApi.Controllers.System.monitor
{
    /// <summary>
    /// 短信验证码记录
    /// </summary>
    [Route("system/SmscodeLog")]
    [ApiExplorerSettings(GroupName = "sys")]
    public class SmsCodeLogController : BaseController
    {
        /// <summary>
        /// 短信验证码记录接口
        /// </summary>
        private readonly ISmsCodeLogService _SmscodeLogService;

        public SmsCodeLogController(ISmsCodeLogService SmscodeLogService)
        {
            _SmscodeLogService = SmscodeLogService;
        }

        /// <summary>
        /// 查询短信验证码记录列表
        /// </summary>
        /// <param name="parm"></param>
        /// <returns></returns>
        [HttpGet("list")]
        [ActionPermissionFilter(Permission = "smscodelog:list")]
        public IActionResult QuerySmscodeLog([FromQuery] SmscodeLogQueryDto parm)
        {
            var response = _SmscodeLogService.GetList(parm);
            return SUCCESS(response);
        }

        /// <summary>
        /// 删除短信验证码记录
        /// </summary>
        /// <returns></returns>
        [HttpDelete("{ids}")]
        [ActionPermissionFilter(Permission = "smscodelog:delete")]
        [Log(Title = "短信验证码记录", BusinessType = BusinessType.DELETE)]
        public IActionResult DeleteSmscodeLog(string ids)
        {
            long[] idsArr = Tools.SpitLongArrary(ids);
            if (idsArr.Length <= 0) { return ToResponse(ApiResult.Error($"删除失败Id 不能为空")); }

            var response = _SmscodeLogService.Delete(idsArr);

            return ToResponse(response);
        }
    }
}
