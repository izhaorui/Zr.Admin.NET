using Infrastructure.Captcha;
using Microsoft.AspNetCore.Mvc;
using ZR.Admin.WebApi.Extensions;
using ZR.Infrastructure.Helper;
using ZR.Model.Models;
using ZR.Model.System;
using ZR.Model.System.Dto;
using ZR.ServiceCore.Model.Dto;
using ZR.ServiceCore.Security;

namespace ZR.Admin.WebApi.Controllers.System
{
    /// <summary>
    /// 登录
    /// </summary>
    [ApiExplorerSettings(GroupName = "sys")]
    public class SysLoginController : BaseController
    {
        private readonly ISysUserService sysUserService;
        private readonly ISysMenuService sysMenuService;
        private readonly ISysLoginService sysLoginService;
        private readonly ISysPermissionService permissionService;
        private readonly ICaptchaProvider captchaProvider;
        private readonly ISysConfigService sysConfigService;
        private readonly ISysRoleService roleService;
        private readonly ISmsCodeLogService smsCodeLogService;
        private readonly ISysTenantService sysTenantService;
        private readonly ISysDeptService deptService;
        private readonly ISysTwoFactorService twoFactorService;
        private readonly ISysLoginLockService loginLockService;
        private readonly ISysLoginAuditService loginAuditService;
        private static readonly NLog.Logger logger = NLog.LogManager.GetCurrentClassLogger();

        public SysLoginController(
            ISysMenuService sysMenuService,
            ISysUserService sysUserService,
            ISysLoginService sysLoginService,
            ISysPermissionService permissionService,
            ISysConfigService configService,
            ISysRoleService sysRoleService,
            ISmsCodeLogService smsCodeLogService,
            ICaptchaProvider captchaProvider,
            ISysTenantService sysTenantService,
            ISysDeptService sysDeptService,
            ISysTwoFactorService twoFactorService,
            ISysLoginLockService loginLockService,
            ISysLoginAuditService loginAuditService)
        {
            this.captchaProvider = captchaProvider;
            this.sysMenuService = sysMenuService;
            this.sysUserService = sysUserService;
            this.sysLoginService = sysLoginService;
            this.permissionService = permissionService;
            this.sysConfigService = configService;
            this.smsCodeLogService = smsCodeLogService;
            roleService = sysRoleService;
            this.sysTenantService = sysTenantService;
            deptService = sysDeptService;
            this.twoFactorService = twoFactorService;
            this.loginLockService = loginLockService;
            this.loginAuditService = loginAuditService;
        }

        /// <summary>
        /// 登录
        /// </summary>
        /// <param name="loginBody">登录对象</param>
        /// <returns></returns>
        [Route("login")]
        [HttpPost]
        [Log(Title = "登录", IsSaveResponseData = false)]
        [AllowAnonymous]
        public IActionResult Login([FromBody] LoginBodyDto loginBody)
        {
            if (loginBody == null) { throw new CustomException("请求参数错误"); }

            TenantAuthenticationGuard.EnsureMatchingTenant(loginBody.TenantId);
            // 以请求解析出的权威租户为准，避免请求体 TenantId 进入查询上下文与 JWT
            loginBody.TenantId = TenantAuthenticationGuard.ResolveRequestTenant();
            sysTenantService.CheckTenant(loginBody.TenantId);
            using var tenantScope = TenantContext.Change(loginBody.TenantId);

            loginBody.LoginIP = HttpContextExtension.GetClientUserIp(HttpContext);
            SysConfig sysConfig = sysConfigService.GetSysConfigByKey("sys.account.captchaOnOff");
            if (sysConfig?.ConfigValue != "off" && !captchaProvider.Validate(loginBody.Uuid, loginBody.Code))
            {
                return ToResponse(ResultCode.CAPTCHA_ERROR, "验证码错误");
            }

            loginLockService.CheckLockUser(loginBody.Username);
            string location = HttpContextExtension.GetIpInfo(loginBody.LoginIP);

            return ToLoginResponse(sysLoginService.Login(loginBody, location));
        }

