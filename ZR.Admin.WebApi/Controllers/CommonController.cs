using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Localization;
using Microsoft.Extensions.Options;
using MiniExcelLibs;
using ZR.Infrastructure.IPTools;
using ZR.Model.Dto;
using ZR.Model.System;
using Infrastructure.Oss;
using ZR.ServiceCore.Resources;

namespace ZR.Admin.WebApi.Controllers
{
    /// <summary>
    /// 公共模块
    /// </summary>
    [Route("[controller]/[action]")]
    [ApiExplorerSettings(GroupName = "sys")]
    public class CommonController : BaseController
    {
        private OptionsSetting OptionsSetting;
        private NLog.Logger logger = NLog.LogManager.GetCurrentClassLogger();

        private IWebHostEnvironment WebHostEnvironment;
        private ISysFileService SysFileService;
        /// <summary>
        /// 对象存储实现工厂：上传分支按用户所选的 StoreType 取对应实现（2=阿里云 / 6=S3 兼容），
        /// 并用它做"配置是否齐全 / 大小上限"校验，避免直接读某个厂商的配置节。
        /// </summary>
        private readonly IOssProviderFactory _ossProviderFactory;
        private readonly IStringLocalizer<SharedResource> _localizer;

        /// <summary>
        /// 
        /// </summary>
        /// <param name="stringLocalizer"></param>
        /// <param name="options"></param>
        /// <param name="webHostEnvironment"></param>
        /// <param name="fileService"></param>
        /// <param name="ossProviderFactory"></param>
        public CommonController(
            IStringLocalizer<SharedResource> stringLocalizer,
            IOptions<OptionsSetting> options,
            IWebHostEnvironment webHostEnvironment,
            ISysFileService fileService,
            IOssProviderFactory ossProviderFactory)
        {
            WebHostEnvironment = webHostEnvironment;
            SysFileService = fileService;
            OptionsSetting = options.Value;
            _ossProviderFactory = ossProviderFactory;
            _localizer = stringLocalizer;
        }

        /// <summary>
        /// home
        /// </summary>
        /// <returns></returns>
        [Route("/")]
        [HttpGet]
        [AllowAnonymous]
        public IActionResult Index()
        {
            var hello = _localizer["hello"].Value;
            return Ok($"{hello}看到这里页面说明你已经成功启动了本项目:)\n\n" +
                "如果觉得项目有用，打赏作者喝杯咖啡作为奖励\n☛☛http://www.izhaorui.cn/vip\n");
        }

        /// <summary>
        /// 查询IP信息
        /// </summary>
        /// <returns></returns>
        [Route("/ip")]
        [HttpGet]
        [AllowAnonymous]
        public IActionResult IPInfo(string ip)
        {
            if (ip.IsEmpty()) return ToResponse(ResultCode.CUSTOM_ERROR, "IP异常");

            var region = IpTool.GetRegion(ip);
            var ipInfo = IpTool.Search(ip);
            return SUCCESS(new { region, ipInfo });
        }

#if DEBUG
        /// <summary>
        /// 企业消息测试
        /// </summary>
        /// <param name="msg">要发送的消息</param>
        /// <param name="toUser">要发送的人@all所有，xxx单独发送对个人</param>
        /// <returns></returns>
        [Route("/sendMsg")]
        [HttpGet]
        // 用 GET 但会真的发出企业消息：仅管理员可用，演示模式下另由 DemoModeMiddleware 兜底拦截
        [ActionPermissionFilter(Permission = "*:*:*")]
        [Log(Title = "企业消息测试")]
        public IActionResult SendMsg(string msg = "", string toUser = "")
        {
            if (msg.IsEmpty())
            {
                msg = $"""
                    > 发送时间：{DateTime.Now:yyyy-MM-dd HH:mm:ss}
                    > 接收人：{(toUser.IsEmpty() ? "默认配置 SendUser" : toUser)}

                    这是一条**企业微信 Markdown 测试消息**，
                    用于验证 WxNoticeHelper 的配置与连通性。

                    ### 标题与文本
                    普通文本 / **加粗文本**

                    ### 行内代码
                    `SendMsg("标题", "内容")`

                    ### 链接
                    [企业微信开发者中心](https://developer.work.weixin.qq.com/)

                    ### 换行测试
                    第一行
                    第二行

                    ### 颜色标签
                    <font color="info">info 绿色</font>
                    <font color="comment">comment 灰色</font>
                    <font color="warning">warning 橙色</font>

                    > 收到本消息说明配置正确；
                    > 若日志报 errcode=60020，
                    > 请将出口 IP 加入企业可信 IP 白名单。
                    """;
            }
            WxNoticeHelper.SendMsg("消息测试", msg, toUser, WxNoticeHelper.MsgType.markdown);
            return SUCCESS(msg);
        }

#endif

