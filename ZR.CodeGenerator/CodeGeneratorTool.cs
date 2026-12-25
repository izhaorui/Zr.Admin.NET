using Infrastructure;
using Infrastructure.Extensions;
using Infrastructure.Helper;
using Infrastructure.Model;
using JinianNet.JNTemplate;
using SqlSugar;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using ZR.CodeGenerator.Model;
using ZR.Model.System.Generate;

namespace ZR.CodeGenerator
{
    /// <summary>
    /// 代码生成器
    /// </remarks>
    /// </summary>
    public class CodeGeneratorTool
    {
        private static readonly string CodeTemplateDir = "CodeGenTemplate";
        private static readonly Regex GenIdentifierRegex = new(@"^[A-Za-z][A-Za-z0-9_]*$", RegexOptions.Compiled);
        private static readonly Regex GenNamespaceRegex = new(@"^[A-Za-z][A-Za-z0-9_]*(\.[A-Za-z][A-Za-z0-9_]*)*\.?$", RegexOptions.Compiled);

        /// <summary>
        /// 代码生成器入口方法
        /// </summary>
        /// <param name="dto"></param>
        public static void Generate(GenerateDto dto)
        {
            dto.GenCodes = new List<GenCode>();
            ValidatePathFields(dto.GenTable);
            var genOptions = AppSettings.Get<CodeGen>("codeGen");
            dto.VueParentPath = "Frontend";
            if (!genOptions.VuePath.IsEmpty())
            {
                dto.VueParentPath = genOptions.VuePath;
            }
            dto.AppVuePath = "ZRAdminn-app";
            if (genOptions.UniappPath.IsNotEmpty())
            {
                dto.AppVuePath = genOptions.UniappPath;
            }

            // sys_config 可视化配置覆盖 showApp / uniappVersion，其余仍取 codeGen.json
            bool showApp = dto.GenConfig != null ? dto.GenConfig.ShowApp : genOptions.ShowApp;
            int uniappVersion = dto.GenConfig != null ? dto.GenConfig.UniappVersion : genOptions.UniappVersion;

            dto.GenOptions = GenerateOption(dto.GenTable);
            if (dto.GenTable.SubTables == null)
            {
                dto.GenTable.SubTables = new List<GenTable>();
            }
            if (dto.GenTable.SubTable != null && !dto.GenTable.SubTables.Any(f => f.TableName == dto.GenTable.SubTable.TableName))
            {
                dto.GenTable.SubTables.Insert(0, dto.GenTable.SubTable);
            }
            if (dto.GenTable.SubTables.Count > 0)
            {
                dto.SubTableOptions = GenerateOption(dto.GenTable.SubTables[0]);
            }
            if (dto.GenTable.SubTableName.IsNotEmpty() && dto.GenTable.SubTable == null)
            {
                throw new CustomException($"{dto.GenTable.SubTableName}子表不存在");
            }

            ReplaceDto replaceDto = BuildReplaceDto(dto.GenTable);
            InitJntTemplate(dto, replaceDto);

            GenerateModels(replaceDto, dto);
            GenerateService(replaceDto, dto);
            GenerateControllers(replaceDto, dto);
            if (dto.GenTable.Options.FrontTpl == 2)
            {
                GenerateVue3Views(replaceDto, dto);
            }
            else if (dto.GenTable.Options.FrontTpl == 1)
            {
                GenerateVueViews(replaceDto, dto);
            }
            else
            {
                GenerateAntDesignViews(replaceDto, dto);
            }
            if (dto.GenTable.Options.GenerateRepo == 1)
            {
                GenerateRepository(replaceDto, dto);
            }
            GenerateVueJs(dto);
            GenerateSql(dto);
            if (showApp)
            {
                GenerateAppVueViews(replaceDto, dto, uniappVersion);
                GenerateAppVueFormViews(replaceDto, dto, uniappVersion);
                GenerateAppJs(dto);
            }
            dto.ReplaceDto = replaceDto;
        }

        /// <summary>
        /// 推导各层命名空间（代码生成与 AI 契约导出共用）
        /// </summary>
        public static CodeGenerateOption GenerateOption(GenTable genTable)
        {
            CodeGenerateOption _option = new()
            {
                BaseNamespace = genTable.BaseNameSpace,
                SubNamespace = genTable.ModuleName.FirstUpperCase()
            };
            _option.DtosNamespace = _option.BaseNamespace + "Model";
            _option.ModelsNamespace = _option.BaseNamespace + "Model";
            _option.RepositoriesNamespace = _option.BaseNamespace + "Repository";
            //_option.IRepositoriesNamespace = _option.BaseNamespace + "Repository";
            _option.IServicsNamespace = _option.BaseNamespace + "Service";
            _option.ServicesNamespace = _option.BaseNamespace + "Service";
            _option.ApiControllerNamespace = _option.BaseNamespace + "Admin.WebApi";
            return _option;
        }

