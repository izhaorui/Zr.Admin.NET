namespace ZR.Workflow.Model
{
    /// <summary>
    /// 常用审批意见（按用户维护）
    /// </summary>
    [SugarTable("wf_common_opinion", "常用审批意见")]
    [SugarIndex("idx_wf_common_opinion_user", nameof(UserId), OrderByType.Asc)]
    public class WfCommonOpinion : SysBase
    {
        /// <summary>主键</summary>
        [SugarColumn(IsPrimaryKey = true, IsIdentity = true)]
        public long OpinionId { get; set; }

        /// <summary>所属用户Id</summary>
        [SugarColumn(ExtendedAttribute = ProteryConstant.NOTNULL)]
        public long UserId { get; set; }

        /// <summary>意见内容</summary>
        [SugarColumn(Length = 500, ExtendedAttribute = ProteryConstant.NOTNULL)]
        public string Content { get; set; }

        /// <summary>排序，越小越靠前</summary>
        [SugarColumn(DefaultValue = "0")]
        public int Sort { get; set; }
    }

    /// <summary>
    /// 常用意见保存入参
    /// </summary>
    public class WfCommonOpinionInput
    {
        public long? OpinionId { get; set; }

        [System.ComponentModel.DataAnnotations.Required(ErrorMessage = "意见内容不能为空")]
        [System.ComponentModel.DataAnnotations.StringLength(500, ErrorMessage = "意见内容不能超过500字")]
        public string Content { get; set; }

        public int Sort { get; set; }
    }
}
