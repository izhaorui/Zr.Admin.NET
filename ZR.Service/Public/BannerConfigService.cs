using Infrastructure;
using Infrastructure.Attribute;
using Mapster;
using ZR.Model.Public;
using ZR.Model.Public.Dto;
using ZR.Repository;
using ZR.Service.Public.IPublicService;

namespace ZR.Service.Public
{
    /// <summary>
    /// 广告管理Service业务层处理
    /// </summary>
    [AppService(ServiceType = typeof(IBannerConfigService), ServiceLifetime = LifeTime.Transient)]
    public class BannerConfigService : BaseService<BannerConfig>, IBannerConfigService
    {
        /// <summary>
        /// 查询广告管理列表
        /// </summary>
        /// <param name="parm"></param>
        /// <returns></returns>
        public PagedInfo<BannerConfigDto> GetList(BannerConfigQueryDto parm)
        {
            var predicate = QueryExp(parm);

            var response = Queryable()
                .Where(predicate.ToExpression())
                .ToPage<BannerConfig, BannerConfigDto>(parm);

            return response;
        }

        /// <summary>
        /// 获取详情
        /// </summary>
        /// <param name="Id"></param>
        /// <returns></returns>
        public BannerConfig GetInfo(int Id)
        {
            var response = Queryable()
                .Where(x => x.Id == Id)
                .First();

            return response;
        }

        /// <summary>
        /// 添加广告管理
        /// </summary>
        /// <param name="model"></param>
        /// <returns></returns>
        public BannerConfig AddBannerConfig(BannerConfig model)
        {
            return Insertable(model).ExecuteReturnEntity();
        }

        /// <summary>
        /// 修改广告管理
        /// </summary>
        /// <param name="model"></param>
        /// <returns></returns>
        public int UpdateBannerConfig(BannerConfig model)
        {
            return Update(model, false, "修改广告管理");
        }

        /// <summary>
        /// 导出广告管理
        /// </summary>
        /// <param name="parm"></param>
        /// <returns></returns>
        public PagedInfo<BannerConfigDto> ExportList(BannerConfigQueryDto parm)
        {
            var predicate = QueryExp(parm);

            var response = Queryable()
                .Where(predicate.ToExpression())
                .Select((it) => new BannerConfigDto()
                {
                    ShowStatusLabel = it.ShowStatus.GetConfigValue<Model.System.SysDictData>("sys_common_status"),
                }, true)
                .ToPage(parm);

            return response;
        }

        /// <summary>
        /// 查询导出表达式
        /// </summary>
        /// <param name="parm"></param>
        /// <returns></returns>
        private static Expressionable<BannerConfig> QueryExp(BannerConfigQueryDto parm)
        {
            var predicate = Expressionable.Create<BannerConfig>();

            predicate = predicate.AndIF(!string.IsNullOrEmpty(parm.Title), it => it.Title.Contains(parm.Title));
            predicate = predicate.AndIF(parm.JumpType != null, it => it.JumpType == parm.JumpType);
            predicate = predicate.AndIF(parm.ShowStatus != null, it => it.ShowStatus == parm.ShowStatus);
            predicate = predicate.AndIF(parm.AdType != null, it => it.AdType == parm.AdType);
            return predicate;
        }

        /// <summary>
        /// 查询广告管理列表
        /// </summary>
        /// <param name="parm"></param>
        /// <returns></returns>
        public List<BannerConfigDto> GetBannerList(BannerConfigQueryDto parm)
        {
            var predicate = Expressionable.Create<BannerConfig>();
            var now = DateTime.Now;
            predicate = predicate.And(it => it.ShowStatus == 0);
            predicate = predicate.AndIF(parm.AdType != null, it => it.AdType == parm.AdType);
            predicate = predicate.And(it => it.BeginTime <= now && it.EndTime >= now);

            var response = Queryable()
                .Where(predicate.ToExpression())
                .ToList();

            return response.Adapt<List<BannerConfigDto>>();
        }

        /// <summary>
        /// 批量保存排序
        /// </summary>
        /// <param name="parms"></param>
        /// <returns></returns>
        public int UpdateSortBatch(List<BannerConfigSortDto> parms)
        {
            // 校验放在事务之前，避免异常被吞成笼统的"保存失败"
            if (parms == null || parms.Count == 0)
            {
                throw new CustomException("排序数据不能为空");
            }

            // 同一 id 重复提交时以最后一条为准
            var items = parms.Where(x => x.Id > 0)
                .GroupBy(x => x.Id)
                .Select(g => g.Last())
                .ToList();
            if (items.Count == 0)
            {
                throw new CustomException("排序数据不能为空");
            }

            // 只更新已存在的广告，避免脏 id 穿透
            var ids = items.Select(x => x.Id).ToList();
            var existsIds = Queryable().Where(x => ids.Contains(x.Id)).Select(x => x.Id).ToList();
            var invalidIds = ids.Except(existsIds).ToList();
            if (invalidIds.Count > 0)
            {
                throw new CustomException($"广告不存在：{string.Join(",", invalidIds)}");
            }

            var updateList = items.Select(x => new BannerConfig
            {
                Id = x.Id,
                SortId = x.SortId,
            }).ToList();

            var result = UseTran(() =>
            {
                Context.Updateable(updateList)
                    .WhereColumns(it => new { it.Id })
                    .UpdateColumns(it => new { it.SortId })
                    .ExecuteCommand();
            });
            if (!result.IsSuccess)
            {
                throw result.ErrorException ?? new CustomException("批量保存排序失败：" + result.ErrorMessage);
            }

            return updateList.Count;
        }
    }
}