        /// <summary>
        /// 注销
        /// </summary>
        /// <returns></returns>
        [Log(Title = "注销")]
        [HttpPost("logout")]
        [AllowAnonymous]
        public IActionResult LogOut()
        {
            var userid = HttpContext.GetUId();
            var name = HttpContext.GetName();

            // 注销即吊销：把当前 token 的会话号写入黑名单，剩余有效期内不再通过鉴权。
            // 本接口允许匿名访问，中间件不解析 token，这里由 GetCurrentUser 回退解析（token 无效时返回 null，无需吊销）。
            var loginUser = HttpContext.GetCurrentUser();
            if (loginUser != null)
            {
                var remainMinutes = (int)Math.Ceiling((loginUser.ExpireTime - DateTime.UtcNow).TotalMinutes);
                CacheService.SetSessionRevoked(loginUser.SessionId, remainMinutes);
            }
            logger.Info($"用户注销：UserId={userid}");

            CacheService.RemoveUserPerms(GlobalConstant.UserPermKEY + userid);
            CacheService.RemoveDataScopeDeptIds(userid);
            CacheService.RemoveUserSession(userid);
            return SUCCESS(new { name, id = userid });
        }

        #region 双因子登录（TOTP）

        /// <summary>
        /// 双因子登录第二步：校验 TOTP（或一次性恢复码）后签发 token。
        ///
        /// 票据一次性且短时有效，避免"密码已知但缺验证码"的状态长期挂起。
        /// 本接口允许匿名访问，安全性完全依赖：票据随机性 + 一次性消费 + 失败锁定。
        /// </summary>
        [HttpPost("login/2fa/verify")]
        [AllowAnonymous]
        // 请求含票据与动态码/恢复码、响应含 token，两者都属凭据，一律不落操作日志
        [Log(Title = "双因子验证", IsSaveRequestData = false, IsSaveResponseData = false)]
        public IActionResult VerifyTwoFactor([FromBody] TwoFactorVerifyDto dto)
        {
            if (dto == null || dto.Ticket.IsEmpty())
            {
                throw new CustomException("请求参数错误");
            }

            // 票据消费、租户切换（租户取自票据载荷）、校验、失败归还、审计、设备登记与签发
            return ToLoginResponse(sysLoginService.VerifyTwoFactor(dto));
        }

        /// <summary>
        /// 双因子登录第二步（WebAuthn）：下发认证 options。
        ///
        /// 与 TOTP 的 verify 分开：WebAuthn 必须"取挑战 → 浏览器签名 → 提交断言"两次往返。
        /// 本接口**不消费票据**，用户取消后仍可在有效期内改用 TOTP。
        /// </summary>
        [HttpPost("login/2fa/webauthn/options")]
        [AllowAnonymous]
        // 请求含票据、响应含 challenge，均属凭据，不落操作日志
        [Log(Title = "双因子-Passkey选项", IsSaveRequestData = false, IsSaveResponseData = false)]
        public IActionResult WebAuthnOptions([FromBody] TwoFactorWebAuthnOptionsRequestDto dto)
        {
            if (dto == null || dto.Ticket.IsEmpty())
            {
                throw new CustomException("请求参数错误");
            }

            return SUCCESS(sysLoginService.MakeWebAuthnOptions(dto));
        }

        /// <summary>
        /// 双因子登录第二步（WebAuthn）：校验断言并签发 token。
        ///
        /// challenge 一次性消费、票据在断言通过后才消费 —— 详细顺序见服务层注释。
        /// </summary>
        [HttpPost("login/2fa/webauthn/verify")]
        [AllowAnonymous]
        [Log(Title = "双因子-Passkey验证", IsSaveRequestData = false, IsSaveResponseData = false)]
        public async Task<IActionResult> WebAuthnVerify([FromBody] TwoFactorWebAuthnVerifyDto dto)
        {
            if (dto == null || dto.Ticket.IsEmpty() || dto.Challenge.IsEmpty())
            {
                throw new CustomException("请求参数错误");
            }

            return ToLoginResponse(await sysLoginService.VerifyTwoFactorWebAuthn(dto));
        }

