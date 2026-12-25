using ZR.Model;

namespace ZR.ServiceCore.Services
{
    public interface ISysLoginLockService
    {
        void CheckLockUser(string userName);

        void RecordLoginFailure(string key);

        void ClearLoginFailure(string key);

        void UnlockAccount(string key);
    }
}
