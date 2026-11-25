using System.Collections.Generic;
using SqlSugar;
using ZR.CodeGenerator.Model;
using ZR.Model;

namespace ZR.CodeGenerator.Service
{
    public interface ICodeGeneraterService
    {
        /// <summary>
        /// 获取所有数据库名
        /// </summary>
        List<string> GetAllDataBases();

        /// <summary>
        /// 获取所有表
        /// </summary>
        List<DbTableInfo> GetAllTables(string dbName, string tableName, PagerInfo pager);

        /// <summary>
        /// 获取单表数据
        /// </summary>
        DbTableInfo GetTableInfo(string dbName, string tableName);

        /// <summary>
        /// 获取列信息
        /// </summary>
        List<DbColumnInfo> GetColumnInfo(string dbName, string tableName);

        /// <summary>
        /// 获取Oracle所有序列
        /// </summary>
        List<OracleSeq> GetAllOracleSeqs();
    }
}