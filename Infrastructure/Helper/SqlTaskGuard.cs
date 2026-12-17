using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;

namespace ZR.Infrastructure.Helper
{
    /// <summary>
    /// SQL(T-SQL) 执行安全护栏，供定时任务等「运行时执行外部配置 SQL」的场景复用。
    /// 允许单条写操作(INSERT/UPDATE/DELETE/MERGE)，但必须禁止：
    /// 多语句(;)、批处理(GO)、DDL/危险操作(drop/alter/create/truncate/grant...)、系统存储过程(xp_/sp_)、
    /// SELECT ... INTO（等价 CREATE TABLE）、以及无 WHERE 的全表 UPDATE/DELETE。
    /// 校验前先去除字符串字面量与注释，再做关键字/条件边界检测，避免误伤正常列名/表名。
    /// 多语句不能只靠 ';' 判断（T-SQL 允许换行分隔语句），因此额外做一次顶层单词扫描：
    /// 识别主语句类型，并拒绝顶层出现的「第二个语句关键字」。
    /// </summary>
    public static class SqlTaskGuard
    {
        // 危险关键字（小写，整词匹配）。命中任一即拒绝。
        private static readonly string[] ForbiddenKeywords =
        {
            "drop", "alter", "create", "truncate", "rename", "grant", "revoke",
            "exec", "execute", "attach", "backup", "restore",
            "declare", "waitfor", "shutdown"
        };

        // 危险前缀（系统存储过程）。前缀后必然紧跟字母，不能用整词匹配，否则永远命中不到。
        private static readonly string[] ForbiddenPrefixes =
        {
            "xp_", "sp_"
        };

        // 允许作为语句起点的关键字（与类注释的契约一致：单条 SELECT/INSERT/UPDATE/DELETE/MERGE）。
        private static readonly string[] StatementKeywords = { "select", "insert", "update", "delete", "merge" };

        // 集合运算连接词：其后的 SELECT 属于同一条查询，不是新语句。
        private static readonly string[] SetOperatorKeywords = { "union", "all", "except", "intersect" };

        /// <summary>
        /// 校验 SQL 是否可安全执行（允许 SELECT/INSERT/UPDATE/DELETE/MERGE 单条语句）。
        /// </summary>
        /// <param name="sql">待校验 SQL</param>
        /// <param name="reason">不通过时的原因</param>
        public static bool IsSafe(string sql, out string reason)
        {
            reason = null;
            if (string.IsNullOrWhiteSpace(sql))
            {
                reason = "SQL 为空";
                return false;
            }

            // 1. 先剥离字符串字面量，再剥离注释，得到「可执行骨架」；
            //    T-SQL 中注释等价于空白，剥离后既能避免 `'a;drop'` 之类误伤，也能防止通过注释藏匿/切断关键字。
            var skeleton = StripComments(StripLiterals(sql));
            var normalized = Regex.Replace(skeleton, @"\s+", " ").Trim();

            // 2. 禁止 GO 批处理分隔（独立词，大小写不敏感）
            if (Regex.IsMatch(normalized, @"\bgo\b", RegexOptions.IgnoreCase))
            {
                reason = "不允许 GO 批处理分隔符";
                return false;
            }

            // 3. 禁止多语句（分号分隔）
            if (normalized.Contains(';'))
            {
                reason = "不允许多条语句(;分隔)";
                return false;
            }

            // 4. 禁止危险整词关键字
            foreach (var kw in ForbiddenKeywords)
            {
                if (Regex.IsMatch(normalized, $@"\b{Regex.Escape(kw)}\b", RegexOptions.IgnoreCase))
                {
                    reason = $"包含禁止的关键字: {kw}";
                    return false;
                }
            }

            // 5. 禁止系统存储过程前缀（仅需前边界，如 xp_cmdshell / sp_executesql）
            foreach (var prefix in ForbiddenPrefixes)
            {
                if (Regex.IsMatch(normalized, $@"\b{Regex.Escape(prefix)}", RegexOptions.IgnoreCase))
                {
                    reason = $"包含禁止的系统存储过程前缀: {prefix}";
                    return false;
                }
            }

            // 6. 单语句结构：识别主语句类型，拦截「不用分号也能拼接」的多语句，以及 SELECT ... INTO
            if (!TryAnalyzeSingleStatement(normalized, out var statementType, out var structureReason))
            {
                reason = structureReason;
                return false;
            }

            // 7. 禁止无 WHERE 的全表 UPDATE/DELETE（顶层语句判定，子查询中的 WHERE 不算数）
            if ((statementType == "update" || statementType == "delete") && !HasTopLevelKeyword(normalized, "where"))
            {
                reason = $"{statementType.ToUpperInvariant()} 未包含顶层 WHERE 条件，禁止全表写操作";
                return false;
            }

            return true;
        }

