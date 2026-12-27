using Microsoft.AspNetCore.Mvc;
using MiniExcelLibs;
using SqlSugar;
using ZR.Common.Security;
using ZR.Infrastructure.Attribute;
using ZR.Model;
using ZR.Model.System;
using ZR.Model.System.Dto;
using ZR.ServiceCore.Security;

namespace ZR.Admin.WebApi.Controllers.System
{
    /// <summary>
    /// 用户管理
    /// </summary>
    [Route("system/user")]
    [ApiExplorerSettings(GroupName = "sys")]
    public class SysUserController : BaseController
    {
        private readonly ISysUserService UserService;
        private readonly ISysRoleService RoleService;
        private readonly ISysPostService PostService;
        private readonly ISysUserPostService UserPostService;
        private readonly ISysTenantService TenantService;
        private readonly ISysTwoFactorService TwoFactorService;
        private readonly IPasswordPolicyService PasswordPolicyService;
        private readonly ISysLoginLockService LoginLockService;

        public SysUserController(
            ISysUserService userService,
            ISysRoleService roleService,
            ISysPostService postService,
            ISysUserPostService userPostService,
            ISysTenantService tenantService,
            ISysTwoFactorService twoFactorService,
            IPasswordPolicyService passwordPolicyService,
            ISysLoginLockService loginLockService)
        {
            UserService = userService;
            RoleService = roleService;
            PostService = postService;
            UserPostService = userPostService;
            TenantService = tenantService;
            TwoFactorService = twoFactorService;
            PasswordPolicyService = passwordPolicyService;
            LoginLockService = loginLockService;
        }

        /// <summary>
        /// 用户管理 -> 获取用户
        /// /system/user/list
        /// </summary>
        /// <returns></returns>
        [ActionPermissionFilter(Permission = "system:user:list")]
        [HttpGet("list")]
        public IActionResult List([FromQuery] SysUserQueryDto user, PagerInfo pager)
        {
            var list = UserService.SelectUserList(user, pager);
            
            return SUCCESS(list);
        }

        /// <summary>
        /// 工作流选择用户 -> 获取用户
        /// /system/user/seletList
        /// </summary>
        /// <returns></returns>
        [ActionPermissionFilter(Permission = "common")]
        [HttpGet("selectList")]
        public IActionResult SelectUserList([FromQuery] SysUserQueryDto user, PagerInfo pager)
        {
            var list = UserService.SelectUserList(user, pager);
            // 工作流选人只需要标识与显示名，禁止经 common 权限接口扩散手机号/邮箱等用户资料
            list.Result = list.Result.Select(u => new SysUserDto
            {
                UserId = u.UserId,
                UserName = u.UserName,
                NickName = u.NickName,
                DeptName = u.DeptName,
                Status = u.Status
            }).ToList();

            return SUCCESS(list);
        }

        /// <summary>
        /// 用户管理 -> 编辑、添加用户获取用户，信息查询
        /// </summary>
        /// <param name="userId"></param>
        /// <returns></returns>
        [HttpGet("")]
        [HttpGet("{userId:int=0}")]
        [ActionPermissionFilter(Permission = "system:user:query")]
        public IActionResult GetInfo(int userId)
        {
            Dictionary<string, object> dic = new();
            var roles = RoleService.SelectRoleAll();
            dic.Add("roles", roles);
            //dic.Add("roles", SysUser.IsAdmin(userId) ? roles : roles.FindAll(f => !f.IsAdmin()));
            dic.Add("posts", PostService.GetAll());

            //编辑
            if (userId > 0)
            {
                SysUserDto sysUser = UserService.SelectUserById(userId);
                dic.Add("user", sysUser);
                dic.Add("postIds", UserPostService.GetUserPostsByUserId(userId));
                dic.Add("roleIds", sysUser.RoleIds);
            }

            return SUCCESS(dic);
        }

