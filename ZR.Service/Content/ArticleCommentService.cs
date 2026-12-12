using Infrastructure;
using Infrastructure.Attribute;
using Infrastructure.Cache;
using Infrastructure.Extensions;
using ZR.Model.Content;
using ZR.Model.Content.Dto;
using ZR.Model.social;
using ZR.Model.System;
using ZR.Repository;
using ZR.Service.Content.IService;
using ZR.Service.Social.IService;
using ZR.ServiceCore.Services;

namespace ZR.Service.Content
{
    [AppService(ServiceType = typeof(IArticleCommentService), ServiceLifetime = LifeTime.Transient)]
    public class ArticleCommentService : BaseService<ArticleComment>, IArticleCommentService
    {
        private static readonly NLog.Logger logger = NLog.LogManager.GetCurrentClassLogger();

        /// <summary>
        /// 单条评论内容最大长度
        /// </summary>
        private const int MaxContentLength = 1000;

        /// <summary>
        /// 同一用户对同一条评论的点赞去重有效期（分钟）
        /// </summary>
        private const int PraiseDedupMinutes = 60 * 24 * 30;

        private ISysUserService UserService;
        private IEmailLogService EmailLogService;
        private IArticleService ArticleService;
        private ISysConfigService SysConfigService;
        private ISysUserMsgService UserMsgService;
        private ISocialFansService SocialFansService;
        public ArticleCommentService(
            ISysUserService userService,
            IEmailLogService emailLogService,
            IArticleService articleService,
            ISysConfigService sysConfigService,
            ISysUserMsgService sysUserMsgService,
            ISocialFansService socialFansService)
        {
            this.UserService = userService;
            EmailLogService = emailLogService;
            ArticleService = articleService;
            SysConfigService = sysConfigService;
            UserMsgService = sysUserMsgService;
            SocialFansService = socialFansService;
        }

        /// <summary>
        /// 获取评论列表
        /// </summary>
        /// <param name="dto"></param>
        /// <returns></returns>
        public PagedInfo<ArticleCommentDto> GetMessageList(MessageQueryDto dto)
        {
            var predicate = Expressionable.Create<ArticleComment>();
            predicate.And(it => it.IsDelete == 0);
            // 审核未通过的评论前台不展示；历史数据 / 发布即过审的数据为 0、1，均正常显示
            predicate.And(it => it.AuditStatus != (int)Model.Enum.AuditStatusEnum.Reject);
            predicate.And(it => it.ParentId == dto.CommentId);
            predicate.AndIF(dto.UserId != null, it => it.UserId == dto.UserId);
            predicate.AndIF(dto.TargetId > 0, it => it.TargetId == dto.TargetId);
            EnsureContentVisible(dto.TargetId, dto.CurrentUserId);

            var list = Queryable()
                .LeftJoin<SysUser>((it, u) => it.UserId == u.UserId)
                .OrderByDescending(it => it.Top)
                .OrderByIF(dto.OrderBy == 1, it => it.PraiseNum, OrderByType.Desc)
                // CommentId 兜底排序：热度/置顶会大量并列，缺唯一排序键时分页会出现重复或漏行
                .OrderBy(it => it.CommentId, OrderByType.Desc)
                .Where(predicate.ToExpression())
                .Select((it, u) => new ArticleCommentDto()
                {
                    NickName = u.NickName,
                    Avatar = u.Avatar
                }, true)
                .ToPage(dto);

            FillReplyPreview(list.Result);

            return list;
        }

        /// <summary>
        /// 一级评论下预展示的回复条数
        /// </summary>
        private const int ReplyPreviewNum = 1;