        /// <summary>
        /// 构建模板替换实体（主表/子表通用）
        /// </summary>
        /// <param name="genTable">生成表</param>
        /// <returns></returns>
        public static ReplaceDto BuildReplaceDto(GenTable genTable)
        {
            var options = genTable.Options ?? new CodeOptions();
            ReplaceDto replaceDto = new()
            {
                ModelTypeName = genTable.ClassName,//表名对应C# 实体类名
                PermissionPrefix = options.PermissionPrefix,
                Author = genTable.FunctionAuthor,
                ShowBtnAdd = options.CheckedBtn.Any(f => f == 1),
                ShowBtnEdit = options.CheckedBtn.Any(f => f == 2),
                ShowBtnDelete = options.CheckedBtn.Any(f => f == 3),
                ShowBtnExport = options.CheckedBtn.Any(f => f == 4),
                ShowBtnView = options.CheckedBtn.Any(f => f == 5),
                ShowBtnTruncate = options.CheckedBtn.Any(f => f == 6),
                ShowBtnMultiDel = options.CheckedBtn.Any(f => f == 7),
                ShowBtnImport = options.CheckedBtn.Any(f => f == 8),
                ViewFileName = genTable.BusinessName.FirstUpperCase(),
                OperBtnStyle = options.OperBtnStyle,
                UseSnowflakeId = options.UseSnowflakeId,
                EnableLog = options.EnableLog,
                EnableColumns = options.EnableColumns
            };
            var columns = genTable.Columns ?? new List<GenTableColumn>();

            replaceDto.PKName = columns.Find(f => f.IsPk || f.IsIncrement)?.CsharpField ?? "Id";
            replaceDto.PKType = columns.Find(f => f.IsPk || f.IsIncrement)?.CsharpType ?? "int";

            replaceDto.UploadFile = columns.Any(f => f.HtmlType.Equals(GenConstants.HTML_IMAGE_UPLOAD) || f.HtmlType.Equals(GenConstants.HTML_FILE_UPLOAD)) ? 1 : 0;
            replaceDto.SelectMulti = columns.Any(f => f.HtmlType.Equals(GenConstants.HTML_SELECT_MULTI)) ? 1 : 0;
            replaceDto.ShowEditor = columns.Any(f => f.HtmlType.Equals(GenConstants.HTML_EDITOR)) ? 1 : 0;
            replaceDto.FistLowerPk = replaceDto.PKName.FirstLowerCase();
            var softDeleteColumn = GetSoftDeleteColumn(columns);
            if (softDeleteColumn != null)
            {
                replaceDto.EnableSoftDelete = true;
                replaceDto.SoftDeleteField = softDeleteColumn.CsharpField;
                replaceDto.SoftDeleteFieldType = softDeleteColumn.CsharpType;
                replaceDto.SoftDeleteNormalValue = GetSoftDeleteFlagValue(softDeleteColumn, false);
                replaceDto.SoftDeleteDeletedValue = GetSoftDeleteFlagValue(softDeleteColumn, true);
            }
            return replaceDto;
        }

        #region 读取模板

        /// <summary>
        /// 生成实体类Model（含子表实体/Dto连带生成，避免主表Nav引用悬空导致编译不过）
        /// </summary>
        /// <param name="generateDto"></param>
        /// <param name="replaceDto">替换实体</param>
        private static void GenerateModels(ReplaceDto replaceDto, GenerateDto generateDto)
        {
            var path = Path.Combine(CodeTemplateDir, "csharp");
            var tpl = JnHelper.ReadTemplate(path, "TplModel.txt");
            var tplDto = JnHelper.ReadTemplate(path, "TplDto.txt");

            string fullPath = Path.Combine(generateDto.GenOptions.ModelsNamespace, generateDto.GenOptions.SubNamespace, replaceDto.ModelTypeName + ".cs");
            string fullPathDto = Path.Combine(generateDto.GenOptions.ModelsNamespace, generateDto.GenOptions.SubNamespace, "Dto", replaceDto.ModelTypeName + "Dto.cs");

            generateDto.GenCodes.Add(new GenCode(1, "Model.cs", fullPath, tpl.Render()));
            generateDto.GenCodes.Add(new GenCode(2, "Dto.cs", fullPathDto, tplDto.Render()));

            // 连带生成子表实体/Dto（子表实体不生成时，主表Nav属性引用会编译不过）
            var subTables = generateDto.GenTable.SubTables ?? new List<GenTable>();
            foreach (var subTable in subTables)
            {
                if (subTable == null || subTable.Columns == null || subTable.ClassName.IsEmpty()) continue;
                // 防御：子表类名与主表相同（配置错误）时跳过，避免互相覆盖
                if (subTable.ClassName.Equals(replaceDto.ModelTypeName, StringComparison.Ordinal)) continue;
                var subReplaceDto = BuildReplaceDto(subTable);
                var subOptions = GenerateOption(subTable);

                var subTplModel = JnHelper.ReadTemplate(path, "TplModel.txt");
                subTplModel.Set("genTable", subTable);
                subTplModel.Set("replaceDto", subReplaceDto);
                subTplModel.Set("options", subOptions);
                subTplModel.Set("dicts", new List<GenTableColumn>());

                var subTplDto = JnHelper.ReadTemplate(path, "TplDto.txt");
                subTplDto.Set("genTable", subTable);
                subTplDto.Set("replaceDto", subReplaceDto);
                subTplDto.Set("options", subOptions);
                subTplDto.Set("dicts", new List<GenTableColumn>());

                var subModelPath = Path.Combine(subOptions.ModelsNamespace, subOptions.SubNamespace, subReplaceDto.ModelTypeName + ".cs");
                var subDtoPath = Path.Combine(subOptions.ModelsNamespace, subOptions.SubNamespace, "Dto", subReplaceDto.ModelTypeName + "Dto.cs");
                generateDto.GenCodes.Add(new GenCode(1, "Model.cs", subModelPath, subTplModel.Render()));
                generateDto.GenCodes.Add(new GenCode(2, "Dto.cs", subDtoPath, subTplDto.Render()));
            }
        }