        /// <summary>
        /// 添加用户
        /// </summary>
        /// <param name="parm"></param>
        /// <returns></returns>
        [HttpPost("add")]
        [Log(Title = "用户管理", BusinessType = BusinessType.INSERT)]
        [ActionPermissionFilter(Permission = "system:user:add")]
        public IActionResult AddUser([FromBody] SysUserDto parm)
        {
            var user = parm.Adapt<SysUser>().ToCreate(HttpContext);
            user.DeptId = parm.DeptId;
            if (user == null) { return ToResponse(ApiResult.Error(101, "请求参数错误")); }
            if (UserConstants.NOT_UNIQUE.Equals(UserService.CheckUserNameUnique(user.UserName)))
            {
                return ToResponse(ApiResult.Error($"新增用户 '{user.UserName}'失败，登录账号已存在"));
            }

            TenantService.EnsureTenantUserQuotaForAdd(App.GetCurrentTenantId());

            // 等保：后台新增用户与注册/重置/改密同一套复杂度规则。
            // 此前这个入口直接 MD5 落库，管理员可以创建 123456 这类弱口令账号。
            PasswordPolicyService.ValidatePassword(user.Password, user.UserName);

            user.Password = PasswordHasher.Hash(SecurityHelper.Md5(user.Password));

            var newUser = UserService.InsertUser(user);
            if (newUser != null && newUser.UserId > 0)
            {
                UserService.SavePasswordHistory(newUser.UserId, user.Password);
            }
            if (newUser != null)
            {
                // 等保：新增用户响应中不返回密码哈希
                newUser.Password = null;
            }

            return SUCCESS(newUser);
        }

        /// <summary>
        /// 修改用户
        /// </summary>
        /// <param name="parm"></param>
        /// <returns></returns>
        [HttpPut("edit")]
        [Log(Title = "用户管理", BusinessType = BusinessType.UPDATE)]
        [ActionPermissionFilter(Permission = "system:user:edit")]
        public IActionResult UpdateUser([FromBody] SysUserDto parm)
        {
            if (parm == null || parm.UserId <= 0) { return ToResponse(ApiResult.Error(101, "请求参数错误")); }
            if (parm.LeaderId != null && parm.LeaderId == parm.UserId)
            {
                return ToResponse(ApiResult.Error("上级主管不能是用户本人"));
            }
            parm = parm.ToUpdate();
            int upResult = UserService.UpdateUser(parm);

            return ToResponse(upResult);
        }

        /// <summary>
        /// 改变用户状态
        /// </summary>
        /// <param name="user"></param>
        /// <returns></returns>
        [HttpPut("changeStatus")]
        [Log(Title = "修改用户状态", BusinessType = BusinessType.UPDATE)]
        [ActionPermissionFilter(Permission = "system:user:update")]
        public IActionResult ChangeStatus([FromBody] SysUser user)
        {
            if (user == null) { return ToResponse(ApiResult.Error(101, "请求参数错误")); }

            int result = UserService.ChangeUserStatus(user);
            return ToResponse(result);
        }

        /// <summary>
        /// 删除用户
        /// </summary>
        /// <param name="userid"></param>
        /// <returns></returns>
        [HttpDelete("{userId}")]
        [Log(Title = "用户管理", BusinessType = BusinessType.DELETE)]
        [ActionPermissionFilter(Permission = "system:user:remove")]
        public IActionResult Remove(int userid = 0)
        {
            if (userid <= 0) { return ToResponse(ApiResult.Error(101, "请求参数错误")); }
            if (userid == 1) return ToResponse(ResultCode.FAIL, "不能删除管理员账号");
            int result = UserService.DeleteUser(userid);

            return ToResponse(result);
        }

