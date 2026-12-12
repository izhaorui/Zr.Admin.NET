using ZR.Model.Enum;

namespace ZR.Model.Content.Dto
{
    public class ArticleQueryDto : PagerInfo
    {
        public long? UserId { get; set; }
        public string Status { get; set; }
        public string Title { get; set; }
        public string AbstractText { get; set; }
        public int? IsPublic { get; set; }
        public int? IsTop { get; set; }
        public int? CategoryId { get; set; }
        public DateTime? BeginTime { get; set; }
        public DateTime? EndTime { get; set; }
        public int? ArticleType { get; set; }
        /// <summary>
        /// 1、最新 2、私密 3、热门
        /// </summary>
        public int TabId { get; set; }
        /// <summary>
        /// 话题ID
        /// </summary>
        public int? TopicId { get; set; }
        /// <summary>
        /// 排序 1、热门 2、最新
        /// </summary>
        public int? OrderBy { get; set; }
        /// <summary>
        /// 审核状态
        /// </summary>
        public AuditStatusEnum? AuditStatus { get; set; }
        /// <summary>
        /// 查询我加入的圈子
        /// </summary>
        public bool QueryMyJoin { get; set; }
        /// <summary>
        /// 搜索内容
        /// </summary>
        public string SearchText { get; set; }
    }

    /// <summary>
    /// 输入输出对象
    /// </summary>
    public class ArticleDto
    {
        [Required(ErrorMessage = "Cid不能为空")]
        public long Cid { get; set; }
        //[Required(ErrorMessage = "标题不能为空")]
        public string Title { get; set; }
        [Required(ErrorMessage = "内容不能为空")]
        public string Content { get; set; }

        public long? UserId { get; set; }

        public string Status { get; set; }

        public string EditorType { get; set; }

        public string Tags { get; set; }

        public int Hits { get; set; }

        public int? CategoryId { get; set; }

        public DateTime? CreateTime { get; set; }

        public DateTime? UpdateTime { get; set; }

        public string AuthorName { get; set; }

        public string CoverUrl { get; set; }

        public ArticleCategoryDto CategoryNav { get; set; }
        public string[] TagList
        {
            get
            {
                return Tags?.Split(',', StringSplitOptions.RemoveEmptyEntries) ?? Array.Empty<string>();
            }
        }
        public int IsPublic { get; set; } = 1;
        public string AbstractText { get; set; }
        public int IsTop { get; set; }
        /// <summary>
        /// 内容类型
        /// </summary>
        public ArticleTypeEnum ArticleType { get; set; }
        /// <summary>
        /// 点赞数
        /// </summary>
        public int PraiseNum { get; set; }
        /// <summary>
        /// 评论数
        /// </summary>
        public int CommentNum { get; set; }
        /// <summary>
        /// 分享数
        /// </summary>
        public int ShareNum { get; set; }
        /// <summary>
        /// 用户IP
        /// </summary>
        [JsonIgnore]
        public string UserIP { get; set; }
        /// <summary>
        /// 地理位置
        /// </summary>
        [JsonIgnore]
        public string Location { get; set; }
        /// <summary>
        /// 封面图片集合
        /// </summary>
        public string[] CoverImgList
        {
            get
            {
                return CoverUrl?.Split(',', StringSplitOptions.RemoveEmptyEntries) ?? Array.Empty<string>();
            }
        }
        /// <summary>
        /// 地理位置
        /// </summary>
        public string Position
        {
            get
            {
                var temp_location = Location?.Split("-")?[0];

                if (temp_location == "0")
                {
                    return "IP未知";
                }
                return temp_location?.Replace("省", "");
            }
        }
        /// <summary>
        /// 是否点赞
        /// </summary>
        public int IsPraise { get; set; }
        public long TopicId { get; set; }
        public string TopicName { get; set; }
        public ArticleUser User { get; set; }
        /// <summary>
        /// 审核状态
        /// </summary>
        public AuditStatusEnum? AuditStatus { get; set; }
        public CommentSwitchEnum? CommentSwitch { get; set; }
    }

    /// <summary>
    /// 文章导入对象（Excel）
    /// </summary>
    public class ArticleImportDto
    {
        [ExcelColumn(Width = 18, Name = "标题")]
        [ExcelColumnName("标题")]
        public string Title { get; set; }

        [ExcelColumn(Width = 18, Name = "摘要")]
        [ExcelColumnName("摘要")]
        public string AbstractText { get; set; }