        /// <summary>
        /// 生成Repository层代码文件
        /// </summary>
        /// <param name="generateDto"></param>
        /// <param name="replaceDto">替换实体</param>
        private static void GenerateRepository(ReplaceDto replaceDto, GenerateDto generateDto)
        {
            var tpl = JnHelper.ReadTemplate(Path.Combine(CodeTemplateDir, "csharp"), "TplRepository.txt");
            var result = tpl.Render();
            var fullPath = Path.Combine(generateDto.GenOptions.RepositoriesNamespace, generateDto.GenOptions.SubNamespace, $"{replaceDto.ModelTypeName}Repository.cs");

            generateDto.GenCodes.Add(new GenCode(3, "Repository.cs", fullPath, result));
        }

        /// <summary>
        /// 生成Service文件
        /// </summary>
        private static void GenerateService(ReplaceDto replaceDto, GenerateDto generateDto)
        {
            var path = Path.Combine(CodeTemplateDir, "csharp");
            var tpl = JnHelper.ReadTemplate(path, "TplService.txt");
            var tpl2 = JnHelper.ReadTemplate(path, "TplIService.txt");

            var fullPath = Path.Combine(generateDto.GenOptions.ServicesNamespace, generateDto.GenOptions.SubNamespace, $"{replaceDto.ModelTypeName}Service.cs");
            var fullPath2 = Path.Combine(generateDto.GenOptions.IServicsNamespace, generateDto.GenOptions.SubNamespace, $"I{generateDto.GenOptions.SubNamespace}Service", $"I{replaceDto.ModelTypeName}Service.cs");

            generateDto.GenCodes.Add(new GenCode(4, "Service.cs", fullPath, tpl.Render()));
            generateDto.GenCodes.Add(new GenCode(4, "IService.cs", fullPath2, tpl2.Render()));
        }

        /// <summary>
        /// 生成控制器ApiControllers文件
        /// </summary>
        private static void GenerateControllers(ReplaceDto replaceDto, GenerateDto generateDto)
        {
            var tpl = JnHelper.ReadTemplate(Path.Combine(CodeTemplateDir, "csharp"), "TplControllers.txt");
            tpl.Set("QueryCondition", replaceDto.QueryCondition);
            var result = tpl.Render();

            var fullPath = Path.Combine(generateDto.GenOptions.ApiControllerNamespace, "Controllers", generateDto.GenOptions.SubNamespace, $"{replaceDto.ModelTypeName}Controller.cs");
            generateDto.GenCodes.Add(new GenCode(5, "Controller.cs", fullPath, result));
        }

        /// <summary>
        /// 生成Vue页面
        private static void GenerateVueViews(ReplaceDto replaceDto, GenerateDto generateDto)
        {
            string fileName = generateDto.GenTable.TplCategory switch
            {
                "tree" => "TplTreeVue.txt",
                "select" => "TplVueSelect.txt",
                _ => "TplVue.txt",
            };
            var path = Path.Combine(CodeTemplateDir, "vue2");
            fileName = Path.Combine("vue2", fileName);
            replaceDto.VueViewListHtml = JnHelper.ReadTemplate(path, "TableList.txt").Render();
            replaceDto.VueQueryFormHtml = JnHelper.ReadTemplate(path, "QueryForm.txt").Render();
            replaceDto.VueViewFormHtml = JnHelper.ReadTemplate(path, "CurdForm.txt").Render();

            var tpl = JnHelper.ReadTemplate(CodeTemplateDir, fileName);
            var fullPath = Path.Combine(generateDto.VueParentPath, "src", "views", generateDto.GenTable.ModuleName.FirstLowerCase(), $"{replaceDto.ViewFileName}.vue");

            generateDto.GenCodes.Add(new GenCode(6, "index.vue", fullPath, tpl.Render()));
        }

        /// <summary>
        /// vue3
        /// </summary>
        /// <param name="generateDto"></param>
        private static void GenerateVue3Views(ReplaceDto replaceDto, GenerateDto generateDto)
        {
            string fileName = generateDto.GenTable.TplCategory switch
            {
                "tree" => "TreeVue.txt",
                _ => "Vue.txt",
            };
            fileName = Path.Combine("v3", fileName);
            var tpl = JnHelper.ReadTemplate(CodeTemplateDir, fileName);
            tpl.Set("treeCode", generateDto.GenTable?.Options?.TreeCode?.FirstLowerCase());
            tpl.Set("treeName", generateDto.GenTable?.Options?.TreeName?.FirstLowerCase());
            tpl.Set("treeParentCode", generateDto.GenTable?.Options?.TreeParentCode?.FirstLowerCase());
            tpl.Set("options", generateDto.GenTable?.Options);

            var result = tpl.Render();
            var fullPath = Path.Combine(generateDto.VueParentPath, "src", "views", generateDto.GenTable.ModuleName.FirstLowerCase(), $"{replaceDto.ViewFileName}.vue");
            generateDto.GenCodes.Add(new GenCode(16, "index.vue", fullPath, result));
        }