        /// <summary>
        /// 去掉字符串字面量（含 '' 转义）、方括号标识符（含 ]] 转义）与双引号标识符，保留其余结构。
        /// 标识符一并剥离，避免 [select]、"update" 这类列名被当成语句关键字。
        /// </summary>
        private static string StripLiterals(string sql)
        {
            var result = Regex.Replace(sql, "'(?:[^']|'')*'", "''");
            result = Regex.Replace(result, @"\[(?:[^\]]|\]\])*\]", "[]");
            return Regex.Replace(result, @"""(?:[^""]|"""")*""", "\"\"");
        }

        /// <summary>
        /// 去掉块注释(支持近似嵌套)与行注释，替换为空白以保持词元间距。
        /// </summary>
        private static string StripComments(string sql)
        {
            var blockComment = new Regex(@"/\*.*?\*/", RegexOptions.Singleline);
            var previous = sql;
            // 迭代处理（近似）嵌套块注释，直到不再变化
            while (blockComment.IsMatch(previous))
            {
                previous = blockComment.Replace(previous, " ");
            }

            // 行注释：-- 到行尾
            return Regex.Replace(previous, @"--[^\r\n]*", " ");
        }

        /// <summary>
        /// 单语句结构分析：识别主语句类型，并拦截「不用分号拼接」的多语句、SELECT ... INTO（等价 DDL）。
        /// </summary>
        /// <remarks>
        /// T-SQL 里换行就是语句分隔符，只查 ';' 会让 "DELETE ... \n SELECT ... INTO ..." 整批放行。
        /// 这里改用顶层（括号深度 0）单词扫描：允许一个主语句关键字，后续只放行
        /// UNION/EXCEPT/INTERSECT 连接的 SELECT、INSERT 的来源 SELECT、MERGE 里 THEN 后的动作关键字，
        /// 其余语句关键字一律视为第二条语句。
        /// 带 WITH 前缀的 CTE 语句，CTE 体在括号内不参与顶层扫描，主语句为顶层第一个语句关键字。
        /// </remarks>
        private static bool TryAnalyzeSingleStatement(string sql, out string statementType, out string reason)
        {
            statementType = null;
            reason = null;

            var tokens = TokenizeTopLevel(sql);
            var startIndex = tokens.Count > 0 && tokens[0] == "with" ? 1 : 0;

            var mainIndex = -1;
            for (var i = startIndex; i < tokens.Count; i++)
            {
                if (IsStatementKeyword(tokens[i]))
                {
                    mainIndex = i;
                    break;
                }
            }

            if (mainIndex < 0)
            {
                reason = "无法识别为单条语句（仅支持 SELECT/INSERT/UPDATE/DELETE/MERGE，可带 WITH 前缀）";
                return false;
            }

            // 无 WITH 前缀时，主语句必须是第一个词，形如 "IF ... DELETE ..." 的批量控制语句在此被拦下；
            // 带 WITH 前缀时，语句关键字之前的词是 CTE 名称 / AS，属正常结构，放行。
            if (startIndex == 0 && mainIndex != 0)
            {
                reason = $"语句开头出现非预期关键字: {tokens[0]}，只允许单条 SELECT/INSERT/UPDATE/DELETE/MERGE";
                return false;
            }

            statementType = tokens[mainIndex];
            var intoCount = 0;
            var sourceSelectCount = 0;
            var sawOutput = false;

            for (var i = mainIndex; i < tokens.Count; i++)
            {
                var token = tokens[i];

                // OUTPUT deleted.* INTO @表变量 是合法写法，不计入「起句 INTO」
                if (token == "output")
                {
                    sawOutput = true;
                    continue;
                }
                if (token == "into")
                {
                    if (!sawOutput)
                    {
                        intoCount++;
                    }
                    continue;
                }

                if (i == mainIndex || !IsStatementKeyword(token))
                {
                    continue;
                }

                if (statementType == "select")
                {
                    // 只放行 UNION [ALL] / EXCEPT / INTERSECT 之后的 SELECT
                    if (token == "select" && IsSetOperatorContinuation(tokens, i))
                    {
                        continue;
                    }

                    reason = $"怀疑存在多条语句（顶层出现第二个语句关键字 {token.ToUpperInvariant()}）；只允许单条 SELECT/INSERT/UPDATE/DELETE/MERGE";
                    return false;
                }

                if (statementType == "insert")
                {
                    // INSERT INTO t SELECT ...：来源 SELECT 只允许一次，其余须由集合运算连接
                    if (token == "select")
                    {
                        if (IsSetOperatorContinuation(tokens, i))
                        {
                            continue;
                        }
                        if (sourceSelectCount == 0)
                        {
                            sourceSelectCount++;
                            continue;
                        }
                    }

                    reason = $"怀疑存在多条语句（顶层出现第二个语句关键字 {token.ToUpperInvariant()}）；只允许单条 SELECT/INSERT/UPDATE/DELETE/MERGE";
                    return false;
                }

                if (statementType == "merge")
                {
                    // MERGE 的 WHEN MATCHED THEN UPDATE / WHEN NOT MATCHED THEN INSERT|DELETE 属同一条语句
                    if ((token == "update" || token == "insert" || token == "delete") && IsThenContinuation(tokens, i))
                    {
                        continue;
                    }

                    reason = $"怀疑存在多条语句（顶层出现第二个语句关键字 {token.ToUpperInvariant()}）；只允许单条 SELECT/INSERT/UPDATE/DELETE/MERGE";
                    return false;
                }

                // UPDATE / DELETE：顶层不可能再出现语句关键字，出现即视为拼接
                reason = $"怀疑存在多条语句（顶层出现第二个语句关键字 {token.ToUpperInvariant()}）；只允许单条 SELECT/INSERT/UPDATE/DELETE/MERGE";
                return false;
            }

            // SELECT ... INTO 会建新表，效果等同 CREATE TABLE
            if (statementType == "select" && intoCount > 0)
            {
                reason = "SELECT ... INTO 会创建新表（等价 DDL），禁止使用";
                return false;
            }

            // UPDATE / DELETE 不能用 INTO 起句，出现即说明语句被拼接
            if ((statementType == "update" || statementType == "delete") && intoCount > 0)
            {
                reason = $"{statementType.ToUpperInvariant()} 语句不允许使用 INTO";
                return false;
            }

            // INSERT INTO / MERGE INTO 各一次

            if (intoCount > 1)
            {
                reason = $"INTO 出现次数异常({intoCount})，只允许一条语句";
                return false;
            }

            return true;
        }