        /// <summary>
        /// 把登录结果映射成响应体。
        ///
        /// 刻意保持与迁移前**完全一致**的响应形状（业务码、字段名、Put 顺序）：
        /// 1) 2FA 待验证是 203 而不是 200 —— 此时未签发 token，若返回 200，
        ///    只判断 code==200 的客户端（含移动端）会把它当登录成功去写 token；
        /// 2) 票据超时/账号不可用走**返回值**而不是抛 CustomException ——
        ///    抛异常会额外写一条 SysOperLog 异常日志，凭空制造审计噪声。
        /// </summary>
        private IActionResult ToLoginResponse(LoginResultDto result)
        {
            // 映射规则收在 LoginResponseMapper：手机号登录、三方登录共用同一份，
            // 避免某个入口漏掉 2FA 分支后前端得逐个接口判断
            return ToResponse(LoginResponseMapper.Map(result));
        }
        #endregion

        /// <summary>
        /// 获取用户信息
        /// </summary>
        /// <returns></returns>
        [HttpGet("getInfo")]
        public IActionResult GetUserInfo()
        {
            long userId = HttpContext.GetUId();
            var user = sysUserService.SelectUserById(userId);

            //前端校验按钮权限使用
            //角色集合 eg: admin,yunying,common
            List<string> roles = permissionService.GetRolePermission(user);
            //权限集合 eg *:*:*,system:user:list（按套餐菜单过滤）
            List<string> permissions = permissionService.GetMenuPermission(user);
            user.WelcomeContent = GlobalConstant.WelcomeMessages[new Random().Next(0, GlobalConstant.WelcomeMessages.Length)];
            user.Password = string.Empty;
            CacheService.SetUserPerms(GlobalConstant.UserPermKEY + userId, permissions);
            // 数据权限部门 ID 缓存（与权限缓存统一管理，前端登录/刷新后自动刷新）
            var userRoles = roleService.SelectUserRoleListByUserId(userId);
            CacheService.SetDataScopeDeptIds(userId, deptService.ComputeDataScopeDeptIds(userRoles, user.DeptId));

            // 登录后全局品牌信息（顶栏/侧边栏展示租户Logo等），无需额外请求
            object tenant = null;
            if (App.IsTenantEnabled())
            {
                var tid = App.GetCurrentTenantId();
                if (!string.IsNullOrWhiteSpace(tid))
                {
                    var t = sysTenantService.GetByTenantId(tid);
                    if (t != null)
                    {
                        tenant = new { t.TenantId, t.TenantName, t.Domain, t.Logo };
                    }
                }
            }

            return SUCCESS(new
            {
                user = user.Adapt<SysUserDto>(),
                roles,
                permissions,
                isDefaultModifyPwd = sysUserService.IsInitPassword(user.PwdUpdateTime),
                isPasswordExpired = sysUserService.IsPasswordExpired(user.PwdUpdateTime),
                // 多租户是否开启：tenant 品牌对象在主租户无 sys_tenant 记录时也为 null，
                // 不能凭它反推开关，客户端（如 App 我的页/我的租户入口）据此决定能否调用租户自助接口
                useTenant = App.IsTenantEnabled(),
                tenant,
                // 防重放 HMAC 签名密钥：前端页面刷新后复用此密钥，无需重新登录
                replayKey = AntiReplayMiddleware.HmacKeyBase64
            });
        }

        /// <summary>
        /// 获取路由信息
        /// </summary>
        /// <returns></returns>
        [HttpGet("getRouters")]
        public IActionResult GetRouters()
        {
            long uid = HttpContext.GetUId();
            List<SysMenu> menus;

            if (App.IsTenantEnabled())
            {
                var tenantId = App.GetCurrentTenantId();

                if (App.IsMainTenant())
                {
                    // 主租户：直接查主库菜单
                    menus = sysMenuService.SelectMenuTreeByUserId(uid);
                }
                else
                {
                    // 普通租户：按套餐菜单过滤
                    menus = sysMenuService.SelectMenuTreeByUserIdForTenant(uid, tenantId);

                    // 过滤平台专属菜单
                    menus = TenantFeaturePolicy.FilterPlatformMenusForNonMainTenant(menus, false);
                }
            }
            else
            {
                menus = sysMenuService.SelectMenuTreeByUserId(uid);
            }

            return SUCCESS(sysMenuService.BuildMenus(menus));
        }