        /// <summary>
        /// 批量填充一级评论的回复预览（首条回复）。
        /// 原实现对每条一级评论单独查一次回复，一页 10 条即 10 次额外 SQL（N+1）；
        /// 现固定为 2 条 SQL：先按 ParentId 分组取最小 CommentId，再按 Id 批量取展示数据。
        /// </summary>
        private void FillReplyPreview(List<ArticleCommentDto> comments)
        {
            if (comments == null || comments.Count == 0) return;

            var parentIds = comments.Where(x => x.ReplyNum > 0).Select(x => x.CommentId).ToList();
            if (parentIds.Count == 0) return;

            var firstReplyIds = Queryable()
                .Where(it => parentIds.Contains(it.ParentId) && it.IsDelete == 0 && it.AuditStatus != (int)Model.Enum.AuditStatusEnum.Reject)
                .GroupBy(it => it.ParentId)
                .Select(it => SqlFunc.AggregateMin(it.CommentId))
                .ToList();

            // 取不到预览明细（回复被删/审核不通过、计数与明细不一致）时不能提前 return，
            // 否则 ReplyNum > 0 但没有「查看更多回复」入口，回复永远看不到
            var firstReplies = firstReplyIds.Count == 0
                ? new Dictionary<long, ArticleCommentDto>()
                : GetCommentQueryableByIds(firstReplyIds)
                    .ToList()
                    .GroupBy(x => x.ParentId)
                    .ToDictionary(g => g.Key, g => g.First());

            foreach (var item in comments)
            {
                if (item.ReplyNum <= 0) continue;
                if (firstReplies.TryGetValue(item.CommentId, out var reply))
                {
                    item.ReplyList = [reply];
                }
                item.HasMore = item.ReplyNum > ReplyPreviewNum || item.ReplyList == null;
            }
        }

        /// <summary>
        /// 获取评论回复列表
        /// </summary>
        /// <param name="pager">分页</param>
        /// <param name="cid"></param>
        /// <returns></returns>
        public PagedInfo<ArticleCommentDto> GetReplyComments(long cid, MessageQueryDto pager)
        {
            // 二级评论按父评论所属内容做可见性校验，否则知道评论Id 就能翻私密内容下的回复
            var parent = GetFirst(f => f.CommentId == cid && f.IsDelete == 0)
                ?? throw new CustomException("评论不存在或已删除");
            EnsureContentVisible(parent.TargetId, pager.CurrentUserId);

            PagedInfo<ArticleCommentDto> list = GetCommentQueryable(cid).ToPage(pager);

            FillReplyNickName(list.Result);
            return list;
        }

        /// <summary>
        /// 评论读取侧的内容可见性校验，与详情接口同口径（已发布 + 公开 + 审核通过），作者本人始终可读。
        /// 原实现只校验「新增评论」，列表接口只按 TargetId 过滤：猜到 TargetId 就能读别人私密/未发布内容下的评论。
        /// </summary>
        private void EnsureContentVisible(long targetId, long userId)
        {
            if (targetId <= 0) throw new CustomException(ResultCode.PARAM_ERROR, "缺少内容Id");

            var content = ArticleService.GetFirst(f => f.Cid == targetId);
            if (content == null) throw new CustomException("内容不存在或已删除");
            if (content.UserId == userId) return;

            if (content.IsPublic != 1 || content.Status != "1" || content.AuditStatus != Model.Enum.AuditStatusEnum.Passed)
            {
                throw new CustomException(ResultCode.CUSTOM_ERROR, "内容不存在或已删除");
            }
        }

        /// <summary>
        /// 批量填充「回复给谁」的昵称，替代原注释掉的逐条查询（N+1）。
        /// </summary>
        private void FillReplyNickName(List<ArticleCommentDto> comments)
        {
            if (comments == null || comments.Count == 0) return;

            var userIds = comments.Where(x => x.ReplyUserId > 0).Select(x => x.ReplyUserId).Distinct().ToList();
            if (userIds.Count == 0) return;

            var userNames = Context.Queryable<SysUser>()
                .Where(u => userIds.Contains(u.UserId))
                .Select(u => new { u.UserId, u.NickName })
                .ToList();
            if (userNames.Count == 0) return;

            var nameMap = userNames.ToDictionary(x => x.UserId, x => x.NickName);
            foreach (var item in comments)
            {
                if (item.ReplyUserId > 0 && nameMap.TryGetValue(item.ReplyUserId, out var nickName))
                {
                    item.ReplyNickName = nickName;
                }
            }
        }