        /// <summary>
        /// AntDesign
        /// </summary>
        /// <param name="generateDto"></param>
        private static void GenerateAntDesignViews(ReplaceDto replaceDto, GenerateDto generateDto)
        {
            string fileName = generateDto.GenTable.TplCategory switch
            {
                "tree" => "TreeVue.txt",
                _ => "Vue2.txt",
            };
            fileName = Path.Combine("antDesign", fileName);
            var tpl = JnHelper.ReadTemplate(CodeTemplateDir, fileName);
            tpl.Set("treeCode", generateDto.GenTable?.Options?.TreeCode?.FirstLowerCase());
            tpl.Set("treeName", generateDto.GenTable?.Options?.TreeName?.FirstLowerCase());
            tpl.Set("treeParentCode", generateDto.GenTable?.Options?.TreeParentCode?.FirstLowerCase());
            tpl.Set("options", generateDto.GenTable?.Options);

            var result = tpl.Render();
            var fullPath = Path.Combine(generateDto.VueParentPath, "src", "views", generateDto.GenTable.ModuleName.FirstLowerCase(), $"{replaceDto.ViewFileName}.vue");
            generateDto.GenCodes.Add(new GenCode(16, "index.vue", fullPath, result));
        }

        /// <summary>
        /// 生成vue页面api
        /// </summary>
        /// <param name="generateDto"></param>
        /// <returns></returns>
        public static void GenerateVueJs(GenerateDto generateDto)
        {
            var tpl = JnHelper.ReadTemplate(CodeTemplateDir, "TplVueApi.txt");
            var result = tpl.Render();

            string fileName;
            if (generateDto.VueVersion == 3)
            {
                fileName = generateDto.GenTable.BusinessName.ToLower() + ".js";//vue3 api引用目前只能小写
            }
            else
            {
                fileName = generateDto.GenTable.BusinessName.FirstLowerCase() + ".js";
            }
            string fullPath = Path.Combine(generateDto.VueParentPath, "src", "api", generateDto.GenTable.ModuleName.FirstLowerCase(), fileName);

            generateDto.GenCodes.Add(new GenCode(7, "api.js", fullPath, result));
        }

        /// <summary>
        /// 生成SQL
        /// </summary>
        /// <param name="generateDto"></param>
        public static void GenerateSql(GenerateDto generateDto)
        {
            string tempName = generateDto.DbType switch
            {
                0 => "MySqlTemplate",
                1 => "SqlTemplate",
                4 => "PgSql",
                _ => "Other",
            };
            var tpl = JnHelper.ReadTemplate(CodeTemplateDir, Path.Combine("sql", $"{tempName}.txt"));
            tpl.Set("parentId", generateDto.GenTable?.Options?.ParentMenuId ?? 0);
            var result = tpl.Render();
            string fullPath = Path.Combine(generateDto.GenCodePath, "sql", generateDto.GenTable.BusinessName + ".sql");

            generateDto.GenCodes.Add(new GenCode(8, "sql菜单", fullPath, result));
        }

        #endregion

        #region app页面

        /// <summary>
        /// 列表页面
        /// </summary>
        /// <param name="generateDto"></param>
        /// <param name="replaceDto"></param>
        /// <param name="uniappVersion"></param>
        private static void GenerateAppVueViews(ReplaceDto replaceDto, GenerateDto generateDto, int uniappVersion)
        {
            var fileName = Path.Combine("app", $"vue{uniappVersion}.txt");
            var tpl = JnHelper.ReadTemplate(CodeTemplateDir, fileName);

            tpl.Set("options", generateDto.GenTable?.Options);

            var result = tpl.Render();
            var fullPath = Path.Combine(generateDto.AppVuePath, "pages", generateDto.GenTable.ModuleName.FirstLowerCase(), $"{replaceDto.ViewFileName.FirstLowerCase()}", "index.vue");
            generateDto.GenCodes.Add(new GenCode(20, "uniapp页面", fullPath, result));
        }

        private static void GenerateAppVueFormViews(ReplaceDto replaceDto, GenerateDto generateDto, int uniappVersion)
        {
            var fileName = Path.Combine("app", uniappVersion == 3 ? "form3.txt" : "form.txt");
            var tpl = JnHelper.ReadTemplate(CodeTemplateDir, fileName);

            tpl.Set("options", generateDto.GenTable?.Options);

            var result = tpl.Render();
            var fullPath = Path.Combine(generateDto.AppVuePath, "pages", generateDto.GenTable.ModuleName.FirstLowerCase(), $"{replaceDto.ViewFileName.FirstLowerCase()}", "edit.vue");
            generateDto.GenCodes.Add(new GenCode(20, "uniapp表单", fullPath, result));
        }
        /// <summary>
        /// 生成vue页面api
        /// </summary>
        /// <param name="generateDto"></param>
        /// <returns></returns>
        public static void GenerateAppJs(GenerateDto generateDto)
        {
            var filePath = Path.Combine("app", "api.txt");
            var tpl = JnHelper.ReadTemplate(CodeTemplateDir, filePath);
            var result = tpl.Render();

            string fileName = generateDto.GenTable.BusinessName.ToLower() + ".js";
            string fullPath = Path.Combine(generateDto.AppVuePath, "api", generateDto.GenTable.ModuleName.FirstLowerCase(), fileName);

            generateDto.GenCodes.Add(new GenCode(21, "uniapp Api", fullPath, result));
        }
        #endregion

        #region 帮助方法