        /// <summary>
        /// 获取路由信息
        /// </summary>
        /// <returns></returns>
        [HttpGet("getAppRouters")]
        public IActionResult GetAppRouters(int v = 0)
        {
            long uid = HttpContext.GetUId();
            var perms = permissionService.GetMenuPermission(new SysUserDto() { UserId = uid });

            var menus = sysMenuService.GetAppMenus(perms, v);

            // 非主租户过滤平台专属菜单（monitor:* 等，见 TenantSettings:PlatformMenuPermPrefixes），
            // 与 PC 端 /getRouters 保持一致，避免子租户拿到入口但点击/请求被 403「当前租户不允许访问平台级能力」。
            if (App.IsTenantEnabled())
            {
                menus = TenantFeaturePolicy.FilterPlatformMenusForNonMainTenant(menus, App.IsMainTenant());
            }

            return SUCCESS(menus);
        }

        /// <summary>
        /// 获取多租户信息（登录页使用：是否启用多租户 + 可选租户列表）
        /// </summary>
        /// <returns></returns>
        [HttpGet("tenantInfo")]
        [AllowAnonymous]
        public IActionResult TenantInfo()
        {
            var useTenant = App.IsTenantEnabled();
            var tenants = useTenant
                ? sysTenantService.GetLoginTenantList()
                : new List<TenantLoginInfoDto>();

            // 登录页品牌化：按访问子域名解析出的当前租户（TenantResolveMiddleware 已写入 TenantContext.CurrentTenantId）。
            // 用于登录页直接展示对应租户 Logo，无需登录即可获取。
            object currentTenant = null;
            if (useTenant)
            {
                var currentTenantId = App.GetCurrentTenantId();
                if (!string.IsNullOrWhiteSpace(currentTenantId))
                {
                    var t = sysTenantService.GetByTenantId(currentTenantId);
                    if (t != null)
                    {
                        currentTenant = new { t.TenantId, t.TenantName, t.Domain, t.Logo };
                    }
                }
            }

            return SUCCESS(new { useTenant, tenants, currentTenant });
        }

        /// <summary>
        /// 生成图片验证码
        /// </summary>
        /// <returns></returns>
        [HttpGet("captchaImage")]
        [AllowAnonymous]
        public IActionResult CaptchaImage()
        {
            string uuid = Guid.NewGuid().ToString().Replace("-", "");

            SysConfig sysConfig = sysConfigService.GetSysConfigByKey("sys.account.captchaOnOff");
            var captchaOff = sysConfig?.ConfigValue ?? "0";
            var info = captchaProvider.Generate(uuid, 60);
            var obj = new { captchaOff, uuid, img = info.DataUrl };

            return SUCCESS(obj);
        }

        /// <summary>
        /// 注册
        /// </summary>
        /// <param name="dto"></param>
        /// <returns></returns>
        [HttpPost("/register")]
        [AllowAnonymous]
        [Log(Title = "注册", BusinessType = BusinessType.INSERT)]
        public IActionResult Register([FromBody] RegisterDto dto)
        {
            if (dto == null) { throw new CustomException("请求参数错误"); }
            TenantAuthenticationGuard.EnsureMatchingTenant(dto.TenantId);
            dto.TenantId = TenantAuthenticationGuard.ResolveRequestTenant();
            SysConfig config = sysConfigService.GetSysConfigByKey("sys.account.register");
            if (config?.ConfigValue != "true")
            {
                return ToResponse(ResultCode.CUSTOM_ERROR, "当前系统没有开启注册功能！");
            }
            SysConfig sysConfig = sysConfigService.GetSysConfigByKey("sys.account.captchaOnOff");
            if (sysConfig?.ConfigValue != "off" && !captchaProvider.Validate(dto.Uuid, dto.Code))
            {
                return ToResponse(ResultCode.CAPTCHA_ERROR, "验证码错误");
            }
            dto.UserIP = HttpContext.GetClientUserIp();
            sysTenantService.CheckTenant(dto.TenantId);
            // 自助注册同样占用套餐用户配额：与后台新增(SysUserController.Add)/导入的校验保持一致，
            // 否则匿名注册接口可绕开租户套餐的用户数上限。未启用多租户时该方法内部直接放行。
            sysTenantService.EnsureTenantUserQuotaForAdd(dto.TenantId);
            using var tenantScope = TenantContext.Change(dto.TenantId);
            SysUser user = sysUserService.Register(dto);
            if (user.UserId > 0)
            {
                // 等保：注册的初始密码同样计入历史，否则用户可改回注册时的密码绕过"最近 N 次不得重复"
                sysUserService.SavePasswordHistory(user.UserId, user.Password);
                // 等保：响应中不返回密码哈希
                user.Password = null;
                return SUCCESS(user);
            }
            return ToResponse(ResultCode.CUSTOM_ERROR, "注册失败，请联系管理员");
        }

