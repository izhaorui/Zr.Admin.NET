using Infrastructure;

namespace ZR.ServiceCore.Security
{
    /// <summary>
    /// 校验登录凭据或票据的租户与请求绑定的租户库一致。
    /// </summary>
    public static class TenantAuthenticationGuard
    {
        private static readonly NLog.Logger logger = NLog.LogManager.GetCurrentClassLogger();

        public static void EnsureMatchingTenant(string tenantId)
        {
            if (!App.IsTenantEnabled())
            {
                return;
            }

            var requestTenantId = App.GetCurrentTenantId();
            if (string.IsNullOrWhiteSpace(tenantId) || string.IsNullOrWhiteSpace(requestTenantId)
                || !string.Equals(tenantId, requestTenantId, StringComparison.OrdinalIgnoreCase))
            {
                logger.Warn($"认证租户不匹配，请求已拒绝：RequestTenant={requestTenantId}, CredentialTenant={tenantId}");
                throw new CustomException("租户信息不匹配，请返回登录页重新操作");
            }
        }
    }
}
