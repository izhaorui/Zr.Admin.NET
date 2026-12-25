using Microsoft.AspNetCore.Mvc;
using SqlSugar;
using ZR.Infrastructure.Helper;
using ZR.Model.System;
using ZR.Model.System.Dto;
using ZR.ServiceCore.AI.IService;

namespace ZR.Admin.WebApi.Controllers.monitor
{
    /// <summary>
    /// 系统访问记录
    /// </summary>
    [Route("/monitor/logininfor")]
    [ApiExplorerSettings(GroupName = "sys")]
    public class SysLogininforController : BaseController
    {
        private ISysLoginService sysLoginService;
        private ISysLoginAuditService loginAuditService;
        private ISysAiService sysAiService;

        public SysLogininforController(ISysLoginService sysLoginService, ISysLoginAuditService loginAuditService, ISysAiService sysAiService)
        {
            this.sysLoginService = sysLoginService;
            this.loginAuditService = loginAuditService;
            this.sysAiService = sysAiService;
        }

        /// <summary>
        /// 查询登录日志
        /// </summary>
        /// <param name="param"></param>
        /// <returns></returns>
        [HttpGet("list")]
        [ActionPermissionFilter(Permission = "monitor:logininfor:list")]
        public IActionResult LoignLogList([FromQuery] SysLogininfoQueryDto param)
        {
            var list = loginAuditService.GetLoginLog(param);

            return SUCCESS(list);
        }
        
        /// <summary>
        /// 查询我的登录日志
        /// </summary>
        /// <param name="param"></param>
        /// <returns></returns>
        [HttpGet("mylist")]
        public IActionResult QueryMyLoignLogList([FromQuery] SysLogininfoQueryDto param)
        {
            param.UserId = HttpContext.GetUId();
            var list = loginAuditService.GetLoginLog(param);

            return SUCCESS(list);
        }

        /// <summary>
        /// 清空登录日志
        /// </summary>
        /// <returns></returns>
        [Log(Title = "清空登录日志", BusinessType = BusinessType.CLEAN)]
        [ActionPermissionFilter(Permission = "monitor:logininfor:remove")]
        [HttpDelete("clean")]
        public IActionResult CleanLoginInfo()
        {
            if (!HttpContextExtension.IsAdmin(HttpContext))
            {
                return ToResponse(ApiResult.Error("操作失败"));
            }
            loginAuditService.TruncateLogininfo();
            return SUCCESS(1);
        }

        /// <summary>
        /// </summary>
        /// <param name="infoIds"></param>
        /// <returns></returns>
        [Log(Title = "删除登录日志", BusinessType = BusinessType.DELETE)]
        [HttpDelete("{infoIds}")]
        [ActionPermissionFilter(Permission = "monitor:logininfor:remove")]
        public IActionResult Remove(string infoIds)
        {
            if (!HttpContextExtension.IsAdmin(HttpContext))
            {
                return ToResponse(ApiResult.Error("操作失败"));
            }
            long[] infoIdss = Tools.SpitLongArrary(infoIds);
            return SUCCESS(loginAuditService.DeleteLogininforByIds(infoIdss));
        }

        /// <summary>
        /// 登录日志导出
        /// </summary>
        /// <returns></returns>
        [Log(BusinessType = BusinessType.EXPORT, IsSaveResponseData = false, Title = "登录日志导出")]
        [HttpGet("export")]
        [ActionPermissionFilter(Permission = "monitor:logininfor:export")]
        public IActionResult Export([FromQuery] SysLogininfor logininfoDto)
        {
            logininfoDto.BeginTime = DateTimeHelper.GetBeginTime(logininfoDto.BeginTime, -1);
            logininfoDto.EndTime = DateTimeHelper.GetBeginTime(logininfoDto.EndTime, 1);
            var exp = Expressionable.Create<SysLogininfor>()
                .And(it => it.LoginTime >= logininfoDto.BeginTime && it.LoginTime <= logininfoDto.EndTime);

            var list = sysLoginService.Queryable().Where(exp.ToExpression())
                .ToList();

            // 与列表接口同口径：导出件常被转发/归档，设备指纹必须脱敏后再落 Excel
            list.MaskField(false, it => it.ClientId, (it, v) => it.ClientId = v, MaskUtil.MaskDeviceId);

            string sFileName = ExportExcel(list, "loginlog", "登录日志");
            return SUCCESS(new { path = "/export/" + sFileName, fileName = sFileName });
        }

        /// <summary>
        /// 查询登录日志统计
        /// </summary>
        /// <returns></returns>
        [HttpGet("statiLoginLog")]
        [ActionPermissionFilter(Permission = "common")]
        public IActionResult QueryStatiLoginLog()
        {
            var list = loginAuditService.GetStatiLoginlog();
            var categories = list.Select(x => x.Date.ToString("dd日")).ToList();
            var numList = list.Select(x => x.Num).ToList();
            return SUCCESS(new { categories, numList });
        }

        /// <summary>
        /// AI 登录日志安全分析：服务端固定 SQL 聚合指标后交由大模型解读，返回 Markdown 报告（不落库）
        /// </summary>
        [HttpPost("aiSecurity")]
        [ActionPermissionFilter(Permission = "monitor:logininfor:ai")]
        [Log(Title = "AI 登录安全分析", BusinessType = BusinessType.OTHER, IsSaveRequestData = false)]
        public async Task<IActionResult> AiSecurity([FromBody] LogAiAnalysisInput input)
        {
            try
            {
                var metrics = sysLoginService.GetLoginSecurityMetrics(input);
                return SUCCESS(await sysAiService.AnalyzeLoginSecurityAsync(metrics));
            }
            catch (Exception ex)
            {
                return ToResponse(ResultCode.FAIL, ex.Message);
            }
        }
    }
}