        #region 二维码登录

        /// <summary>
        /// 生成二维码
        /// </summary>
        /// <param name="uuid"></param>
        /// <param name="deviceId"></param>
        /// <returns></returns>
        [HttpGet("/generateQrcode")]
        [AllowAnonymous]
        public IActionResult GenerateQrcode(string uuid, string deviceId)
        {
            // 二维码会话标识与 state 均由服务端签发，不再使用客户端传入的 uuid：
            // 防止攻击者预先构造/复用已知二维码标识，把确认后的登录态写入指定会话。
            var serverUuid = Guid.NewGuid().ToString("N");
            var state = Guid.NewGuid().ToString("N");
            var dict = new Dictionary<string, object>
            {
                { "state", state },
                { "deviceId", deviceId ?? string.Empty },
                { "status", "pending" }
            };
            CacheService.SetScanLogin(serverUuid, dict);
            return SUCCESS(new
            {
                status = 1,
                state,
                uuid = serverUuid,
                // 二维码只包含服务端签发的 uuid 与 state；deviceId 仅由发起端本地持有并用于轮询校验
                codeContent = new { uuid = serverUuid, state }// "https://qm.qq.com/cgi-bin/qm/qr?k=kgt4HsckdljU0VM-0kxND6d_igmfuPlL&authKey=r55YUbruiKQ5iwC/folG7KLCmZ++Y4rQVgNlvLbUniUMkbk24Y9+zNuOmOnjAjRc&noverify=0"
            });
        }

        /// <summary>
        /// 轮询判断扫码状态
        /// </summary>
        /// <param name="dto"></param>
        /// <returns></returns>
        [HttpPost("/verifyScan")]
        [AllowAnonymous]
        public IActionResult VerifyScan([FromBody] ScanDto dto)
        {
            int status = -1;
            object token = string.Empty;
            if (dto != null && !string.IsNullOrWhiteSpace(dto.Uuid)
                && CacheService.GetScanLogin(dto.Uuid) is Dictionary<string, object> str)
            {
                // 只有生成二维码的同一设备（deviceId）才能轮询取走登录态，防止二维码泄露后被他人抢先截取 token
                if (str.TryGetValue("deviceId", out var expectedDevice)
                    && !string.Equals(Convert.ToString(expectedDevice), dto.DeviceId ?? string.Empty, StringComparison.Ordinal))
                {
                    return SUCCESS(new { status, token });
                }

                status = 0;
                str.TryGetValue("token", out token);
                if (str.ContainsKey("status") && Convert.ToString(str.GetValueOrDefault("status")) == "success")
                {
                    status = 2;//扫码成功
                    CacheService.RemoveScanLogin(dto.Uuid);
                }
            }

            return SUCCESS(new { status, token });
        }