        private ISugarQueryable<ArticleCommentDto> GetCommentQueryable(long cid)
        {
            return Queryable()
                            .LeftJoin<SysUser>((f, u) => f.UserId == u.UserId)
                            .Where(f => f.ParentId == cid && f.IsDelete == 0 && f.AuditStatus != (int)Model.Enum.AuditStatusEnum.Reject)
                            //.WhereIF(cid > 0, f => f.MId > cid)
                            //.Includes(f => f.User.MappingField(z => z.Useridx, () => f.Useridx))
                            .OrderBy(f => f.CommentId)
                            .Select((f, u) => new ArticleCommentDto()
                            {
                                NickName = u.NickName,
                                Avatar = u.Avatar
                            }, true);
        }

        /// <summary>
        /// 按评论 Id 批量取展示数据（含昵称/头像），供列表页回复预览等批量场景使用。
        /// </summary>
        private ISugarQueryable<ArticleCommentDto> GetCommentQueryableByIds(List<long> commentIds)
        {
            return Queryable()
                            .LeftJoin<SysUser>((f, u) => f.UserId == u.UserId)
                            .Where(f => commentIds.Contains(f.CommentId) && f.IsDelete == 0 && f.AuditStatus != (int)Model.Enum.AuditStatusEnum.Reject)
                            .Select((f, u) => new ArticleCommentDto()
                            {
                                NickName = u.NickName,
                                Avatar = u.Avatar
                            }, true);
        }