        #region 上传

        /// <summary>
        /// 存储文件
        /// </summary>
        /// <param name="uploadDto">自定义文件名</param>
        /// <param name="file"></param>
        /// <param name="storeType">存储类型：1 本地 / 2 阿里云 / 6 S3 兼容；不传则取配置项 upload.defaultStoreType</param>
        /// <returns></returns>
        [HttpPost]
        [ActionPermissionFilter(Permission = "common")]
        public async Task<IActionResult> UploadFile([FromForm] UploadDto uploadDto, IFormFile file, StoreType? storeType = null)
        {
            // 未显式指定时取配置的默认存储类型（appsettings 的 upload.defaultStoreType）。
            // 好处：把商品图等业务上传统一切到对象存储，只需改这一处配置，不必逐个改前端上传入口。
            //（参数默认值只能是编译期常量，所以用 null 表示"调用方未指定"。）
            var targetStoreType = storeType ?? OptionsSetting.Upload.DefaultStoreType;

            if (file == null) throw new CustomException(ResultCode.PARAM_ERROR, "上传文件不能为空");
            SysFile sysfile = new();
            IFormFile formFile = file;
            string fileExt = Path.GetExtension(formFile.FileName);//文件后缀
            double fileSize = Math.Round(formFile.Length / 1024.0, 2);//文件大小KB

            // 黑名单必须不区分大小写：原先 ".PHP" / ".Js" 能绕过 [".php" / ".js"] 名单（服务层还有一次同类校验兜底）
            if (OptionsSetting.Upload.NotAllowedExt?.Contains(fileExt, StringComparer.OrdinalIgnoreCase) == true)
            {
                return ToResponse(ResultCode.CUSTOM_ERROR, "上传失败，未经允许上传类型");
            }
            if (uploadDto.FileNameType == 1)
            {
                uploadDto.FileName = Path.GetFileNameWithoutExtension(formFile.FileName);
            }
            else if (uploadDto.FileNameType == 3)
            {
                uploadDto.FileName = SysFileService.HashFileName();
            }
            switch (targetStoreType)
            {
                case StoreType.LOCAL:
                    string savePath = Path.Combine(WebHostEnvironment.WebRootPath);
                    if (uploadDto.FileDir.IsEmpty())
                    {
                        uploadDto.FileDir = OptionsSetting.Upload.LocalSavePath;
                    }
                    var isDocker = Environment.GetEnvironmentVariable("DOTNET_RUNNING_IN_CONTAINER")?.Equals("true", StringComparison.OrdinalIgnoreCase) == true;
                    if (uploadDto.FileDir.IsEmpty() && isDocker)
                    {
                        uploadDto.FileDir = "uploads";
                    }
                    sysfile = await SysFileService.SaveFileToLocal(savePath, uploadDto, HttpContext.GetName(), formFile);
                    break;
                case StoreType.REMOTE:
                    break;
                case StoreType.ALIYUN:
                    int AlimaxContentLength = OptionsSetting.ALIYUN_OSS.MaxSize;
                    if (OptionsSetting.ALIYUN_OSS.REGIONID.IsEmpty())
                    {
                        return ToResponse(ResultCode.CUSTOM_ERROR, "配置文件缺失");
                    }
                    if ((fileSize / 1024) > AlimaxContentLength)
                    {
                        return ToResponse(ResultCode.CUSTOM_ERROR, "上传文件过大，不能超过 " + AlimaxContentLength + " MB");
                    }
                    sysfile = new(formFile.FileName, uploadDto.FileName, fileExt, fileSize + "kb", uploadDto.FileDir, HttpContext.GetName())
                    {
                        StoreType = (int)StoreType.ALIYUN,
                        FileType = formFile.ContentType,
                        ClassifyType = uploadDto.ClassifyType,
                        CategoryId = uploadDto.CategoryId,
                    };
                    sysfile = await SysFileService.SaveFileToOss(sysfile, uploadDto, formFile, StoreType.ALIYUN);

                    if (sysfile.Id <= 0) { return ToResponse(ApiResult.Error("oss连接失败")); }
                    break;
                case StoreType.S3:
                    // S3 兼容存储（RustFS / MinIO / Ceph RGW 等）：按存储类型取实现，与上面的阿里云分支各自独立 ——
                    // 前端选「S3 兼容存储」就一定用 S3 客户端，不再受全局 OssProvider 配置影响（避免选择与实现错配）。
                    var s3Provider = _ossProviderFactory.Get(StoreType.S3);
                    if (!s3Provider.IsConfigured)
                    {
                        return ToResponse(ResultCode.CUSTOM_ERROR, $"{s3Provider.ProviderName} 对象存储配置不完整，请检查 appsettings.json 的 S3 配置节");
                    }
                    int s3MaxContentLength = s3Provider.MaxSize;
                    if ((fileSize / 1024) > s3MaxContentLength)
                    {
                        return ToResponse(ResultCode.CUSTOM_ERROR, "上传文件过大，不能超过 " + s3MaxContentLength + " MB");
                    }
                    sysfile = new(formFile.FileName, uploadDto.FileName, fileExt, fileSize + "kb", uploadDto.FileDir, HttpContext.GetName())
                    {
                        StoreType = (int)StoreType.S3,
                        FileType = formFile.ContentType,
                        ClassifyType = uploadDto.ClassifyType,
                        CategoryId = uploadDto.CategoryId,
                    };
                    sysfile = await SysFileService.SaveFileToOss(sysfile, uploadDto, formFile, StoreType.S3);

                    if (sysfile.Id <= 0) { return ToResponse(ApiResult.Error($"{s3Provider.ProviderName} 上传失败，请检查对象存储配置与网络")); }
                    break;
                case StoreType.TENCENT:
                    break;
                case StoreType.QINIU:
                    break;
                default:
                    break;
            }
            return SUCCESS(new
            {
                url = sysfile.AccessUrl,
                fileName = sysfile.FileName,
                fileId = sysfile.Id.ToString()
            });
        }