        /// <summary>
        /// 移动端扫码登录
        /// </summary>
        /// <param name="dto"></param>
        /// <returns></returns>
        [HttpPost("/scanLogin")]
        // 此前未标注过滤器：虽非匿名端点（中间件已要求登录），但缺少统一的登录级权限标记
        [ActionPermissionFilter(Permission = "common")]
        [Log(Title = "扫码登录")]
        public IActionResult ScanLogin([FromBody] ScanDto dto)
        {
            if (dto == null) { return ToResponse(ResultCode.CUSTOM_ERROR, "扫码失败"); }
            if (string.IsNullOrWhiteSpace(dto.Uuid)) { return ToResponse(ResultCode.CUSTOM_ERROR, "扫码失败"); }
            var name = App.HttpContext.GetName();

            loginLockService.CheckLockUser(name);

            LoginUser tokenModel = JwtUtil.GetLoginUser(HttpContext);
            if (tokenModel == null)
            {
                return ToResponse(ResultCode.DENY, "登录已过期，请重新登录");
            }
            if (CacheService.GetScanLogin(dto.Uuid) is Dictionary<string, object> scan)
            {
                // state 必须与生成二维码时服务端下发的值一致（二维码载荷携带，移动端扫码后原样回传），
                // 防止伪造/跨会话的确认请求把登录态写进别人的二维码会话
                if (!scan.TryGetValue("state", out var cachedState)
                    || string.IsNullOrWhiteSpace(dto.State)
                    || !string.Equals(Convert.ToString(cachedState), dto.State, StringComparison.Ordinal))
                {
                    return ToResponse(ResultCode.FAIL, "二维码已失效");
                }
                // 已确认过的二维码不允许再次扫码覆盖 token，保证确认动作一次性
                if (scan.TryGetValue("status", out var scanStatus) && Convert.ToString(scanStatus) == "success")
                {
                    return ToResponse(ResultCode.FAIL, "二维码已失效");
                }

                // 双因子闸门：已启用 2FA 的用户，移动端"当前会话"必须确实通过了 2FA。
                // 只认 JWT 内的 TwoFactorOk：它由签发那一刻的账号状态决定，续期只延续、不重新推算，
                // 因此"启用 2FA 之前签发"的旧 token 永远是 false，扫码会被挡下 —— 不能用缓存标记兜底，
                // 旧版本在未启用 2FA 时写入的标记会残留到 TTL 结束，兜底等于把这条旁路留着。
                if (twoFactorService.IsEnabled(tokenModel.UserId) && !tokenModel.TwoFactorOk)
                {
                    throw new CustomException(ResultCode.LOGIN_ERROR, "该账号已启用双因子认证，请在移动端重新登录后再扫码", false);
                }

                // 单设备登录：扫码登录视为一次新登录，生成新会话ID踢掉旧设备
                tokenModel.SessionId = Guid.NewGuid().ToString("N");
                // 绝对有效期沿用原会话，避免"扫一次码就重置起点"绕过上限；
                // 旧 token 无该值时按"过期时间 - 有效期"反推
                tokenModel.FirstLoginTime ??= tokenModel.ExpireTime.AddMinutes(-AppSettings.Bind("JwtSettings", new JwtSettings()).Expire);
                CacheService.SetUserSession(tokenModel.UserId, tokenModel.SessionId);
                CacheService.SetTwoFactorSessionOk(tokenModel.UserId, tokenModel.SessionId);
                Dictionary<string, object> dict = new()
                {
                    { "state", Convert.ToString(cachedState) },
                    { "deviceId", Convert.ToString(scan.GetValueOrDefault("deviceId")) ?? string.Empty },
                    { "status", "success" },
                    { "token", JwtUtil.GenerateJwtToken(JwtUtil.AddClaims(tokenModel)) }
                };
                CacheService.SetScanLogin(dto.Uuid, dict);

                return SUCCESS(1);
            }
            return ToResponse(ResultCode.FAIL, "二维码已失效");
        }
        #endregion

