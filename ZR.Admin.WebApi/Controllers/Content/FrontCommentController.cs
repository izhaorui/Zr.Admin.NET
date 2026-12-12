using Microsoft.AspNetCore.Mvc;
using ZR.Model;
using ZR.Model.Content;
using ZR.Model.Content.Dto;
using ZR.Service.Content.IService;

namespace ZR.Admin.WebApi.Controllers
{
    /// <summary>
    /// 评论
    /// </summary>
    [Route("front/comment")]
    [ApiExplorerSettings(GroupName = "article")]
    [ApiController]
    public class FrontCommentController : BaseController
    {
        private readonly IArticleCommentService messageService;
        /// <summary>
        /// 
        /// </summary>
        /// <param name="messageService"></param>
        public FrontCommentController(IArticleCommentService messageService)
        {
            this.messageService = messageService;
        }

        /// <summary>
        /// 查询评论列表
        /// </summary>
        /// <param name="parm"></param>
        /// <returns></returns>
        [HttpGet("list")]
        [AllowAnonymous]
        public IActionResult QueryList([FromQuery] MessageQueryDto parm)
        {
            // 一楼评论/回复统一 10 条一页；页码非法时归 1，避免 ToPageList 用 0/负数页码拼出错误分页 SQL
            parm.PageSize = 10;
            if (parm.PageNum <= 0) { parm.PageNum = 1; }
            // 评论列表必须挂在具体内容/评论下：不传会退化成"全站评论"，会把私密内容下的评论一起暴露
            if (parm.CommentId <= 0 && parm.TargetId <= 0)
            {
                return ToResponse(ResultCode.PARAM_ERROR, "缺少内容Id");
            }
            parm.CurrentUserId = HttpContextExtension.GetUId(HttpContext);

            PagedInfo<ArticleCommentDto>? response;
            //查询二级评论
            if (parm.CommentId > 0)
            {
                response = messageService.GetReplyComments(parm.CommentId, parm);
            }
            else
            {
                response = messageService.GetMessageList(parm);
            }

            return SUCCESS(response);
        }

        /// <summary>
        /// 评论
        /// </summary>
        /// <returns></returns>
        [HttpPost("add")]
        [ActionPermissionFilter(Permission = "common")]
        public IActionResult Create([FromBody] ArticleCommentDto parm)
        {
            var uid = HttpContextExtension.GetUId(HttpContext);
            if (uid <= 0) { return ToResponse(ResultCode.DENY); }
            if (parm == null || parm.TargetId <= 0) { return ToResponse(ResultCode.PARAM_ERROR); }

            // 只接收前端能决定的内容字段，不用 Adapt 全量映射，
            // 否则客户端可传 PraiseNum/Top/AuditStatus/ReplyNum 等字段直接落库
            var addModel = new ArticleComment()
            {
                TargetId = parm.TargetId,
                ParentId = parm.ParentId,
                ReplyId = parm.ReplyId,
                ReplyUserId = parm.ReplyUserId,
                ClassifyId = parm.ClassifyId,
                Content = parm.Content,
                ChatImg = parm.ChatImg,
                UserId = uid,
                UserIP = HttpContextExtension.GetClientUserIp(HttpContext),
            };
            return SUCCESS(messageService.AddMessage(addModel).Adapt<ArticleCommentDto>());
        }

        /// <summary>
        /// 评论点赞
        /// </summary>
        /// <param name="dto"></param>
        /// <returns></returns>
        [HttpPost("praise")]
        [ActionPermissionFilter(Permission = "common")]
        public IActionResult Praise([FromBody] ArticleCommentDto dto)
        {
            if (dto == null || dto.CommentId <= 0) return ToResponse(ResultCode.PARAM_ERROR);
            var uid = HttpContextExtension.GetUId(HttpContext);
            if (uid <= 0) { return ToResponse(ResultCode.DENY); }

            // 必须带上用户标识，否则无法做到一人一赞（原实现 uid 被注释掉，可无限刷赞）
            return SUCCESS(messageService.PraiseMessage(dto.CommentId, uid));
        }

        /// <summary>
        /// 评论删除
        /// </summary>
        /// <param name="mid"></param>
        /// <returns></returns>
        [HttpDelete("delete/{mid}")]
        [ActionPermissionFilter(Permission = "common")]
        public IActionResult Delete(long mid)
        {
            var uid = HttpContextExtension.GetUId(HttpContext);
            if (uid <= 0) { return ToResponse(ResultCode.DENY); }
            return SUCCESS(messageService.DeleteMessage(mid, uid));
        }

        /// <summary>
        /// 查询我的评论列表
        /// </summary>
        /// <param name="parm"></param>
        /// <returns></returns>
        [HttpGet("mylist")]
        public IActionResult QueryMyCommentList([FromQuery] MessageQueryDto parm)
        {
            var uid = HttpContextExtension.GetUId(HttpContext);
            if (uid <= 0) { return ToResponse(ResultCode.DENY); }

            //必须绑定当前登录用户，禁止前端传入 userId 越权查询他人评论
            parm.UserId = uid;

            PagedInfo<ArticleCommentDto> response = messageService.GetMyMessageList(parm);

            return SUCCESS(response);
        }

        /// <summary>
        /// 评论置顶
        /// </summary>
        /// <returns></returns>
        [HttpPut("top")]
        [ActionPermissionFilter(Permission = "common")]
        public IActionResult Top([FromBody] ArticleCommentDto parm)
        {
            var uid = HttpContextExtension.GetUId(HttpContext);
            if (uid <= 0) { return ToResponse(ResultCode.DENY); }
            if (parm == null || parm.CommentId <= 0) { return ToResponse(ResultCode.PARAM_ERROR); }

            // 归属校验下沉到 Service：按评论自身的 TargetId 判断，
            // 不再调 GetArticle 详情（那会自增浏览量、写浏览日志），也避免用前端 targetId 跨内容置顶
            return SUCCESS(messageService.TopMessage(parm.CommentId, parm.Top, uid));
        }
    }
}