        #endregion

        /// <summary>
        /// 下载文件
        /// </summary>
        /// <param name="path"></param>
        /// <param name="fileId"></param>
        /// <returns></returns>
        [HttpGet]
        [ActionPermissionFilter(Permission = "common")]
        [Log(Title = "下载文件", IsSaveResponseData = false)]
        public IActionResult DownloadFile(string? path, long fileId = 0)
        {
            var tempPath = path;
            if (fileId > 0)
            {
                var fileInfo = SysFileService.GetById(fileId);
                if (fileInfo != null)
                {
                    tempPath = fileInfo.FileUrl;
                }
            }
            if (string.IsNullOrWhiteSpace(tempPath))
            {
                return ToResponse(ResultCode.PARAM_ERROR, "缺少文件路径");
            }

            // path / fileId 对应的路径可控，必须限制在站点 web 根目录（wwwroot）内：
            // 否则任意登录用户（common 权限即可）用绝对路径或 ../ 就能读走 appsettings.json 里的
            // JWT 密钥、数据库口令，再拿它伪造管理员 token。
            var webRoot = WebHostEnvironment.WebRootPath;
            if (string.IsNullOrWhiteSpace(webRoot))
            {
                return ToResponse(ResultCode.CUSTOM_ERROR, "文件不存在或路径不合法");
            }
            webRoot = Path.GetFullPath(webRoot);

            var candidate = tempPath.Trim();
            // 以 / 或 \ 开头的按站点相对路径处理（原实现只在开发环境拼接，其余环境会当绝对路径去读）
            if (candidate.StartsWith('/') || candidate.StartsWith('\\'))
            {
                candidate = candidate.TrimStart('/', '\\');
            }
            var fullPath = Path.GetFullPath(Path.IsPathRooted(candidate)
                ? candidate
                : Path.Combine(webRoot, candidate));

            // 注意：控制器内 File 是 ControllerBase.File(...) 方法；且本命名空间下有 Controllers.System，
            // 所以判断文件存在必须用 global:: 写全，否则会被解析成 Controllers.System
            if (!FileUtil.IsPathUnder(webRoot, fullPath) || !global::System.IO.File.Exists(fullPath))
            {
                // 越界与不存在共用同一提示，避免回显服务器真实路径结构
                logger.Warn($"文件下载被拒绝：path={tempPath}，user={HttpContext.GetName()}，resolved={fullPath}");
                return ToResponse(ResultCode.CUSTOM_ERROR, "文件不存在或路径不合法");
            }

            string fileName = Path.GetFileName(fullPath);
            return DownFile(fullPath, fileName);
        }

#if DEBUG
        /// <summary>
        /// 初始化种子数据（仅 Debug 编译可见，Release 完全不注册）
        /// </summary>
        /// <param name="clean">是否清空数据</param>
        [HttpGet]
        // 会清库/重建种子数据，绝不能匿名：此前 AllowAnonymous 使过滤器在未登录时整段跳过，
        // 等于 Debug 部署到可访问环境后，任何人都能 GET 一下清库。
        [ActionPermissionFilter(Permission = "*:*:*")]
        [Log(BusinessType = BusinessType.INSERT, Title = "初始化数据")]
        public IActionResult InitSeedData(bool clean = false)
        {
            var path = Path.Combine(WebHostEnvironment.WebRootPath, "data.xlsx");
            SeedDataService seedDataService = new();
            var result = seedDataService.InitSeedData(path, clean);
            Console.ForegroundColor = ConsoleColor.Red;
            foreach (var item in result)
            {
                Console.WriteLine(item);
            }
            Console.ForegroundColor = ConsoleColor.White;
            return SUCCESS(new
            {
                result
            });
        }

        /// <summary>
        /// 更新种子数据（仅 Debug 编译可见，Release 完全不注册）
        /// </summary>
        [HttpGet]
        [ActionPermissionFilter(Permission = "*:*:*")]
        [Log(BusinessType = BusinessType.INSERT, Title = "初始化数据")]
        public IActionResult UpdateSeedData()
        {
            var path = Path.Combine(WebHostEnvironment.WebRootPath, "data.xlsx");
            SeedDataService seedDataService = new();

            var sysNotice = MiniExcel.Query<SysNotice>(path, sheetName: "notice").ToList();
            var result = seedDataService.InitNoticeData(sysNotice);

            var sysMenu = MiniExcel.Query<SysMenu>(path, sheetName: "menu").Where(f => f.MenuId >= 1104).ToList();
            var result5 = seedDataService.InitMenuData(sysMenu);

            return SUCCESS(new
            {
                result,
                result5
            });
        }
#endif
    }
}