        /// <summary>
        /// 如果有前缀替换将前缀替换成空，替换下划线"_"为空再将首字母大写
        /// 表名转换成C#类名
        /// </summary>
        /// <param name="tableName"></param>
        /// <returns></returns>
        public static string GetClassName(string tableName, bool autoRemovePre, string tablePrefix)
        {
            if (!string.IsNullOrEmpty(tablePrefix) && autoRemovePre)
            {
                string[] prefixList = tablePrefix.Split(",", StringSplitOptions.RemoveEmptyEntries);
                for (int i = 0; i < prefixList.Length; i++)
                {
                    if (!string.IsNullOrEmpty(prefixList[i].ToString()))
                    {
                        tableName = tableName.Replace(prefixList[i], "", StringComparison.OrdinalIgnoreCase);
                    }
                }
            }
            //return tableName.UnderScoreToCamelCase();
            return tableName.ConvertToPascal("_");
        }

        /// <summary>
        /// 首字母转小写,模板使用(勿删)
        /// </summary>
        /// <param name="str"></param>
        /// <returns></returns>
        public static string FirstLowerCase(string str)
        {
            try
            {
                return string.IsNullOrEmpty(str) ? str : str[..1].ToLower() + str[1..];
            }
            catch (Exception ex)
            {
                Console.WriteLine(ex.Message);
                return str;
            }
        }

        /// <summary>
        /// 获取C# 类型
        /// </summary>
        /// <param name="sDatatype"></param>
        /// <param name="csharpType"></param>
        /// <returns></returns>
        public static CSharpDataType GetCSharpDatatype(string sDatatype, CsharpTypeArr csharpType)
        {
            sDatatype = sDatatype.ToLower();
            if (csharpType.Int.Contains(sDatatype))
            {
                return CSharpDataType.@int;
            }
            else if (csharpType.Long.Contains(sDatatype))
            {
                return CSharpDataType.@long;
            }
            else if (csharpType.Float.Contains(sDatatype))
            {
                return CSharpDataType.@float;
            }
            else if (csharpType.Decimal.Contains(sDatatype))
            {
                return CSharpDataType.@decimal;
            }
            else if (csharpType.DateTime.Contains(sDatatype))
            {
                return CSharpDataType.DateTime;
            }
            else if (csharpType.Bool.Contains(sDatatype))
            {
                return CSharpDataType.@bool;
            }
            return CSharpDataType.@string;
        }

        #endregion

        #region 初始化信息

        /// <summary>
        /// 初始化表信息
        /// </summary>
        /// <param name="dto"></param>
        /// <returns></returns>
        public static GenTable InitTable(InitTableDto dto)
        {
            var className = GetClassName(dto.TableName, dto.CodeGen.AutoPre, dto.CodeGen.TablePrefix);

            GenTable genTable = new()
            {
                DbName = dto.DbName,
                BaseNameSpace = "ZR.",//导入默认命名空间前缀
                ModuleName = dto.CodeGen.ModuleName,//导入默认模块名
                ClassName = className,
                BusinessName = className,
                FunctionAuthor = dto.CodeGen.Author,
                TableName = dto.TableName,
                TableComment = dto.Desc,
                FunctionName = dto.Desc,
                Create_by = dto.UserName,
                Options = new CodeOptions()
                {
                    SortType = "asc",
                    CheckedBtn = new int[] { 1, 2, 3 },
                    PermissionPrefix = className.ToLower(),
                    FrontTpl = dto.FrontTpl
                }
            };

            return genTable;
        }

        /// <summary>
        /// 初始化列属性字段数据
        /// </summary>
        /// <param name="genTable"></param>
        /// <param name="dbColumnInfos"></param>
        /// <param name="seqs"></param>
        /// <param name="codeGen"></param>
        public static List<GenTableColumn> InitGenTableColumn(GenTable genTable, List<DbColumnInfo> dbColumnInfos, List<OracleSeq> seqs = null, CodeGen codeGen = null)
        {
            OptionsSetting optionsSetting = new();

            var dbConfig = AppSettings.Get<DbConfigs>(nameof(GenConstants.CodeGenDbConfig));

            optionsSetting.CodeGenDbConfig = dbConfig ?? throw new CustomException("代码生成节点数据配置异常"); ;
            optionsSetting.CodeGen = codeGen ?? throw new CustomException("代码生成节点配置异常");

            List<GenTableColumn> genTableColumns = new();
            foreach (var column in dbColumnInfos)
            {
                genTableColumns.Add(InitColumnField(genTable, column, seqs, optionsSetting));
            }
            return genTableColumns;
        }

