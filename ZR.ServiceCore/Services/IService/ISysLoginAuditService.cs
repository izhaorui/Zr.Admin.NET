using ZR.Model;
using ZR.Model.System;
using ZR.Model.System.Dto;
using ZR.ServiceCore.Model.Dto;

namespace ZR.ServiceCore.Services
{
    public interface ISysLoginAuditService : IBaseService<SysLogininfor>
    {
        PagedInfo<SysLogininfor> GetLoginLog(SysLogininfoQueryDto logininfoDto);

        void AddLoginInfo(SysLogininfor sysLogininfor, string tenantId = null);

        void TruncateLogininfo();

        int DeleteLogininforByIds(long[] ids);

        List<StatiLoginLogDto> GetStatiLoginlog();
    }
}
