using System.Collections.Generic;
using Infrastructure.Model;
using ZR.Model.System.Generate;

namespace ZR.CodeGenerator.Model
{
    /// <summary>
    /// 生成文件覆盖策略
    /// </summary>
    public enum GenFileOverwriteMode
    {
        /// <summary>已存在则跳过（默认，最安全）</summary>
        Skip = 0,
        /// <summary>直接覆盖</summary>
        Overwrite = 1,
        /// <summary>覆盖前备份为 .bak</summary>
        Backup = 2,
    }

    public class GenerateDto
    {
        /// <summary>
        /// vue版本
        /// </summary>
        public int VueVersion { get; set; }
        public long TableId { get; set; }
        /// <summary>
        /// 是否预览代码
        /// </summary>
        public bool IsPreview { get; set; }
        /// <summary>
        /// 生成代码的数据库类型 0、mysql 1、sqlserver
        /// </summary>
        public int DbType { get; set; }
        /// <summary>
        /// 生成的按钮功能
        /// </summary>
        public int[] CheckedBtn { get; set; } = System.Array.Empty<int>();
        public GenTable GenTable { get; set; }
        /// <summary>
        /// 主表属性
        /// </summary>
        public CodeGenerateOption GenOptions { get; set; }
        /// <summary>
        /// 子表属性
        /// </summary>
        public CodeGenerateOption SubTableOptions { get; set; }
        /// <summary>
        /// 合并后的代码生成配置（sys_config 覆盖 codeGen.json），非 null 时 Generate 优先使用
        /// </summary>
        public CodeGen GenConfig { get; set; }
        #region 存储路径
        /// <summary>
        /// 代码模板预览存储路径存放
        /// </summary>
        public List<GenCode> GenCodes { get; set; } = new List<GenCode>();
        /// <summary>
        /// 代码生成路径
        /// </summary>
        public string GenCodePath { get; set; } = string.Empty;
        /// <summary>
        /// 代码生成压缩包路径
        /// </summary>
        public string ZipPath { get; set; }
        /// <summary>
        /// 代码生成压缩包名称
        /// </summary>
        public string ZipFileName { get; set; }
        /// <summary>
        /// 生成代码方式（0zip压缩包 1自定义路径）
        /// </summary>
        public string GenType { get; set; }
        public string GenPath { get; set; } = "";
        /// <summary>
        /// vue存储路径
        /// </summary>
        public string VueParentPath { get; set; }
        /// <summary>
        /// uniapp存储路径
        /// </summary>
        public string AppVuePath { get; set; } = "ZRAdminn-app";
        /// <summary>
        /// 文件覆盖策略（默认 Skip，避免冲掉开发者手写代码）
        /// </summary>
        public GenFileOverwriteMode OverwriteMode { get; set; } = GenFileOverwriteMode.Skip;
        #endregion
        public ReplaceDto ReplaceDto { get; set; }
    }

    public class GenCode
    {
        public int Type { get; set; }
        public string Title { get; set; }
        public string Path { get; set; }
        public string Content { get; set; }

        public GenCode(int type, string title, string path, string content)
        {
            Type = type;
            Title = title;
            Path = path;
            Content = content;
        }
    }
}