        [ExcelColumn(Width = 14, Name = "是否公开 1是 0否")]
        [ExcelColumnName("是否公开 1是 0否")]
        public string IsPublic { get; set; }

        [ExcelColumn(Width = 30, Name = "内容")]
        [ExcelColumnName("内容")]
        public string Content { get; set; }

        [ExcelColumn(Ignore = true)]
        public int? ArticleType { get; set; }

        [ExcelColumn(Width = 15, Name = "编辑器类型")]
        [ExcelColumnName("编辑器类型")]
        public string EditorType { get; set; }
    }

    /// <summary>
    /// 文章导出对象（Excel）
    /// </summary>
    public class ArticleExportDto
    {
        public long Cid { get; set; }

        [ExcelColumn(Name = "标题", Width = 20)]
        public string Title { get; set; }

        [ExcelColumn(Name = "内容", Width = 50)]
        public string Content { get; set; }

        [ExcelColumn(Name = "作者")]
        public string AuthorName { get; set; }
        public string Status { get; set; }
        public int CategoryId { get; set; }


        [ExcelColumn(Name = "目录名")]
        public string CategoryName { get; set; }
        public string Tags { get; set; }


        [ExcelColumn(Name = "是否公开")]
        public int IsPublic { get; set; }

        [ExcelColumn(Name = "是否置顶")]
        public int IsTop { get; set; }

        [ExcelColumn(Name = "文章类型")]
        public ArticleTypeEnum ArticleType { get; set; }
        public AuditStatusEnum AuditStatus { get; set; }

        [ExcelColumn(Name = "创建时间")]
        public DateTime? CreateTime { get; set; }
    }

    public class ArticleUser
    {
        public string Avatar { get; set; } = string.Empty;
        public string NickName { get; set; }
        public int Sex { get; set; }
    }

    /// <summary>
    /// 我的创作统计（前端"我的"页头部数据）
    /// 统计当前用户在 article 表中的全部内容（含文章与动态），一次聚合查询完成。
    /// </summary>
    public class MyArticleStatsDto
    {
        /// <summary>内容总数</summary>
        public int Total { get; set; }
        /// <summary>已发布（status=1）</summary>
        public int Published { get; set; }
        /// <summary>草稿（status=2）</summary>
        public int Draft { get; set; }
        /// <summary>已下线（status=0）</summary>
        public int Offline { get; set; }
        /// <summary>不公开（isPublic=0）</summary>
        public int Private { get; set; }
        /// <summary>待审核</summary>
        public int Pending { get; set; }
        /// <summary>审核驳回</summary>
        public int Rejected { get; set; }
        /// <summary>总浏览量</summary>
        public int Hits { get; set; }
        /// <summary>总点赞数</summary>
        public int PraiseNum { get; set; }
        /// <summary>总评论数</summary>
        public int CommentNum { get; set; }
    }

    /// <summary>
    /// 我的动态统计（前端"动态"页头部）
    /// </summary>
    public class MyMomentStatsDto
    {
        /// <summary>动态条数</summary>
        public int MonentNum { get; set; }
        /// <summary>动态累计收到的评论数</summary>
        public int CommentNum { get; set; }
    }

    /// <summary>
    /// 单篇内容统计（只读，不会自增浏览量）
    /// </summary>
    public class ArticleStatsDto
    {
        public long Cid { get; set; }
        public string Title { get; set; }
        /// <summary>浏览量</summary>
        public int Hits { get; set; }
        /// <summary>点赞数</summary>
        public int PraiseNum { get; set; }
        /// <summary>评论数</summary>
        public int CommentNum { get; set; }
        /// <summary>是否公开 1公开 0不公开</summary>
        public int IsPublic { get; set; }
        /// <summary>内容状态 0下线 1发布 2草稿</summary>
        public string Status { get; set; }
        /// <summary>审核状态</summary>
        public AuditStatusEnum AuditStatus { get; set; }
        public DateTime? CreateTime { get; set; }
        public DateTime? UpdateTime { get; set; }
    }

    /// <summary>
    /// 站点内容统计（前台展示用，只统计已发布 + 公开 + 审核通过的文章）
    /// </summary>
    public class SiteArticleStatsDto
    {
        /// <summary>文章总数</summary>
        public int ArticleCount { get; set; }
        /// <summary>今日新增</summary>
        public int TodayCount { get; set; }
        /// <summary>总浏览量</summary>
        public int Hits { get; set; }
        /// <summary>总点赞数</summary>
        public int PraiseNum { get; set; }
        /// <summary>总评论数</summary>
        public int CommentNum { get; set; }
    }
}