        /// <summary>
        /// 
        /// </summary>
        /// <param name="dto"></param>
        /// <returns></returns>
        [HttpPost("/checkMobile")]
        [Log(Title = "发送短息", BusinessType = BusinessType.INSERT)]
        [AllowAnonymous]
        public IActionResult CheckMobile([FromBody] PhoneLoginDto dto)
        {
            if (dto == null) { throw new CustomException("请求参数错误"); }
            TenantAuthenticationGuard.EnsureMatchingTenant(dto.TenantId);
            dto.TenantId = TenantAuthenticationGuard.ResolveRequestTenant();
            dto.LoginIP = HttpContextExtension.GetClientUserIp(HttpContext);
            var uid = HttpContext.GetUId();
            //SysConfig sysConfig = sysConfigService.GetSysConfigByKey("sys.account.captchaOnOff");
            //if (!captchaProvider.Validate(dto.Uuid, dto.Code, false))
            //{
            //    return ToResponse(ResultCode.CUSTOM_ERROR, "验证码错误");
            //}
            sysTenantService.CheckTenant(dto.TenantId);
            if (dto.SendType == 0)
            {
                var info = sysUserService.GetFirst(f => f.Phonenumber == dto.PhoneNum) ?? throw new CustomException(ResultCode.CUSTOM_ERROR, "该手机号不存在", false);
                uid = info.UserId;
            }
            if (dto.SendType == 1)
            {
                if (sysUserService.CheckPhoneBind(dto.PhoneNum).Count > 0)
                {
                    return ToResponse(ResultCode.CUSTOM_ERROR, "手机号已绑定其他账号");
                }
            }

            string location = HttpContextExtension.GetIpInfo(dto.LoginIP);

            smsCodeLogService.AddSmscodeLog(new SmsCodeLog()
            {
                Userid = uid,
                PhoneNum = dto.PhoneNum.ParseToLong(),
                SendType = dto.SendType,
                UserIP = dto.LoginIP,
                Location = location,
            });

            return SUCCESS(1);
        }

        /// <summary>
        /// 手机号登录
        /// </summary>
        /// <param name="loginBody">登录对象</param>
        /// <returns></returns>
        [Route("phoneLogin")]
        [HttpPost]
        // 同 /login：请求脱敏后保留便于排障（短信码 phoneCode 会打码），响应含 JWT 与设备凭据不落日志
        [Log(Title = "手机号登录", IsSaveResponseData = false)]
        [AllowAnonymous]
        public IActionResult PhoneLogin([FromBody] PhoneLoginDto loginBody)
        {
            if (loginBody == null) { throw new CustomException("请求参数错误"); }
            TenantAuthenticationGuard.EnsureMatchingTenant(loginBody.TenantId);
            loginBody.TenantId = TenantAuthenticationGuard.ResolveRequestTenant();
            loginBody.LoginIP = HttpContextExtension.GetClientUserIp(HttpContext);

            // 手机号维度同样受登录锁定约束：锁定期间直接拒绝，不再消耗验证码校验
            loginLockService.CheckLockUser(loginBody.PhoneNum);

            if (!CacheService.ConsumePhoneCode(loginBody.PhoneNum, loginBody.PhoneCode))
            {
                // 验证码错误计入失败次数，与密码错误共用同一阈值；放在写日志之前，日志落库异常不影响锁定
                loginLockService.RecordLoginFailure(loginBody.PhoneNum);

                // 短信验证码错误同样是登录失败，必须留痕 —— 此前这条路径完全不写登录日志，
                // 导致"有人拿手机号在刷验证码"在审计里看不到。
                var failClientInfo = HttpContext.GetClientInfo();
                loginAuditService.AddLoginInfo(new SysLogininfor
                {
                    UserName = loginBody.PhoneNum,
                    Ipaddr = loginBody.LoginIP,
                    LoginLocation = HttpContextExtension.GetIpInfo(loginBody.LoginIP),
                    LoginTime = DateTime.Now,
                    AuthType = LoginAuthType.SmsCode,
                    Browser = failClientInfo.ToString(),
                    Os = failClientInfo.OS.ToString(),
                    Status = "1",
                    Msg = "短信验证码错误"
                }, loginBody.TenantId);

                return ToResponse(ResultCode.CUSTOM_ERROR, "短信验证码错误");
            }
            sysTenantService.CheckTenant(loginBody.TenantId);
            var info = sysUserService.GetFirst(f => f.Phonenumber == loginBody.PhoneNum) ?? throw new CustomException(ResultCode.CUSTOM_ERROR, "该手机号不存在", false);
            loginLockService.CheckLockUser(info.UserName);
            string location = HttpContextExtension.GetIpInfo(loginBody.LoginIP);

            // 与账号密码登录共用一个出口，避免手机号登录成为绕过 2FA 的旁路
            return ToLoginResponse(sysLoginService.PhoneLogin(loginBody, info, location));
        }