        /// <summary>
        /// 评论
        /// </summary>
        /// <param name="message"></param>
        /// <returns></returns>
        public ArticleComment AddMessage(ArticleComment message)
        {
            var configInfo = SysConfigService.GetFirst(f => f.ConfigKey == "article.comment") ?? throw new CustomException(ResultCode.CUSTOM_ERROR, "评论失败，请联系管理员");
            var userInfo = UserService.GetById(message.UserId) ?? throw new CustomException("用户不存在");

            if (configInfo.ConfigValue == "1" && userInfo.Phonenumber.IsEmpty())
            {
                throw new CustomException(ResultCode.PHONE_BIND, "请绑定手机号");
            }

            message.Content = message.Content?.Trim();
            if (message.Content.IsEmpty())
            {
                throw new CustomException("评论内容不能为空");
            }
            if (message.Content.Length > MaxContentLength)
            {
                throw new CustomException($"评论内容不能超过{MaxContentLength}个字");
            }

            // 内容必须存在且已发布，否则 contentInfo 为 null 会直接空引用
            var contentInfo = ArticleService.GetById(message.TargetId) ?? throw new CustomException("内容不存在或已删除");
            if (contentInfo.Status != "1")
            {
                throw new CustomException("内容已下线，无法评论");
            }
            if (contentInfo.AuditStatus == Model.Enum.AuditStatusEnum.Reject)
            {
                throw new CustomException("内容未通过审核，无法评论");
            }
            switch (contentInfo.CommentSwitch)
            {
                case Model.Enum.CommentSwitchEnum.ALL:
                    break;
                case Model.Enum.CommentSwitchEnum.FANS:
                    // 仅粉丝可评论：social_fans 里 Userid=关注者(粉丝)、ToUserid=被关注者
                    if (message.UserId != contentInfo.UserId
                        && SocialFansService.GetFirst(x => x.Userid == message.UserId && x.ToUserid == contentInfo.UserId) == null)
                    {
                        throw new CustomException("仅粉丝才能评论");
                    }
                    break;
                case Model.Enum.CommentSwitchEnum.SELF:
                    if (message.UserId != contentInfo.UserId)
                    {
                        throw new CustomException("仅作者才能评论");
                    }
                    break;
                default:
                    break;
            }

            // 回复目标校验：被回复的评论必须存在、未删除，且属于同一内容，否则会造成跨内容挂靠/孤儿回复
            ArticleComment replyComment = null;
            if (message.ReplyId > 0)
            {
                replyComment = GetFirst(f => f.CommentId == message.ReplyId && f.IsDelete == 0)
                    ?? throw new CustomException("回复的评论不存在或已删除");
                if (replyComment.TargetId != message.TargetId)
                {
                    throw new CustomException("回复的评论不属于当前内容");
                }
                // 被回复人取权威值，不采信前端传入的回复用户 id
                message.ReplyUserId = replyComment.UserId;
                message.ParentId = replyComment.ParentId > 0 ? replyComment.ParentId : replyComment.CommentId;
            }

            ArticleComment parentComment = null;
            if (message.ParentId > 0)
            {
                parentComment = GetFirst(f => f.CommentId == message.ParentId && f.IsDelete == 0)
                    ?? throw new CustomException("回复的评论不存在或已删除");
                if (parentComment.TargetId != message.TargetId)
                {
                    throw new CustomException("回复的评论不属于当前内容");
                }
                // 只保留一层父级，避免多级嵌套导致的孤儿数据
                if (parentComment.ParentId > 0)
                {
                    message.ParentId = parentComment.ParentId;
                }
                // 没有指定被回复的回复时，不展示「回复 xxx」，也不采信前端传入的回复人
                if (message.ReplyId <= 0)
                {
                    message.ReplyUserId = 0;
                }
            }
            else
            {
                message.ReplyId = 0;
                message.ReplyUserId = 0;
            }

            // 主键/计数/状态只能由服务端决定，避免客户端传值落库
            message.CommentId = 0;
            message.PraiseNum = 0;
            message.ReplyNum = 0;
            message.Top = 0;
            message.IsDelete = 0;
            message.AuthorReply = 0;
            // 当前没有评论审核后台，发布即过审；如后续接入审核，改为 Review 并把列表过滤条件同步调整
            message.AuditStatus = (int)Model.Enum.AuditStatusEnum.Passed;
            message.Location = HttpContextExtension.GetIpInfo(message.UserIP);
            message.AddTime = DateTime.Now;

            ArticleComment result = null;
            var r = UseTran(() =>
            {
                result = InsertReturnEntity(message);
                if (result == null || result.CommentId <= 0)
                {
                    throw new CustomException("评论失败，请稍后重试");
                }

                if (message.ParentId > 0)
                {
                    //评论表 评论数 + 1
                    Update(it => it.CommentId == message.ParentId, it => new ArticleComment() { ReplyNum = it.ReplyNum + 1 });
                }

                //内容表评论数加1
                if (message.TargetId > 0)
                {
                    ArticleService.Update(it => it.Cid == message.TargetId, it => new Article() { CommentNum = it.CommentNum + 1 });
                }
            });
            if (!r.IsSuccess)
            {
                logger.Error($"评论保存失败：TargetId={message.TargetId}, ParentId={message.ParentId}, UserId={message.UserId}, Error={r.ErrorMessage}");
                throw new CustomException("评论失败，请稍后重试");
            }

            // 通知：优先通知被回复的人（原实现把 TargetId 当 CommentId 查，会通知到 Id 恰好相同的其他人），
            // 再通知内容作者；同一人不重复发，自己评论自己不发。
            var notifyUserIds = new List<long>();
            if (replyComment != null)
            {
                notifyUserIds.Add(replyComment.UserId);
            }
            else if (parentComment != null)
            {
                notifyUserIds.Add(parentComment.UserId);
            }
            notifyUserIds.Add(contentInfo.UserId);
            foreach (var toUserId in notifyUserIds.Distinct())
            {
                if (toUserId <= 0 || toUserId == message.UserId) continue;
                UserMsgService.AddSysUserMsg(toUserId, message.Content, UserMsgType.COMMENT);
            }

            return result;
        }

