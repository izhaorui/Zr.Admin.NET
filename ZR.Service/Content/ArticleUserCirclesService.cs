using Infrastructure;
using Infrastructure.Attribute;
using Infrastructure.Cache;
using ZR.Model.Content;
using ZR.Model.Content.Dto;
using ZR.Repository;
using ZR.Service.Content.IService;

namespace ZR.Service.Content
{
    /// <summary>
    /// 用户加入圈子Service业务层处理
    /// </summary>
    [AppService(ServiceType = typeof(IArticleUserCirclesService), ServiceLifetime = LifeTime.Transient)]
    public class ArticleUserCirclesService : BaseService<ArticleUserCircles>, IArticleUserCirclesService
    {
        private readonly IArticleCategoryService _articleCategoryService;
        public ArticleUserCirclesService(IArticleCategoryService articleCategoryService)
        {
            _articleCategoryService = articleCategoryService;
        }

        /// <summary>
        /// 查询用户加入圈子列表
        /// </summary>
        /// <param name="parm"></param>
        /// <returns></returns>
        public PagedInfo<ArticleUserCirclesDto> GetList(ArticleUserCirclesQueryDto parm)
        {
            var predicate = QueryExp(parm);

            var response = Queryable()
                .Where(predicate.ToExpression())
                .ToPage<ArticleUserCircles, ArticleUserCirclesDto>(parm);

            return response;
        }

        /// <summary>
        /// 获取详情
        /// </summary>
        /// <param name="Id"></param>
        /// <returns></returns>
        public ArticleUserCircles GetInfo(int Id)
        {
            var response = Queryable()
                .Where(x => x.Id == Id)
                .First();

            return response;
        }

        /// <summary>
        /// 查询表达式
        /// </summary>
        /// <param name="parm"></param>
        /// <returns></returns>
        private static Expressionable<ArticleUserCircles> QueryExp(ArticleUserCirclesQueryDto parm)
        {
            var predicate = Expressionable.Create<ArticleUserCircles>();

            return predicate;
        }


        #region 前端接口

        /// <summary>
        /// 用户加入圈子
        /// </summary>
        /// <param name="userId"></param>
        /// <param name="categoryId"></param>
        /// <returns></returns>
        public int JoinCircle(int userId, int categoryId)
        {
            if (userId <= 0) throw new CustomException(ResultCode.DENY, "登录状态已失效");
            if (categoryId <= 0) throw new CustomException(ResultCode.PARAM_ERROR, "缺少圈子Id");
            if (_articleCategoryService.GetFirst(x => x.CategoryId == categoryId) == null)
            {
                throw new CustomException("圈子不存在");
            }

            // 并发防重：先查后插不在同一临界区时，双击会插入两条记录并把 JoinNum 加两次
            var lockKey = $"circle:join:{categoryId}:{userId}";
            if (!CacheStore.Default.TrySet(lockKey, 1, 1))
            {
                throw new CustomException("操作太频繁，请稍后再试");
            }
            try
            {
                if (IsJoin(userId, categoryId) == 1)
                {
                    throw new CustomException("您已加入");
                }
                var entity = new ArticleUserCircles
                {
                    UserId = userId,
                    CategoryId = categoryId,
                    JoinTime = DateTime.Now,
                    Status = 1
                };
                var result = UseTran2(() =>
                {
                    // 插入用户圈子
                    Insert(entity);
                    // 更新圈子加入人数
                    _articleCategoryService.PlusJoinNum(categoryId);
                });

                return result ? 1 : 0;
            }
            finally
            {
                CacheStore.Default.Remove(lockKey);
            }
        }
        
        /// <summary>
        /// 删除用户加入圈子
        /// </summary>
        /// <param name="userId"></param>
        /// <param name="categoryId"></param>
        /// <returns></returns>
        public int RemoveCircle(int userId, int categoryId)
        {
            if (userId <= 0) throw new CustomException(ResultCode.DENY, "登录状态已失效");
            if (categoryId <= 0) throw new CustomException(ResultCode.PARAM_ERROR, "缺少圈子Id");

            // 只有真的删到记录才递减人数：原来无论是否加入都 -1，重复点退出会把 JoinNum 扣成负数
            var deleteNum = 0;
            var result = UseTran2(() =>
            {
                deleteNum = Delete(x => x.CategoryId == categoryId && x.UserId == userId) ? 1 : 0;
                if (deleteNum > 0)
                {
                    // 更新圈子加入人数
                    _articleCategoryService.ReduceJoinNum(categoryId);
                }
            });

            return result ? deleteNum : 0;
        }

        /// <summary>
        /// 是否加入
        /// </summary>
        /// <param name="userId"></param>
        /// <param name="categoryId"></param>
        /// <returns></returns>
        public int IsJoin(int userId, int categoryId)
        {
            var query = Queryable()
                            .Where(x => x.UserId == userId && x.CategoryId == categoryId)
                            .First();
            return query == null ? 0 : 1;
        }

        /// <summary>
        /// 查询我的圈子
        /// </summary>
        /// <param name="userId"></param>
        /// <returns></returns>
        public List<ArticleCategoryDto> GetMyJoinCircles(int userId)
        {
            var response = Queryable()
                .LeftJoin<ArticleCategory>((it, c) => it.CategoryId == c.CategoryId)
                .Where((it,c) => it.UserId == userId)
                .Select((it, c) => new ArticleCategoryDto()
                {

                }, true)
                .ToList();

            return response;
        }
        #endregion
    }
}