        /// <summary>
        /// 重置密码
        /// </summary>
        /// <returns></returns>
        [HttpPut("resetPwd")]
        [Log(Title = "重置密码", BusinessType = BusinessType.UPDATE)]
        [ActionPermissionFilter(Permission = "system:user:resetPwd")]
        public IActionResult ResetPwd([FromBody] SysUserDto sysUser)
        {
            if (sysUser == null || string.IsNullOrWhiteSpace(sysUser.Password))
            {
                return ToResponse(ResultCode.PARAM_ERROR, "密码不能为空");
            }

            // 等保：管理员重置与自助改密必须同一套复杂度规则；明文校验必须在 MD5 之前
            // （MD5 之后的 32 位串无法再判定强度）
            PasswordPolicyService.ValidatePassword(sysUser.Password);

            string newMd5 = SecurityHelper.Md5(sysUser.Password);

            // 等保：密码历史检查，禁止重复使用近期密码
            if (UserService.CheckPasswordInHistory(sysUser.UserId, newMd5))
            {
                return ToResponse(ApiResult.Error($"新密码不能与最近 {PasswordPolicyService.GetPolicy().HistoryCount} 次密码相同"));
            }

            string newHash = PasswordHasher.Hash(newMd5);
            sysUser.Password = newHash;

            int result = UserService.ResetPwd(sysUser.UserId, sysUser.Password, "您的管理员已重置登录密码，请尽快登录并修改");
            if (result > 0)
            {
                UserService.SavePasswordHistory(sysUser.UserId, newHash);
                // 管理员重置密码通常意味着账号疑似泄露：与自助改密同一口径，同时清空设备信任
                TwoFactorService.HandlePasswordChanged(sysUser.UserId);
                // 重置密码后解除登录锁定：账号因多次失败被锁时，管理员重置密码后应能立即登录，不必等 lockTime 到期
                var userName = UserService.SelectUserById(sysUser.UserId)?.UserName;
                if (!string.IsNullOrWhiteSpace(userName))
                {
                    LoginLockService.UnlockAccount(userName);
                }
            }

            return ToResponse(result);
        }

        /// <summary>
        /// 重置用户双因子认证（认证器丢失/换机时的管理员兜底通道）。
        /// 清空密钥、恢复码并吊销全部可信设备；用户下次登录不再要求验证码，可重新绑定。
        /// </summary>
        /// <returns></returns>
        [HttpPut("resetTwoFactor")]
        [Log(Title = "重置双因子", BusinessType = BusinessType.UPDATE)]
        [ActionPermissionFilter(Permission = "system:user:reset2fa")]
        public IActionResult ResetTwoFactor(long userId)
        {
            if (userId <= 0)
            {
                return ToResponse(ResultCode.PARAM_ERROR, "请选择用户");
            }

            TwoFactorService.Reset(userId);
            return SUCCESS(1);
        }

        /// <summary>
        /// 导入
        /// </summary>
        /// <param name="file">使用IFromFile必须使用name属性否则获取不到文件</param>
        /// <returns></returns>
        [HttpPost("importData")]
        [Consumes("multipart/form-data")]
        [ImportOperation]
        [RequestSizeLimit(6 * 1024 * 1024)]
        [Log(Title = "用户导入", BusinessType = BusinessType.IMPORT, IsSaveRequestData = false, IsSaveResponseData = true)]
        [ActionPermissionFilter(Permission = "system:user:import")]
        public IActionResult ImportData(IFormFile file)
        {
            var fileError = ValidateImportFile(file);
            if (fileError != null) return ToResponse(ResultCode.FAIL, fileError);

            List<SysUser> users = new();
            using (var stream = file.OpenReadStream())
            {
                if (!TryReadImportRows(stream.Query<SysUser>(startCell: "A2"), out users))
                {
                    return ToResponse(ResultCode.FAIL, $"单次导入不能超过 {ImportMaxRows} 行");
                }
            }
            if (users.Count == 0) return ToResponse(ResultCode.FAIL, "未读取到有效数据");

            TenantService.EnsureTenantUserQuotaForAdd(App.GetCurrentTenantId(), users.Count);

            return SUCCESS(UserService.ImportUsers(users));
        }

        /// <summary>
        /// 用户导入模板下载
        /// </summary>
        /// <returns></returns>
        [HttpGet("importTemplate")]
        [Log(Title = "用户模板", BusinessType = BusinessType.EXPORT, IsSaveRequestData = true, IsSaveResponseData = false)]
        [AllowAnonymous]
        public IActionResult ImportTemplateExcel()
        {
            (string, string) result = DownloadImportTemplate("user");
            return ExportExcel(result.Item2, result.Item1);
        }

        /// <summary>
        /// 用户导出
        /// </summary>
        /// <param name="user"></param>
        /// <returns></returns>
        [HttpGet("export")]
        [Log(Title = "用户导出", BusinessType = BusinessType.EXPORT)]
        [ActionPermissionFilter(Permission = "system:user:export")]
        public IActionResult UserExport([FromQuery] SysUserQueryDto user)
        {
            var list = UserService.SelectUserList(user, new PagerInfo(1, 10000));

            var result = ExportExcelMini(list.Result, "user", "用户列表");
            return ExportExcel(result.Item2, result.Item1);
        }
    }
}