        /// <summary>
        /// 初始化表字段数据
        /// </summary>
        /// <param name="genTable"></param>
        /// <param name="column"></param>
        /// <param name="optionsSetting"></param>
        /// <param name="seqs">oracle 序列</param>
        /// <returns></returns>
        private static GenTableColumn InitColumnField(GenTable genTable, DbColumnInfo column, List<OracleSeq> seqs, OptionsSetting optionsSetting)
        {
            var dataType = column.DataType;
            if (optionsSetting.CodeGenDbConfig.DbType == 3)
            {
                dataType = column.OracleDataType;
                var seqName = $"SEQ_{genTable.TableName}_{column.DbColumnName}";
                var isIdentity = seqs.Any(f => seqName.Equals(f.SEQUENCE_NAME, StringComparison.CurrentCultureIgnoreCase));
                column.IsIdentity = isIdentity;
            }
            GenTableColumn genTableColumn = new()
            {
                ColumnName = column.DbColumnName.FirstLowerCase(),
                ColumnComment = column.ColumnDescription,
                IsPk = column.IsPrimarykey,
                ColumnType = dataType,
                TableId = genTable.TableId,
                TableName = genTable.TableName,
                CsharpType = GetCSharpDatatype(dataType, optionsSetting.CodeGen.CsharpTypeArr).ToString(),
                CsharpField = column.DbColumnName.ConvertToPascal("_"),
                IsRequired = !column.IsNullable,
                IsIncrement = column.IsIdentity,
                Create_by = genTable.Create_by,
                Create_time = DateTime.Now,
                IsInsert = !column.IsIdentity || GenConstants.inputDtoNoField.Any(f => f.Contains(column.DbColumnName, StringComparison.OrdinalIgnoreCase)),//非自增字段都需要插入
                IsEdit = true,
                IsQuery = false,
                IsExport = true,
                HtmlType = GenConstants.HTML_INPUT,
            };

            if (GenConstants.imageFiled.Any(f => column.DbColumnName.ToLower().Contains(f.ToLower())))
            {
                genTableColumn.HtmlType = GenConstants.HTML_IMAGE_UPLOAD;
            }
            else if (GenConstants.COLUMNTYPE_TIME.Any(f => genTableColumn.CsharpType.ToLower().Contains(f.ToLower())))
            {
                genTableColumn.HtmlType = GenConstants.HTML_DATETIME;
            }
            else if (GenConstants.radioFiled.Any(f => column.DbColumnName.EndsWith(f, StringComparison.OrdinalIgnoreCase)) ||
                GenConstants.radioFiled.Any(f => column.DbColumnName.StartsWith(f, StringComparison.OrdinalIgnoreCase)))
            {
                genTableColumn.HtmlType = GenConstants.HTML_RADIO;
            }
            else if (GenConstants.selectFiled.Any(f => column.DbColumnName == f) ||
                GenConstants.selectFiled.Any(f => column.DbColumnName.EndsWith(f, StringComparison.OrdinalIgnoreCase)))
            {
                genTableColumn.HtmlType = GenConstants.HTML_SELECT;
            }
            else if (column.Length > 500)
            {
                genTableColumn.HtmlType = GenConstants.HTML_TEXTAREA;
            }
            //编辑字段
            if (column.IsIdentity || column.IsPrimarykey || GenConstants.COLUMNNAME_NOT_EDIT.Any(f => column.DbColumnName.Contains(f)))
            {
                genTableColumn.IsEdit = false;
            }
            //列表字段
            if (!GenConstants.COLUMNNAME_NOT_LIST.Any(f => column.DbColumnName.Contains(f) && !column.IsPrimarykey))
            {
                genTableColumn.IsList = true;
            }
            //时间类型初始化between范围查询
            if (genTableColumn.CsharpType == GenConstants.TYPE_DATE)
            {
                genTableColumn.QueryType = "BETWEEN";
            }

            return genTableColumn;
        }

        #endregion

        /// <summary>
        /// 初始化Jnt模板
        /// </summary>
        /// <param name="dto"></param>
        /// <param name="replaceDto"></param>
        private static void InitJntTemplate(GenerateDto dto, ReplaceDto replaceDto)
        {
#if DEBUG
            Engine.Current.Clean();
#endif
            dto.GenTable.Columns = dto.GenTable.Columns.OrderBy(x => x.Sort).ToList();
            bool showCustomInput = dto.GenTable.Columns.Any(f => f.HtmlType.Equals(GenConstants.HTML_CUSTOM_INPUT, StringComparison.OrdinalIgnoreCase));

            #region 查询所有字典
            var dictHtml = new string[] { GenConstants.HTML_CHECKBOX, GenConstants.HTML_RADIO, GenConstants.HTML_SELECT, GenConstants.HTML_SELECT_MULTI };
            var dicts = new List<GenTableColumn>();
            dicts.AddRange(dto.GenTable.Columns.FindAll(f => dictHtml.Contains(f.HtmlType)));
            if (dto.GenTable.SubTables != null)
            {
                foreach (var subTable in dto.GenTable.SubTables)
                {
                    dicts.AddRange(subTable?.Columns?.FindAll(f => dictHtml.Contains(f.HtmlType)));
                }
            }
            #endregion

            //jnt模板引擎全局变量
            Engine.Configure((options) =>
            {
                options.TagPrefix = "${";
                options.TagSuffix = "}";
                options.TagFlag = '$';
                options.OutMode = OutMode.Auto;
                //options.DisableeLogogram = true;//禁用简写
                options.Data.Set("refs", "$");//特殊标签替换
                options.Data.Set("t", "$");//特殊标签替换
                options.Data.Set("modal", "$");//特殊标签替换
                options.Data.Set("alert", "$");//特殊标签替换
                options.Data.Set("index", "$");//特殊标签替换
                options.Data.Set("confirm", "$");//特殊标签替换
                options.Data.Set("nextTick", "$");
                options.Data.Set("tab", "$");
                options.Data.Set("replaceDto", replaceDto);
                options.Data.Set("options", dto.GenOptions);
                options.Data.Set("subTableOptions", dto.SubTableOptions);
                options.Data.Set("genTable", dto.GenTable);
                options.Data.Set("genSubTable", dto.GenTable?.SubTable);
                options.Data.Set("genSubTables", dto.GenTable?.SubTables ?? new List<GenTable>());
                options.Data.Set("multiSub", dto.GenTable?.SubTables?.Count > 1);
                options.Data.Set("showCustomInput", showCustomInput);
                options.Data.Set("tool", new CodeGeneratorTool());
                options.Data.Set("dicts", dicts.DistinctBy(x => x.DictType));
                options.Data.Set("sub", dto.GenTable?.SubTables?.Count > 0);
                options.EnableCache = true;
                //...其它数据
            });
        }

