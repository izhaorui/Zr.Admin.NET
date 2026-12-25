using Infrastructure;
using Infrastructure.Attribute;
using ZR.Common;
using ZR.Infrastructure.Constant;
using ZR.Infrastructure.Helper;
using ZR.Model;
using ZR.Model.System;
using ZR.Model.System.Dto;
using ZR.Repository;
using ZR.ServiceCore.Model.Dto;

namespace ZR.ServiceCore.Services
{
    [AppService(ServiceType = typeof(ISysLoginAuditService), ServiceLifetime = LifeTime.Transient)]
    public class SysLoginAuditService : BaseService<SysLogininfor>, ISysLoginAuditService
    {
        public PagedInfo<SysLogininfor> GetLoginLog(SysLogininfoQueryDto logininfoDto)
        {
            var db = ResolveTenantDb();
            var exp = Expressionable.Create<SysLogininfor>();

            exp.AndIF(logininfoDto.BeginTime == null, it => it.LoginTime >= DateTime.Now.ToShortDateString().ParseToDateTime());
            exp.AndIF(logininfoDto.BeginTime != null, it => it.LoginTime >= logininfoDto.BeginTime && it.LoginTime <= logininfoDto.EndTime);
            exp.AndIF(logininfoDto.UserId != null, it => it.UserId == logininfoDto.UserId);
            exp.AndIF(logininfoDto.Status.IfNotEmpty(), f => f.Status == logininfoDto.Status);
            exp.AndIF(logininfoDto.Ipaddr.IfNotEmpty(), f => f.Ipaddr == logininfoDto.Ipaddr);
            exp.AndIF(logininfoDto.UserName.IfNotEmpty(), f => f.UserName.Contains(logininfoDto.UserName));
            exp.AndIF(logininfoDto.AuthType == LoginAuthType.OAuth, f => f.AuthType.StartsWith(LoginAuthType.OAuth));
            exp.AndIF(logininfoDto.AuthType.IfNotEmpty() && logininfoDto.AuthType != LoginAuthType.OAuth,
                f => f.AuthType == logininfoDto.AuthType);
            exp.AndIF(logininfoDto.TwoFactorType.IfNotEmpty(), f => f.TwoFactorType == logininfoDto.TwoFactorType);

            var query = db.Queryable<SysLogininfor>().ApplyScope().Where(exp.ToExpression())
                .OrderBy(it => it.InfoId, OrderByType.Desc);

            var list = query.ToPage(logininfoDto);
            list.Result.MaskField(
                HttpContextExtension.HasSensitivePerm(App.HttpContext, SensitivePerms.ViewRealIP),
                it => it.Ipaddr, (it, v) => it.Ipaddr = v, MaskUtil.MaskIp);
            list.Result.MaskField(false, it => it.ClientId, (it, v) => it.ClientId = v, MaskUtil.MaskDeviceId);
            return list;
        }

        public void AddLoginInfo(SysLogininfor sysLogininfor, string tenantId = null)
        {
            var db = ResolveTenantDb(tenantId);
            db.Insertable(sysLogininfor).ExecuteCommand();
        }

        public void TruncateLogininfo()
        {
            var newTableName = $"sys_logininfor_{DateTime.Now:yyyyMMdd}";
            if (Queryable().Any() && !Context.DbMaintenance.IsAnyTable(newTableName))
            {
                Context.DbMaintenance.BackupTable("sys_logininfor", newTableName);
            }

            Truncate();
        }

        public int DeleteLogininforByIds(long[] ids)
        {
            return Delete(ids);
        }

        public List<StatiLoginLogDto> GetStatiLoginlog()
        {
            var db = ResolveTenantDb();
            var time = DateTime.Now;

            var days = (time.AddMonths(1) - time).Days;
            var dayArray = Enumerable.Range(1, days).Select(it => Convert.ToDateTime(time.ToString("yyyy-MM-" + it))).ToList();

            var queryableLeft = db.Reportable(dayArray).ToQueryable<DateTime>();
            var queryableRight = db.Queryable<SysLogininfor>().ApplyScope();
            var list = db.Queryable(queryableLeft, queryableRight, JoinType.Left, (x1, x2)
                 => x2.LoginTime.ToString("yyyy-MM-dd") == x1.ColumnName.ToString("yyyy-MM-dd"))
                .GroupBy((x1, x2) => x1.ColumnName)
                .Where((x1, x2) => x1.ColumnName >= DateTime.Now.AddDays(-7) && x1.ColumnName <= DateTime.Now)
                .Select((x1, x2) => new StatiLoginLogDto()
                {
                    DeRepeatNum = SqlFunc.AggregateDistinctCount(x2.Ipaddr),
                    Num = SqlFunc.AggregateCount(x2.InfoId),
                    Date = x1.ColumnName,
                })
                .Mapper(it =>
                {
                    it.WeekName = Tools.GetWeekByDate(it.Date);
                }).ToList();
            return list;
        }
    }
}
