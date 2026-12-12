using Infrastructure;
using Infrastructure.Attribute;
using Infrastructure.Cache;
using ZR.Model.Content;
using ZR.Model.Enum;
using ZR.Service.Content.IService;
using ZR.ServiceCore.Services;

namespace ZR.Service.Content
{
    [AppService(ServiceType = typeof(IArticlePraiseService), ServiceLifetime = LifeTime.Transient)]
    public class ArticlePraiseService : BaseService<ArticlePraise>, IArticlePraiseService
    {
        private static readonly NLog.Logger logger = NLog.LogManager.GetCurrentClassLogger();

        /// <summary>
        /// 点赞并发占位 key 前缀（同一用户对同一内容同一时刻只允许一个请求执行读-写）
        /// </summary>
        private const string PraiseLockKeyPrefix = "article:praise:lock:";

        private IArticleService _articleService;
        private ISysUserMsgService _sysUserMsgService;

        /// <summary>
        /// 
        /// </summary>
        /// <param name="articleService"></param>
        /// <param name="userMsgService"></param>
        public ArticlePraiseService(IArticleService articleService, ISysUserMsgService userMsgService)
        {
            _articleService = articleService;
            _sysUserMsgService = userMsgService;
        }

        /// <summary>
        /// 点赞
        /// </summary>
        /// <param name="dto"></param>
        /// <returns></returns>
        public int Praise(ArticlePraise dto)
        {
            if (dto == null || dto.ArticleId <= 0) throw new CustomException(ResultCode.PARAM_ERROR, "缺少内容Id");
            if (dto.UserId <= 0) throw new CustomException(ResultCode.DENY, "登录状态已失效");

            // 收件人只能取内容作者：ToUserId 由前端传入时可被伪造成任意用户，等于给全站刷站内消息
            var articleInfo = _articleService.GetFirst(f => f.Cid == dto.ArticleId);
            if (articleInfo == null) throw new CustomException("内容不存在或已删除");
            if (articleInfo.UserId != dto.UserId
                && (articleInfo.Status != "1" || articleInfo.IsPublic != 1 || articleInfo.AuditStatus != AuditStatusEnum.Passed))
            {
                throw new CustomException("内容不存在或已删除");
            }
            dto.ToUserId = articleInfo.UserId;

            // 并发防重：先读后写必须在同一临界区内，否则双击会各插一条点赞记录、点赞数也加两次
            var lockKey = PraiseLockKeyPrefix + dto.ArticleId + ":" + dto.UserId;
            if (!CacheStore.Default.TrySet(lockKey, 1, 1))
            {
                throw new CustomException("操作太频繁，请稍后再试");
            }

            int isPraise = 0;
            try
            {
                var praiseInfo = GetFirst(f => f.UserId == dto.UserId && f.ArticleId == dto.ArticleId);
                var r = UseTran(() =>
                {
                    //第一次点赞插入数据
                    if (praiseInfo == null)
                    {
                        Insertable(dto).ExecuteReturnSnowflakeId();
                        _articleService.PraiseArticle(dto.ArticleId);
                        isPraise = 1;

                        if (dto.UserId != dto.ToUserId)
                        {
                            _sysUserMsgService.AddSysUserMsg(new SysUserMsg()
                            {
                                FromUserid = dto.UserId,
                                UserId = dto.ToUserId,
                                Content = "赞了你的内容",
                                MsgType = UserMsgType.PRAISE,
                                TargetId = dto.ArticleId,
                            });
                        }
                    }
                    else
                    {
                        if (praiseInfo.IsDelete == 0)
                        {
                            // 只有真的把点赞记录置为已删除时才递减：并发/重复取消会让计数变成负数
                            if (CanclePraise(dto.UserId, dto.ArticleId) > 0)
                            {
                                _articleService.CancelPraise(dto.ArticleId);
                            }
                        }
                        else
                        {
                            //恢复点赞为未删除状态
                            if (PlusPraise(praiseInfo.PId) > 0)
                            {
                                _articleService.PraiseArticle(dto.ArticleId);
                            }
                            isPraise = 1;
                        }
                    }
                });
                if (!r.IsSuccess)
                {
                    logger.Error($"点赞失败：ArticleId={dto.ArticleId}, UserId={dto.UserId}, Error={r.ErrorMessage}");
                    throw new CustomException("操作失败，请稍后重试");
                }
            }
            finally
            {
                CacheStore.Default.Remove(lockKey);
            }

            return isPraise;
        }

        /// <summary>
        /// 取消点赞点赞
        /// </summary>
        /// <param name="userid"></param>
        /// <param name="articleId"></param>
        /// <returns></returns>
        public int CanclePraise(long userid, long articleId)
        {
            return Deleteable()
                .Where(f => f.ArticleId == articleId && f.UserId == userid && f.IsDelete == 0)
                .IsLogic()
                .ExecuteCommand(deleteValue: 1);
        }

        /// <summary>
        /// 恢复点赞
        /// </summary>
        /// <param name="pid"></param>
        /// <returns></returns>
        public int PlusPraise(long pid)
        {
            return Deleteable()
                .Where(f => f.PId == pid)
                .IsLogic()
                .ExecuteCommand(deleteValue: 0);
        }
    }
}
