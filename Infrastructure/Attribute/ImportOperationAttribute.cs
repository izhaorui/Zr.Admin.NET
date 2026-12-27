using System;

namespace ZR.Infrastructure.Attribute
{
    /// <summary>
    /// 数据导入接口标记。被标记的接口受 ImportSettings.Enabled 全局开关控制：
    /// 关闭后由 ImportOperationMiddleware 统一返回 403，无需在每个导入接口重复判断。
    /// </summary>
    [AttributeUsage(AttributeTargets.Method | AttributeTargets.Class, Inherited = true, AllowMultiple = false)]
    public class ImportOperationAttribute : System.Attribute
    {
    }
}