        /// <summary>
        /// 手机号绑定
        /// </summary>
        /// <param name="loginBody"></param>
        /// <returns></returns>
        [Route("/phoneBind")]
        [HttpPost]
        [ActionPermissionFilter(Permission = "common")]
        [Log(Title = "手机号绑定")]
        public IActionResult PhoneBind([FromBody] PhoneLoginDto loginBody)
        {
            if (loginBody == null) { throw new CustomException("请求参数错误"); }
            loginBody.LoginIP = HttpContextExtension.GetClientUserIp(HttpContext);
            var uid = HttpContext.GetUId();
            if (uid <= 0)
            {
                return ToResponse(ResultCode.DENY, "登录已过期，请重新登录");
            }
            var userName = HttpContext.GetName() ?? uid.ToString();

            // 手机号维度受登录锁定约束：验证码错误计入失败次数，避免无限次尝试绑定验证码
            loginLockService.CheckLockUser(loginBody.PhoneNum);

            // 发短信时的唯一性检查与实际绑定存在时间差，改绑前必须复核，防止并发下手机号被重复绑定
            if (sysUserService.CheckPhoneBind(loginBody.PhoneNum).Any(x => x != uid))
            {
                return ToResponse(ResultCode.CUSTOM_ERROR, "手机号已绑定其他账号");
            }

            if (!CacheService.ConsumePhoneCode(loginBody.PhoneNum, loginBody.PhoneCode))
            {
                loginLockService.RecordLoginFailure(loginBody.PhoneNum);

                var failClientInfo = HttpContext.GetClientInfo();
                loginAuditService.AddLoginInfo(new SysLogininfor
                {
                    UserName = userName,
                    UserId = uid,
                    Ipaddr = loginBody.LoginIP,
                    LoginLocation = HttpContextExtension.GetIpInfo(loginBody.LoginIP),
                    LoginTime = DateTime.Now,
                    AuthType = LoginAuthType.SmsCode,
                    Browser = failClientInfo.ToString(),
                    Os = failClientInfo.OS.ToString(),
                    Status = "1",
                    Msg = "手机号绑定验证码错误"
                });

                return ToResponse(ResultCode.CUSTOM_ERROR, "短信验证码错误");
            }
            var result = sysUserService.ChangePhoneNum(uid, loginBody.PhoneNum);
            if (result > 0)
            {
                loginLockService.ClearLoginFailure(loginBody.PhoneNum);
                logger.Info($"手机号绑定成功：UserId={uid}，PhoneNum={MaskUtil.MaskPhone(loginBody.PhoneNum)}");
            }
            else
            {
                logger.Warn($"手机号绑定失败：UserId={uid}，PhoneNum={MaskUtil.MaskPhone(loginBody.PhoneNum)}");
            }

            return SUCCESS(result);
        }

        /// <summary>
        /// 解锁屏幕
        /// </summary>
        /// <returns></returns>
        [Route("/unlockscreen")]
        [HttpPost]
        [ActionPermissionFilter(Permission = "common")]
        [Log(Title = "解锁屏幕")]
        public IActionResult Unlockscreen([FromBody] LoginBodyDto dto)
        {
            if (dto == null || dto.Password.IsEmpty())
            {
                throw new CustomException("密码不能为空");
            }
            dto.Username = HttpContext.GetName();

            if (dto.Password.Length != 32)
            {
                dto.Password = SecurityHelper.Md5(dto.Password);
            }
            SysUser user = sysUserService.Login(dto);
            if (user == null)
            {
                return ToResponse(ResultCode.CUSTOM_ERROR, "密码错误,请重新输入");
            }
            return SUCCESS(1);
        }
    }
}