        /// <summary>
        /// 提取括号深度为 0 的单词（转小写），用于判断语句边界；子查询/函数参数里的词不参与。
        /// </summary>
        private static List<string> TokenizeTopLevel(string sql)
        {
            var tokens = new List<string>();
            var depth = 0;

            for (var i = 0; i < sql.Length; i++)
            {
                var c = sql[i];
                if (c == '(')
                {
                    depth++;
                    continue;
                }
                if (c == ')')
                {
                    if (depth > 0) depth--;
                    continue;
                }
                if (depth != 0 || !IsWordChar(c))
                {
                    continue;
                }

                var start = i;
                while (i + 1 < sql.Length && IsWordChar(sql[i + 1])) i++;

                // 变量、临时对象、限定名里的词不是语句关键字：@update、#delete、dbo.update
                var previous = start > 0 ? sql[start - 1] : '\0';
                if (previous == '@' || previous == '#' || previous == '$' || previous == '.')
                {
                    continue;
                }

                tokens.Add(sql.Substring(start, i - start + 1).ToLowerInvariant());
            }

            return tokens;
        }

        private static bool IsStatementKeyword(string token) => Array.IndexOf(StatementKeywords, token) >= 0;

        /// <summary>
        /// 该关键字前一个顶层词是否为集合运算连接词（UNION/ALL/EXCEPT/INTERSECT）。
        /// </summary>
        private static bool IsSetOperatorContinuation(List<string> tokens, int index)
        {
            return index > 0 && Array.IndexOf(SetOperatorKeywords, tokens[index - 1]) >= 0;
        }

        /// <summary>
        /// 该关键字前一个顶层词是否为 THEN（MERGE 的动作子句）。
        /// </summary>
        private static bool IsThenContinuation(List<string> tokens, int index)
        {
            return index > 0 && tokens[index - 1] == "then";
        }

        /// <summary>
        /// 在括号深度为 0（顶层）处查找关键字，避免把子查询里的 WHERE 当作保护条件。
        /// </summary>
        private static bool HasTopLevelKeyword(string sql, string keyword)
        {
            var depth = 0;
            for (var i = 0; i < sql.Length; i++)
            {
                var c = sql[i];
                if (c == '(')
                {
                    depth++;
                    continue;
                }
                if (c == ')')
                {
                    if (depth > 0) depth--;
                    continue;
                }
                if (depth != 0 || !char.IsLetter(c))
                {
                    continue;
                }

                // 词起始边界
                if (i > 0 && IsWordChar(sql[i - 1]))
                {
                    continue;
                }

                var end = i + keyword.Length;
                if (end > sql.Length)
                {
                    continue;
                }
                if (string.Compare(sql, i, keyword, 0, keyword.Length, StringComparison.OrdinalIgnoreCase) != 0)
                {
                    continue;
                }

                // 词结束边界
                if (end < sql.Length && IsWordChar(sql[end]))
                {
                    continue;
                }

                return true;
            }

            return false;
        }

        private static bool IsWordChar(char c) => char.IsLetterOrDigit(c) || c == '_';
    }
}