        /// <summary>
        /// 评论点赞
        /// </summary>
        /// <param name="mid">评论ID</param>
        /// <param name="userId">当前登录用户</param>
        /// <returns>点赞后的点赞数（并发下为近似值）</returns>
        public int PraiseMessage(long mid, long userId)
        {
            if (userId <= 0) throw new CustomException(ResultCode.DENY, "登录状态已失效");

            var info = GetById(mid);
            if (info == null || info.IsDelete == 1) throw new CustomException("评论不存在或已删除");

            // 一人一赞：原实现只做 PraiseNum+1，同一账号可无限刷赞。
            // 这里用缓存做轻量去重（Redis 已初始化时跨实例生效），未新增点赞记录表；
            // 如需严格去重与「取消点赞」，需补 article_comment_praise 记录表。
            if (!CacheStore.Default.TrySet($"comment:praise:{mid}:{userId}", 1, PraiseDedupMinutes))
            {
                throw new CustomException("已经点过赞了");
            }

            var rows = Context.Updateable<ArticleComment>()
                .SetColumns(it => it.PraiseNum == it.PraiseNum + 1)
                .Where(it => it.CommentId == mid && it.IsDelete == 0)
                .ExecuteCommand();
            if (rows <= 0)
            {
                // 并发删除等导致未更新成功，释放占位，避免用户永远无法再点赞
                CacheStore.Default.Remove($"comment:praise:{mid}:{userId}");
                throw new CustomException("评论不存在或已删除");
            }
            return info.PraiseNum + 1;
        }

        /// <summary>
        /// 删除评论
        /// </summary>
        /// <param name="commentId">评论ID</param>
        /// <param name="userId">当前登录用户</param>
        /// <returns>实际删除的条数（一级评论连同其下回复）</returns>
        public int DeleteMessage(long commentId, long userId)
        {
            var info = GetById(commentId);
            if (info == null || info.IsDelete == 1) throw new CustomException("评论不存在或已删除");

            var postInfo = ArticleService.GetById(info.TargetId);
            // 内容作者可删任意评论，评论作者可删自己的；内容已被删除时只允许评论作者删自己的评论
            if (userId != info.UserId && (postInfo == null || userId != postInfo.UserId))
            {
                // 原来 return 0 接口仍返回成功，前端会提示「删除成功」并本地移除，实际数据还在
                throw new CustomException(ResultCode.DENY, "无权删除该评论");
            }

            var deleteNum = 0;
            var result = UseTran(() =>
            {
                if (info.ParentId == 0)
                {
                    // 一级评论：连同其下回复一起逻辑删除，否则回复会变成挂在已删评论下的孤儿数据
                    var childIds = Context.Queryable<ArticleComment>()
                        .Where(f => f.ParentId == commentId && f.IsDelete == 0)
                        .Select(f => f.CommentId)
                        .ToList();
                    deleteNum = 1 + childIds.Count;
                    if (childIds.Count > 0)
                    {
                        Update(it => childIds.Contains(it.CommentId), it => new ArticleComment() { IsDelete = 1 });
                    }
                }
                else
                {
                    deleteNum = 1;
                }

                Update(it => it.CommentId == commentId, it => new ArticleComment() { IsDelete = 1 });
                if (info.ParentId > 0)
                {
                    //评论表 评论数 - 1
                    Update(it => it.CommentId == info.ParentId && it.ReplyNum > 0, it => new ArticleComment() { ReplyNum = it.ReplyNum - 1 });
                }
                //减少内容评论次数：按实际删除条数（不再用 ReplyNum 估算），并防止计数被扣成负数
                if (info.TargetId > 0 && deleteNum > 0)
                {
                    ArticleService.Update(it => it.Cid == info.TargetId && it.CommentNum >= deleteNum, it => new Article()
                    {
                        CommentNum = it.CommentNum - deleteNum
                    });
                }
            });
            if (!result.IsSuccess)
            {
                logger.Error($"评论删除失败：CommentId={commentId}, UserId={userId}, Error={result.ErrorMessage}");
            }
            return result.IsSuccess ? deleteNum : 0;
        }