        #region 模板用
        /// <summary>
        /// 模板用：子表实体命名空间（多子表循环时每个子表可能在不同模块）
        /// </summary>
        public static string SubModelNamespace(GenTable subTable)
        {
            return $"{subTable.BaseNameSpace}Model.{subTable.ModuleName.FirstUpperCase()}";
        }

        /// <summary>
        /// 模板用：检查输入Dto排除字段
        /// </summary>
        /// <param name="str"></param>
        /// <returns></returns>
        public static bool CheckInputDtoNoField(string str)
        {
            return GenConstants.inputDtoNoField.Any(f => f.Contains(str, StringComparison.OrdinalIgnoreCase));
        }
        public static bool CheckTree(GenTable genTable, string csharpField)
        {
            return (genTable.TplCategory.Equals("tree", StringComparison.OrdinalIgnoreCase) && genTable?.Options?.TreeParentCode != null && csharpField.Equals(genTable?.Options?.TreeParentCode));
        }
        public static string QueryExp(string propertyName, string queryType)
        {
            if (queryType.Equals("EQ"))
            {
                return $"it => it.{propertyName} == parm.{propertyName})";
            }
            if (queryType.Equals("GTE"))
            {
                return $"it => it.{propertyName} >= parm.{propertyName})";
            }
            if (queryType.Equals("GT"))
            {
                return $"it => it.{propertyName} > parm.{propertyName})";
            }
            if (queryType.Equals("LT"))
            {
                return $"it => it.{propertyName} < parm.{propertyName})";
            }
            if (queryType.Equals("LTE"))
            {
                return $"it => it.{propertyName} <= parm.{propertyName})";
            }
            if (queryType.Equals("NE"))
            {
                return $"it => it.{propertyName} != parm.{propertyName})";
            }
            if (queryType.Equals("LIKE"))
            {
                return $"it => it.{propertyName}.Contains(parm.{propertyName}))";
            }
            return $"it => it.{propertyName} == parm.{propertyName})";
        }

