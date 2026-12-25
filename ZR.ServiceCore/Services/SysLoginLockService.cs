using Infrastructure;
using Infrastructure.Attribute;
using ZR.Model.System;

namespace ZR.ServiceCore.Services
{
    [AppService(ServiceType = typeof(ISysLoginLockService), ServiceLifetime = LifeTime.Transient)]
    public class SysLoginLockService : BaseService<SysUser>, ISysLoginLockService
    {
        private static readonly NLog.Logger logger = NLog.LogManager.GetCurrentClassLogger();

        private readonly ISysConfigService sysConfigService;
        private readonly ISysUserMsgService sysUserMsgService;

        public SysLoginLockService(ISysConfigService sysConfigService, ISysUserMsgService sysUserMsgService)
        {
            this.sysConfigService = sysConfigService;
            this.sysUserMsgService = sysUserMsgService;
        }

        public void CheckLockUser(string userName)
        {
            var key = NormalizeLoginKey(userName);
            if (key.Length == 0) return;

            long lockTimeStamp;
            try
            {
                lockTimeStamp = CacheService.GetLockUser(key);
            }
            catch (Exception ex)
            {
                logger.Warn(ex, $"读取账号锁定状态失败，本次跳过锁定校验：Key={key}");
                return;
            }

            if (lockTimeStamp <= 0) return;

            var lockTime = DateTimeHelper.ToLocalTimeDateBySeconds(lockTimeStamp);
            var ts = lockTime - DateTime.Now;
            if (ts.TotalSeconds <= 0) return;

            var minutes = (int)Math.Round(ts.TotalMinutes, 0);
            try
            {
                if (minutes > 0 && CacheService.TryMarkLoginLockAlert(key, Math.Max(minutes, 60)))
                {
                    NotifyUserLocked(key, minutes);
                }
            }
            catch (Exception ex)
            {
                logger.Warn(ex, $"账号锁定提醒发送失败：Key={key}");
            }
            throw new CustomException(ResultCode.LOGIN_ERROR, $"你的账号已被锁,剩余{minutes}分钟");
        }

        public void RecordLoginFailure(string key)
        {
            key = NormalizeLoginKey(key);
            if (key.Length == 0) return;

            try
            {
                var (maxRetryCount, lockMinutes) = GetLoginLockOptions();
                if (maxRetryCount <= 0 || lockMinutes <= 0) return;

                var window = Math.Max(lockMinutes, 30);
                var failCount = CacheService.IncreaseLoginFail(key, window);
                if (failCount < maxRetryCount) return;

                var nowUnix = DateTimeOffset.Now.ToUnixTimeSeconds();
                if (CacheService.GetLockUser(key) > nowUnix) return;

                var lockUntil = nowUnix + lockMinutes * 60L;
                CacheService.SetLockUser(key, lockUntil, lockMinutes);
                CacheService.RemoveLoginFail(key);
                logger.Warn($"登录失败次数达到阈值，账号已锁定：Key={key}, 失败次数={failCount}, 锁定时长={lockMinutes}分钟");

                if (CacheService.TryMarkLoginLockAlert(key, Math.Max(lockMinutes, 60)))
                {
                    NotifyUserLocked(key, lockMinutes);
                }
            }
            catch (Exception ex)
            {
                logger.Warn(ex, $"记录登录失败次数失败：Key={key}");
            }
        }

        public void ClearLoginFailure(string key)
        {
            key = NormalizeLoginKey(key);
            if (key.Length == 0) return;

            try
            {
                CacheService.RemoveLoginFail(key);
            }
            catch (Exception ex)
            {
                logger.Warn(ex, $"清除登录失败次数失败：Key={key}");
            }
        }

        public void UnlockAccount(string key)
        {
            key = NormalizeLoginKey(key);
            if (key.Length == 0) return;

            try
            {
                CacheService.RemoveLockUser(key);
                CacheService.RemoveLoginFail(key);
                logger.Info($"账号已解除登录锁定：Key={key}");
            }
            catch (Exception ex)
            {
                logger.Warn(ex, $"解除账号锁定失败：Key={key}");
            }
        }

        private static string NormalizeLoginKey(string key)
        {
            return string.IsNullOrWhiteSpace(key) ? string.Empty : key.Trim().ToLowerInvariant();
        }

        private (int maxRetryCount, int lockMinutes) GetLoginLockOptions()
        {
            int maxRetryCount = 5;
            int lockMinutes = 10;

            try
            {
                var retryConfig = sysConfigService.GetSysConfigByKey("sys.account.maxRetryCount");
                if (retryConfig != null && int.TryParse(retryConfig.ConfigValue, out var retry)) maxRetryCount = retry;

                var lockConfig = sysConfigService.GetSysConfigByKey("sys.account.lockTime");
                if (lockConfig != null && int.TryParse(lockConfig.ConfigValue, out var lockTime)) lockMinutes = lockTime;
            }
            catch (Exception ex)
            {
                logger.Warn(ex, "读取登录失败锁定配置失败，使用默认策略");
            }

            return (maxRetryCount, lockMinutes);
        }

        private void NotifyUserLocked(string key, int minutes)
        {
            try
            {
                var userId = Context.Queryable<SysUser>().ClearFilter()
                    .Where(u => u.UserName == key)
                    .Select(u => u.UserId).First();
                if (userId <= 0)
                {
                    userId = Context.Queryable<SysUser>().ClearFilter()
                        .Where(u => u.Phonenumber == key)
                        .Select(u => u.UserId).First();
                }
                if (userId > 0)
                {
                    sysUserMsgService.AddSysUserMsg(userId, $"您的账号因多次登录失败已被锁定，剩余{minutes}分钟，解锁后请重试", UserMsgType.SYSTEM);
                }
            }
            catch (Exception ex)
            {
                logger.Warn(ex, $"账号锁定提醒发送失败：Key={key}");
            }
        }
    }
}