        /// <summary>
        /// 获取评论列表
        /// </summary>
        /// <param name="dto"></param>
        /// <returns></returns>
        public PagedInfo<ArticleCommentDto> GetMyMessageList(MessageQueryDto dto)
        {
            if (dto.UserId == null || dto.UserId <= 0)
            {
                throw new CustomException("查询我的评论必须指定用户");
            }
            var userId = dto.UserId.Value;

            var predicate = Expressionable.Create<ArticleComment>();
            predicate.And(it => it.IsDelete == 0);
            // 与前台列表口径一致：审核未通过的评论不在「我的评论」里展示
            predicate.And(it => it.AuditStatus != (int)Model.Enum.AuditStatusEnum.Reject);
            //predicate.And(it => it.ParentId == dto.MId);
            //我的评论强制按当前用户过滤，不能查全量
            predicate.And(it => it.UserId == userId);
            // 起止时间各自独立判断：原写法把 EndAddTime 与 BeginAddTime 绑在一起，
            // 只传开始时间时 EndAddTime 为 null，条件恒不成立 → 查不到任何数据
            predicate.AndIF(dto.BeginAddTime != null, it => it.AddTime >= dto.BeginAddTime);
            predicate.AndIF(dto.EndAddTime != null, it => it.AddTime <= dto.EndAddTime);

            return Queryable()
                .OrderByIF(dto.OrderBy == 1, it => it.PraiseNum, OrderByType.Desc)
                // CommentId 兜底排序，保证分页稳定
                .OrderBy(it => it.CommentId, OrderByType.Desc)
                .Where(predicate.ToExpression())
                //.Select((it, u) => new MessageDto()
                //{
                //    MId = it.MId.SelectAll(),
                //    //NickName = u.NickName,
                //    //Avatar = u.Avatar
                //}, true)
                .ToPage<ArticleComment, ArticleCommentDto>(dto);
        }

        /// <summary>
        /// 置顶评论（top 为当前置顶值，<=0 表示置顶、>0 表示取消置顶）
        /// </summary>
        /// <param name="commentId">评论ID</param>
        /// <param name="top">当前置顶时间戳</param>
        /// <param name="userId">当前登录用户</param>
        /// <returns>置顶时间戳，0 表示取消置顶</returns>
        public long TopMessage(long commentId, long top, long userId)
        {
            if (userId <= 0) throw new CustomException(ResultCode.DENY, "登录状态已失效");

            var info = GetById(commentId);
            if (info == null || info.IsDelete == 1) throw new CustomException("评论不存在或已删除");
            if (info.ParentId > 0) throw new CustomException("回复不支持置顶");

            // 用评论自身的内容 id 校验归属：原实现用前端传入的 targetId 查文章，
            // 既能拿自己的内容去置顶别人内容下的评论，又会触发详情接口自增浏览量、写浏览日志
            var postInfo = ArticleService.GetById(info.TargetId) ?? throw new CustomException("内容不存在或已删除");
            if (postInfo.UserId != userId) throw new CustomException(ResultCode.DENY, "无权操作");

            long time = 0;
            if (top <= 0)
            {
                time = DateTimeHelper.GetUnixTimeStamp(DateTime.Now);
            }
            var rows = Update(it => it.CommentId == commentId && it.IsDelete == 0, it => new ArticleComment() { Top = time });
            if (rows <= 0) throw new CustomException("操作失败，请稍后重试");
            logger.Info($"评论置顶变更：CommentId={commentId}, TargetId={info.TargetId}, Operator={userId}, Top={info.Top}→{time}");
            return time;
        }
    }
}