        public static int GetStringColumnMaxLength(string columnType)
        {
            if (columnType.IsEmpty())
            {
                return 0;
            }

            var normalized = columnType.Trim().ToLowerInvariant();
            if (!GenConstants.COLUMNTYPE_STR.Any(x => normalized.StartsWith(x.ToLowerInvariant())))
            {
                return 0;
            }

            int startIndex = normalized.IndexOf('(');
            int endIndex = normalized.IndexOf(')');
            if (startIndex < 0 || endIndex <= startIndex + 1)
            {
                return 0;
            }

            var lengthText = normalized[(startIndex + 1)..endIndex].Split(',', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault();
            return int.TryParse(lengthText, out int length) ? length : 0;
        }

        public static bool HasStringMaxLength(string columnType)
        {
            return GetStringColumnMaxLength(columnType) > 0;
        }

        #region 验证规则辅助方法（模板用）

        /// <summary>获取有效最大长度（优先 ColumnType 自动提取）</summary>
        public int GetMaxLength(GenTableColumn column)
        {
            return GetStringColumnMaxLength(column?.ColumnType);
        }

        /// <summary>是否有最大长度约束</summary>
        public bool HasMaxLength(GenTableColumn column)
        {
            return GetMaxLength(column) > 0;
        }

        /// <summary>获取最小长度</summary>
        public int GetMinLength(GenTableColumn column)
        {
            return column?.ValidationMinLength ?? 0;
        }

        /// <summary>是否有最小长度约束</summary>
        public bool HasMinLength(GenTableColumn column)
        {
            return column != null && column.ValidationMinLength.HasValue && column.ValidationMinLength.Value > 0;
        }

        /// <summary>是否数值类型</summary>
        public static bool IsNumericType(string csharpType)
        {
            if (string.IsNullOrEmpty(csharpType)) return false;
            string[] numericTypes = { "int", "long", "decimal", "double", "float", "short", "byte" };
            return numericTypes.Any(t => csharpType.Equals(t, StringComparison.OrdinalIgnoreCase));
        }

        /// <summary>是否字符串类型</summary>
        public static bool IsStringType(string csharpType)
        {
            return string.Equals(csharpType, "string", StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>是否有验证类型配置</summary>
        public bool HasValidationType(GenTableColumn column)
        {
            return column != null && !string.IsNullOrEmpty(column.ValidationType);
        }

        /// <summary>检查指定验证类型</summary>
        public bool CheckValidationType(GenTableColumn column, string type)
        {
            return column != null && string.Equals(column.ValidationType, type, StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>是否有最小值配置</summary>
        public bool HasValidationMin(GenTableColumn column)
        {
            return column != null && column.ValidationMin.HasValue;
        }

        /// <summary>是否有最大值配置</summary>
        public bool HasValidationMax(GenTableColumn column)
        {
            return column != null && column.ValidationMax.HasValue;
        }

        /// <summary>数值展示文本（InvariantCulture，避免区域配置把小数点输出成逗号）</summary>
        public string GetNumberText(decimal? value)
        {
            return value.HasValue
                ? value.Value.ToString("0.############################", CultureInfo.InvariantCulture)
                : "";
        }

        /// <summary>
        /// 生成 C# 数值字面量：按字段类型加后缀/转换，
        /// 否则 decimal(18,2) 读出的 100.00 会生成 double 字面量，与 decimal/int 参数不匹配导致生成代码编译失败
        /// </summary>
        public string GetNumberLiteral(GenTableColumn column, decimal? value)
        {
            if (!value.HasValue)
            {
                return "0";
            }

            string type = column?.CsharpType?.ToLowerInvariant();
            string text = GetNumberText(value);
            switch (type)
            {
                case "decimal":
                    return text + "m";
                case "double":
                    return text + "d";
                case "float":
                    return text + "f";
            }

            // 整数类型：截断小数，避免 0.5 这类配置生成非法字面量
            string integerText = ((long)decimal.Truncate(value.Value)).ToString(CultureInfo.InvariantCulture);
            return type switch
            {
                "long" => integerText + "L",
                "short" => "(short)" + integerText,
                "byte" => "(byte)" + integerText,
                _ => integerText
            };
        }

        /// <summary>获取 C# 正则字符串（\z 等价于结尾锚点，避免可匹配尾部换行）</summary>
        public string GetCSharpRegex(GenTableColumn column)
        {
            if (column == null) return "";
            string pattern = column.ValidationType?.ToLowerInvariant() switch
            {
                "phone" => @"^1[3-9]\d{9}\z",
                "idcard" => @"^\d{17}[\dXx]\z",
                "email" => @"^\S+@\S+\.\S+\z",
                "url" => @"^https?://.+",
                "regex" => column.RegexPattern ?? "",
                _ => ""
            };
            // 模板把它放进 @"..." verbatim 字符串，双引号必须双写，否则生成代码语法错误
            return pattern.Replace("\"", "\"\"");
        }

        /// <summary>是否有正则验证</summary>
        public bool HasValidationRegex(GenTableColumn column)
        {
            return !string.IsNullOrEmpty(GetCSharpRegex(column));
        }

        /// <summary>获取前端正则（输出 JS 单引号字符串内容，已转义；带结尾锚点保证整串匹配）</summary>
        public string GetJsRegex(GenTableColumn column)
        {
            if (column == null) return "";
            string pattern = column.ValidationType?.ToLowerInvariant() switch
            {
                "phone" => @"^1[3-9]\d{9}$",
                "idcard" => @"^\d{17}[\dXx]$",
                "email" => @"^[a-zA-Z0-9._%+\-]+@[a-zA-Z0-9.\-]+\.[a-zA-Z]{2,}$",
                "url" => @"^https?://.+$",
                "regex" => column.RegexPattern ?? "",
                _ => ""
            };
            return pattern.Replace("\\", "\\\\").Replace("'", "\\'");
        }

        #endregion

        private static GenTableColumn GetSoftDeleteColumn(List<GenTableColumn> columns)
        {
            if (columns == null || columns.Count == 0)
            {
                return null;
            }

            string[] candidates =
            {
                "DelFlag",
                "IsDelete",
                "IsDeleted",
                "DeleteFlag",
                "Deleted"
            };

            foreach (var name in candidates)
            {
                var found = columns.FirstOrDefault(x => x.CsharpField.Equals(name, StringComparison.OrdinalIgnoreCase));
                if (found != null)
                {
                    return found;
                }
            }

            return null;
        }

        private static string GetSoftDeleteFlagValue(GenTableColumn column, bool deleted)
        {
            if (column == null)
            {
                return deleted ? "1" : "0";
            }

            var field = column.CsharpField ?? string.Empty;
            if (field.Equals("DelFlag", StringComparison.OrdinalIgnoreCase))
            {
                return deleted ? "2" : "0";
            }

            if (column.CsharpType.Equals("bool", StringComparison.OrdinalIgnoreCase))
            {
                return deleted ? "true" : "false";
            }

            return deleted ? "1" : "0";
        }
        #endregion

        /// <summary>
        /// 校验代码生成落盘路径相关字段（模块名、业务名、实体类名、命名空间前缀），
        /// 防止通过表配置注入路径或非法标识符。
        /// </summary>
        public static void ValidatePathFields(GenTable genTable)
        {
            if (genTable == null) return;

            ValidateGenIdentifier(genTable.ModuleName, "模块名");
            ValidateGenIdentifier(genTable.BusinessName, "业务名");
            ValidateGenIdentifier(genTable.ClassName, "实体类名");

            string baseNameSpace = (genTable.BaseNameSpace ?? string.Empty).Trim();
            if (baseNameSpace.Length > 0
                && (baseNameSpace.Length > 100 || !GenNamespaceRegex.IsMatch(baseNameSpace)))
            {
                throw new CustomException("命名空间前缀格式不正确，只能包含字母、数字、下划线和点");
            }

            if (genTable.SubTable != null)
            {
                ValidatePathFields(genTable.SubTable);
            }
            if (genTable.SubTables != null)
            {
                foreach (var subTable in genTable.SubTables)
                {
                    if (subTable != null)
                    {
                        ValidatePathFields(subTable);
                    }
                }
            }
        }

        private static void ValidateGenIdentifier(string value, string label)
        {
            string text = (value ?? string.Empty).Trim();
            if (text.Length == 0)
            {
                throw new CustomException(label + "不能为空");
            }
            if (text.Length > 50 || !GenIdentifierRegex.IsMatch(text))
            {
                throw new CustomException(label + "只能由字母、数字、下划线组成，且以字母开头");
            }
        }
    }
}
