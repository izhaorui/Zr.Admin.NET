using Infrastructure;
using Infrastructure.Attribute;
using Infrastructure.Enums;
using Infrastructure.Model;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Options;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using Infrastructure.Oss;
using ZR.Model;
using ZR.Model.Dto;
using ZR.Model.System;
using ZR.Model.System.Dto;
using ZR.Model.System.Model;
using ZR.Repository;

namespace ZR.ServiceCore.Services
{
    /// <summary>
    /// 文件管理
    /// </summary>
    [AppService(ServiceType = typeof(ISysFileService), ServiceLifetime = LifeTime.Transient)]
    public class SysFileService : BaseService<SysFile>, ISysFileService
    {
        private readonly ISysConfigService SysConfigService;
        /// <summary>
        /// 对象存储实现工厂：上传时按调用方传入的 StoreType 选择实现。
        /// 不用单例 IOssProvider —— 否则会出现"前端选 S3、后端却拿阿里云客户端去传"的错配。
        /// </summary>
        private readonly IOssProviderFactory _ossProviderFactory;
        private OptionsSetting OptionsSetting;

        /// <summary>
        /// 上传安全事件日志（拒绝原因、用户、文件名）。上传被拦是安全信号，必须留痕，
        /// 否则被扫描/被刷时无法回溯是谁在传什么。
        /// </summary>
        private static readonly NLog.Logger logger = NLog.LogManager.GetCurrentClassLogger();

        public SysFileService(ISysConfigService sysConfigService, IOssProviderFactory ossProviderFactory, IOptions<OptionsSetting> options)
        {
            SysConfigService = sysConfigService;
            _ossProviderFactory = ossProviderFactory;
            OptionsSetting = options.Value;
        }

        /// <summary>
        /// 存储本地
        /// </summary>
        /// <param name="rootPath">存储根目录</param>
        /// <param name="formFile">上传的文件流</param>
        /// <param name="clasifyType">分类类型</param>
        /// <param name="userName"></param>
        /// <param name="dto"></param>
        /// <param name="allowedExt">显式白名单（如头像仅允许图片），为空时使用 Upload.AllowedExt</param>
        /// <param name="maxSizeBytes">调用方额外指定的更小单文件上限，0 表示不额外限制</param>
        /// <param name="forceSignatureCheck">是否忽略全局开关强制执行魔数校验</param>
        /// <returns></returns>
        public async Task<SysFile> SaveFileToLocal(string rootPath, UploadDto dto, string userName, string clasifyType, IFormFile formFile, string[] allowedExt = null, long maxSizeBytes = 0, bool forceSignatureCheck = false)
        {
            // FileDir / FileName 都由客户端传入，必须先清洗再拼路径：
            // 否则 fileDir=../../ 或 fileName=..\..\web.config 就能把文件写到 wwwroot 之外，覆盖配置或 DLL。
            var fileDir = FileUtil.SanitizeRelativePath(dto.FileDir);
            // 扩展名只清洗一次，之后的黑名单/白名单/落盘/落库全部用这一个值，
            // 避免"校验用原始扩展名、落盘用清洗后的扩展名"造成 a.png::$DATA 这类绕过。
            // 注意：不能直接 Path.GetExtension(原始文件名)，"evil.html." 在 .NET 下扩展名为空，
            // 会导致黑名单被绕过，必须先用 SanitizeFileName 去掉尾部点与空格。
            string fileExt = GetSafeFileExt(formFile.FileName);
            string realName = FileUtil.SanitizeFileName(formFile.FileName);
            ValidateFileSize(formFile, maxSizeBytes);
            ValidateFileExt(fileExt, allowedExt);
            await ValidateFileSignatureAsync(formFile, fileExt, forceSignatureCheck);
            string fileName = BuildFileName(dto.FileName, fileExt);
            // 最终文件名再校验一次：防止客户端自定义 fileName 夹带未校验的扩展名
            //（如原文件名无扩展名，但 fileName 填 evil.html）。
            ValidateFileExt(GetSafeFileExt(fileName), allowedExt);

            string filePath = GetdirPath(fileDir);
            string finalFilePath = Path.GetFullPath(Path.Combine(rootPath, filePath, fileName));
            var detail = $"{fileDir}/{fileName}";
            ValidateFilePath(rootPath, finalFilePath, detail);
            double fileSize = Math.Round(formFile.Length / 1024.0, 2);

            var targetDir = Path.GetDirectoryName(finalFilePath);
            if (!string.IsNullOrWhiteSpace(targetDir) && !Directory.Exists(targetDir))
            {
                Directory.CreateDirectory(targetDir);
            }

            // 先写临时文件再原子改名：写入中断 / 落库失败不会留下半截文件，
            // File.Move 在目标存在时抛 IOException，因此不会覆盖已有的同名静态文件。
            string tempPath = Path.Combine(targetDir ?? rootPath, HashFileName() + ".tmp");
            try
            {
                await using (var uploadStream = await CreateUploadStreamAsync(formFile, dto.Quality, fileExt))
                await using (var fileStream = new FileStream(tempPath, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, useAsync: true))
                {
                    await uploadStream.CopyToAsync(fileStream, 81920);
                }

                finalFilePath = MoveToUniquePath(tempPath, finalFilePath);
                fileName = Path.GetFileName(finalFilePath);
            }
            catch (CustomException)
            {
                TryDeleteFile(tempPath);
                throw;
            }
            catch (Exception ex)
            {
                TryDeleteFile(tempPath);
                logger.Error(ex, $"文件写入失败：path={finalFilePath}，user={userName}");
                throw new CustomException(ResultCode.FAIL, "文件保存失败，请稍后重试");
            }

            string uploadUrl = OptionsSetting.Upload.UploadUrl;
            string accessPath = string.Concat(filePath.Replace("\\", "/"), "/", fileName);
            Uri baseUri = new(uploadUrl);
            Uri fullUrl = new(baseUri, accessPath);

            SysFile file = new(realName, fileName, fileExt, fileSize + "kb", filePath, userName)
            {
                StoreType = (int)StoreType.LOCAL,
                // MIME 由服务端按扩展名推导，不再直接采信客户端提交的 ContentType
                FileType = GetMimeType(fileExt),
                FileUrl = finalFilePath.Replace("\\", "/"),
                AccessUrl = fullUrl.AbsoluteUri,
                ClassifyType = clasifyType,
                CategoryId = dto.CategoryId,
            };

            try
            {
                file.Id = await InsertFile(file);
            }
            catch
            {
                // 落库失败回收已写入的文件，避免 wwwroot 下堆积无记录的孤儿文件
                TryDeleteFile(finalFilePath);
                throw;
            }

            return file;
        }
        //public async Task<SysFile> SaveFileToLocal(string rootPath, string fileName, string fileDir, string userName, IFormFile formFile)
        //{
        //    return await SaveFileToLocal(rootPath, fileName, fileDir, userName, string.Empty, formFile);
        //}
        public async Task<SysFile> SaveFileToLocal(string rootPath, UploadDto dto, string userName, IFormFile formFile, string[] allowedExt = null, long maxSizeBytes = 0, bool forceSignatureCheck = false)
        {
            return await SaveFileToLocal(rootPath, dto, userName, dto.ClassifyType, formFile, allowedExt, maxSizeBytes, forceSignatureCheck);
        }

        /// <summary>
        /// 上传文件到对象存储(OSS)
        /// </summary>
        /// <param name="file"></param>
        /// <param name="dto"></param>
        /// <param name="formFile"></param>
        /// <param name="storeType">存储类型：决定使用哪个对象存储实现（2=阿里云 / 6=S3 兼容）</param>
        /// <returns></returns>
        public async Task<SysFile> SaveFileToOss(SysFile file, UploadDto dto, IFormFile formFile, StoreType storeType = StoreType.ALIYUN)
        {
            // 按存储类型取实现，与调用方落库的 StoreType 保持一致，
            // 避免"类型记成 S3、实际却用阿里云客户端上传"的错配
            var ossProvider = _ossProviderFactory.Get(storeType);

            // 与本地存储同一套规则：扩展名统一清洗一次，校验、落库、对象 key 全部用这个值
            string fileExt = SanitizeFileExt(string.IsNullOrWhiteSpace(file.FileExt) ? GetSafeFileExt(formFile.FileName) : file.FileExt);
            file.FileExt = fileExt;
            file.RealName = FileUtil.SanitizeFileName(string.IsNullOrWhiteSpace(file.RealName) ? formFile.FileName : file.RealName);
            ValidateFileSize(formFile);
            ValidateFileExt(fileExt);
            await ValidateFileSignatureAsync(formFile, fileExt);
            file.FileName = BuildFileName(file.FileName, fileExt);
            ValidateFileExt(GetSafeFileExt(file.FileName));
            file.StorePath = GetdirPath(file.StorePath);
            // MIME 由服务端按扩展名推导，不再直接采信客户端提交的 ContentType
            file.FileType = GetMimeType(fileExt);

            string finalPath = CombineOssPath(file.StorePath, file.FileName);
            HttpStatusCode statusCode;

            await using (var uploadStream = await CreateUploadStreamAsync(formFile, dto.Quality, fileExt))
            {
                statusCode = await ossProvider.UploadAsync(uploadStream, finalPath);
            }

            if (statusCode != HttpStatusCode.OK) return file;

            file.FileUrl = finalPath;
            file.AccessUrl = ossProvider.GetAccessUrl(finalPath);
            file.Id = await InsertFile(file);

            return file;
        }

        /// <summary>
        /// 获取文件存储目录
        /// </summary>
        /// <param name="storePath"></param>
        /// <param name="byTimeStore">是否按年月日存储</param>
        /// <returns></returns>
        public string GetdirPath(string storePath = "", bool byTimeStore = true)
        {
            string timeDir = byTimeStore ? DateTime.Now.ToString("yyyy/MMdd") : string.Empty;

            // storePath 可能来自客户端（上传 fileDir / sysfile.StorePath），先清洗掉 ../ 与盘符，
            // 保证本地落盘目录和 OSS 对象 key 都只在预期目录下
            storePath = FileUtil.SanitizeRelativePath(storePath);
            if (!string.IsNullOrEmpty(storePath))
            {
                timeDir = string.IsNullOrEmpty(timeDir) ? storePath : Path.Combine(storePath, timeDir);
            }

            if (App.IsTenantEnabled())
            {
                var tenantSeg = SanitizeTenantPathSegment(App.GetCurrentTenantId());
                timeDir = Path.Combine("tenant", tenantSeg, timeDir);
            }

            return timeDir.Replace("\\", "/").Trim('/');
        }

        private static string SanitizeTenantPathSegment(string tenantId)
        {
            var raw = string.IsNullOrWhiteSpace(tenantId) ? App.MainDbConfigId : tenantId.Trim();
            var chars = raw.Select(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' ? c : '_').ToArray();
            var safe = new string(chars);
            return string.IsNullOrEmpty(safe) ? "unknown" : safe;
        }

        private void ValidateFilePath(string rootPath, string finalFilePath, string detail)
        {
            // 只校验最终路径是否仍在存储根目录下：客户端可控的 fileDir/fileName 不能把文件写到 wwwroot 之外
            if (!FileUtil.IsPathUnder(rootPath, finalFilePath))
            {
                throw Reject("文件存储路径不合法", detail);
            }
        }

        public string HashFileName(string str = null)
        {
            if (string.IsNullOrEmpty(str))
            {
                str = Guid.NewGuid().ToString().ToLower();
            }
            return BitConverter.ToString(MD5.HashData(Encoding.Default.GetBytes(str)), 4, 8).Replace("-", "").ToLower();
        }

        public async Task<long> InsertFile(SysFile file)
        {
            // INSERT 不经全局过滤，需手动填入租户ID
            file.TenantId = App.GetCurrentTenantId();
            return await Insertable(file).ExecuteReturnSnowflakeIdAsync();//单条插入返回雪花ID;
        }

        /// <summary>
        /// 修改文件存储表
        /// </summary>
        /// <param name="model"></param>
        /// <returns></returns>
        public int UpdateFile(SysFile model)
        {
            return Update(model, t => new { t.ClassifyType, t.RealName, t.CategoryId }, true);
        }

        private string BuildFileName(string sourceName, string fileExt)
        {
            // 自定义文件名同样来自客户端：清洗掉路径分隔符、非法字符与 HTML/XSS 相关字符，
            // 避免 ..\..\web.config 这类写法，也避免 AccessUrl 里出现可破坏 <img src=""> 的引号/尖括号
            var safeSourceName = SanitizeUploadName(sourceName);
            var safeFileExt = SanitizeFileExt(fileExt);
            var finalName = safeSourceName.IsEmpty() ? HashFileName() : safeSourceName;

            if (!string.IsNullOrWhiteSpace(safeFileExt) &&
                finalName.EndsWith(safeFileExt, StringComparison.OrdinalIgnoreCase))
            {
                return finalName;
            }

            return string.Concat(finalName, safeFileExt);
        }

        /// <summary>
        /// 规范化扩展名：只保留字母、数字与点并以点开头（如 .png），最长 12 位，统一小写。
        /// 扩展名同样来自客户端，不能让 ".png/../../x" 这类值参与拼路径；
        /// 遇到非法字符立即截断（".png::$DATA" → ".png"），否则会被拼成 ".pngDATA" 绕过魔数校验。
        /// </summary>
        private static string SanitizeFileExt(string fileExt)
        {
            if (string.IsNullOrWhiteSpace(fileExt))
            {
                return string.Empty;
            }

            var builder = new StringBuilder();
            foreach (var ch in fileExt.Trim())
            {
                if (char.IsAsciiLetterOrDigit(ch) || ch == '.')
                {
                    builder.Append(ch);
                }
                else
                {
                    break;
                }
            }

            var safe = builder.ToString().Trim('.');
            if (safe.Length == 0)
            {
                return string.Empty;
            }

            safe = "." + safe.ToLowerInvariant();
            return safe.Length > 12 ? safe.Substring(0, 12) : safe;
        }

        /// <summary>
        /// 清洗落盘用的文件名主体：在 <see cref="FileUtil.SanitizeFileName"/> 基础上再做字符白名单，
        /// 只允许 字母/数字（含中文）/点/减号/下划线/圆括号。
        /// 这样做是因为 Linux 下 &lt; &gt; " ' 都是合法文件名字符，会原样出现在拼接出来的 AccessUrl 里，
        /// 前端渲染成 &lt;img src="..."&gt; 时可能破属性形成 XSS。
        /// </summary>
        private static string SanitizeUploadName(string name)
        {
            var safe = FileUtil.SanitizeFileName(name);
            if (safe.Length == 0)
            {
                return string.Empty;
            }

            var builder = new StringBuilder(safe.Length);
            foreach (var ch in safe)
            {
                builder.Append(char.IsLetterOrDigit(ch) || ch is '.' or '-' or '_' or '(' or ')' ? ch : '_');
            }

            var result = builder.ToString().Trim('.', '_', '-');
            // 名字主体被清空（如纯符号）时回退成随机名
            return result.Length == 0 ? string.Empty : result;
        }

        /// <summary>
        /// 单文件大小校验：Upload.MaxSize（MB）。0 或未配置表示不限制（仍受 requestLimitSize 请求体上限约束）。
        /// maxSizeBytes 为调用方额外指定的更小上限（如头像 2MB）。
        /// 原先只有阿里云/S3 分支各查各的 MaxSize，本地存储完全没有单文件上限。
        /// </summary>
        private void ValidateFileSize(IFormFile formFile, long maxSizeBytes = 0)
        {
            var configuredLimit = (OptionsSetting?.Upload?.MaxSize ?? 0) * 1024L * 1024L;
            var limit = configuredLimit;
            if (maxSizeBytes > 0 && (limit <= 0 || maxSizeBytes < limit))
            {
                limit = maxSizeBytes;
            }
            if (limit > 0 && formFile.Length > limit)
            {
                var limitMb = limit / 1024d / 1024d;
                throw Reject($"上传失败，文件不能超过 {limitMb:0.##} MB", $"{formFile.FileName} 长度={formFile.Length}");
            }
        }

        /// <summary>
        /// 代码级强制禁止的扩展名：Web 服务器 / 运行时可能当作脚本执行的后缀（webshell 常用类型），
        /// 以及同源可执行/可渲染的类型。固定写在代码里，不依赖配置——配置漏配、写错或多宿主各自维护时，
        /// 只要有人在 wwwroot（或 nginx 的 uploads 静态目录）下落地 .php 并被 php-fpm 接管就是 RCE；
        /// html/svg/js 等落到 wwwroot 被浏览器当文档打开就是存储型 XSS。
        /// </summary>
        private static readonly HashSet<string> ForbiddenExt = new(StringComparer.OrdinalIgnoreCase)
        {
            ".php", ".php3", ".php4", ".php5", ".php7", ".phtml", ".pht", ".phar",
            ".asp", ".aspx", ".ashx", ".asmx", ".ascx",
            ".jsp", ".jspx", ".jspf",
            ".cgi", ".pl", ".py", ".sh", ".bash", ".so", ".dll",
            ".exe", ".bat", ".cmd", ".com",
            ".jar", ".war",
            ".cshtml", ".razor", ".htaccess", ".htpasswd",
            ".html", ".htm", ".xhtml", ".svg", ".svgz", ".js", ".mjs",
            // XML / XSLT 系列可被浏览器按文档渲染（XHTML 命名空间内可执行脚本），同样禁止落盘到静态目录
            ".xml", ".xsd", ".xsl", ".xslt", ".mhtml"
        };

        /// <summary>
        /// 从原始文件名提取并清洗扩展名：先去掉路径与首尾点/空格，避免 "evil.html." 得到空扩展名绕过黑名单。
        /// </summary>
        public static string GetSafeFileExt(string fileName)
        {
            var safeName = FileUtil.SanitizeFileName(fileName);
            return SanitizeFileExt(Path.GetExtension(safeName));
        }

        /// <summary>
        /// 是否为禁止上传的危险扩展名（不区分大小写）。
        /// </summary>
        public static bool IsForbiddenExt(string fileExt)
        {
            var ext = fileExt?.Trim() ?? string.Empty;
            return ext.Length > 0 && ForbiddenExt.Contains(ext);
        }

        /// <summary>
        /// 扩展名校验：先强制黑名单（代码级），再白名单（显式传入或 Upload.AllowedExt，空则不启用）。
        /// 均不区分大小写（原先 ".php" 拦不住 ".PHP"）。
        /// 放在服务层，让本地 / OSS 两条链路以及所有调用方都受同一规则约束。
        /// </summary>
        private void ValidateFileExt(string fileExt, string[] allowedExt = null)
        {
            var ext = fileExt?.Trim().ToLowerInvariant() ?? string.Empty;

            if (IsForbiddenExt(ext))
            {
                throw Reject($"上传失败，禁止上传可执行文件类型：{ext}", ext);
            }

            // 白名单：显式传入优先，否则取配置；配置为空数组时保持历史行为（只走黑名单）
            var whitelist = allowedExt ?? OptionsSetting?.Upload?.AllowedExt;
            if (whitelist is { Length: > 0 }
                && (ext.Length == 0 || !whitelist.Contains(ext, StringComparer.OrdinalIgnoreCase)))
            {
                throw Reject($"上传失败，不支持的文件类型：{ext}", ext);
            }

            // 无扩展名且未启用白名单：沿用原行为（黑名单无从匹配），不额外阻断
            if (ext.Length == 0)
            {
                return;
            }

            // 配置追加黑名单（固定危险类型已在代码级 ForbiddenExt 中）
            if (IsNotAllowedExt(ext))
            {
                throw Reject($"上传失败，未经允许上传类型：{ext}", ext);
            }
        }

        private bool IsNotAllowedExt(string ext)
        {
            var notAllowedExt = OptionsSetting?.Upload?.NotAllowedExt;
            if (notAllowedExt == null || notAllowedExt.Length == 0)
            {
                return false;
            }

            foreach (var item in notAllowedExt)
            {
                if (string.Equals(item?.Trim(), ext, StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }
            return false;
        }

        /// <summary>
        /// 拒绝上传并留痕：原先所有拒绝都直接 throw，日志里查不到"谁在传什么被拦"，
        /// 被扫描/被探测时完全不可观测。
        /// </summary>
        private CustomException Reject(string message, string detail = "")
        {
            var safeUser = SanitizeForLog(App.UserName);
            var safeDetail = SanitizeForLog(detail);
            logger.Warn($"上传被拒绝：{message}，user={safeUser}，file={safeDetail}");
            return new CustomException(ResultCode.PARAM_ERROR, message);
        }

        private static string SanitizeForLog(string value)
        {
            if (string.IsNullOrEmpty(value))
            {
                return string.Empty;
            }

            var builder = new StringBuilder(value.Length);
            foreach (var ch in value)
            {
                builder.Append(ch is '\r' or '\n' or '\t' ? ' ' : ch);
            }
            return builder.ToString();
        }

        /// <summary>
        /// 图片魔数校验：只拦「HTML/脚本改名成图片」这类最廉价的绕过，Upload.CheckFileSignature=false 可关闭。
        /// force=true 时忽略全局开关强制执行（如头像上传）。非图片类型不做内容校验，避免误伤业务文件。
        /// </summary>
        private async Task ValidateFileSignatureAsync(IFormFile formFile, string fileExt, bool force = false)
        {
            if (!force && OptionsSetting?.Upload?.CheckFileSignature != true)
            {
                return;
            }

            var ext = fileExt?.ToLowerInvariant() ?? string.Empty;
            var head = await ReadHeadAsync(formFile, 12);
            if (head.Length == 0)
            {
                throw Reject("上传失败，文件内容为空", ext);
            }

            var match = ext switch
            {
                ".png" => head.Length >= 4 && head[0] == 0x89 && head[1] == 0x50 && head[2] == 0x4E && head[3] == 0x47,
                ".jpg" or ".jpeg" => head.Length >= 3 && head[0] == 0xFF && head[1] == 0xD8 && head[2] == 0xFF,
                ".gif" => head.Length >= 4 && head[0] == 'G' && head[1] == 'I' && head[2] == 'F' && head[3] == '8',
                ".bmp" => head.Length >= 2 && head[0] == 'B' && head[1] == 'M',
                ".webp" => head.Length >= 12 && head[0] == 'R' && head[1] == 'I' && head[2] == 'F' && head[3] == 'F'
                           && head[8] == 'W' && head[9] == 'E' && head[10] == 'B' && head[11] == 'P',
                _ => true
            };

            if (!match)
            {
                throw Reject($"上传失败，文件内容与扩展名（{ext}）不符", $"{ext} 长度={head.Length}");
            }
        }

        /// <summary>
        /// 读取文件头若干字节；文件短于 length 时返回实际读到的内容。
        /// </summary>
        private static async Task<byte[]> ReadHeadAsync(IFormFile formFile, int length)
        {
            var buffer = new byte[length];
            var read = 0;
            await using var stream = formFile.OpenReadStream();
            while (read < length)
            {
                var n = await stream.ReadAsync(buffer.AsMemory(read, length - read));
                if (n == 0)
                {
                    break;
                }
                read += n;
            }
            return read == length ? buffer : buffer[..read];
        }

        /// <summary>
        /// 把临时文件改名为目标文件名；目标已存在时自动改为 name(1).ext、name(2).ext……
        /// File.Move 在目标存在时会抛 IOException，因此不可能覆盖既有文件（含 wwwroot 下的静态资源）。
        /// </summary>
        private static string MoveToUniquePath(string tempPath, string targetPath)
        {
            var dir = Path.GetDirectoryName(targetPath) ?? string.Empty;
            var name = Path.GetFileNameWithoutExtension(targetPath);
            var ext = Path.GetExtension(targetPath);
            var candidate = targetPath;

            for (var i = 1; i <= 20; i++)
            {
                try
                {
                    File.Move(tempPath, candidate);
                    return candidate;
                }
                catch (IOException) when (File.Exists(candidate))
                {
                    candidate = Path.Combine(dir, $"{name}({i}){ext}");
                }
            }

            throw new CustomException(ResultCode.FAIL, "上传失败，同名文件过多，请稍后重试");
        }

        private static void TryDeleteFile(string path)
        {
            try
            {
                if (!string.IsNullOrWhiteSpace(path) && File.Exists(path))
                {
                    File.Delete(path);
                }
            }
            catch (Exception ex)
            {
                logger.Warn(ex, $"清理上传残留文件失败：path={path}");
            }
        }

        /// <summary>
        /// 扩展名 → MIME：服务端按扩展名推导，不采信客户端 ContentType（避免 .png 被声明成 text/html）。
        /// </summary>
        private static string GetMimeType(string fileExt) => fileExt?.ToLowerInvariant() switch
        {
            ".png" => "image/png",
            ".jpg" or ".jpeg" => "image/jpeg",
            ".gif" => "image/gif",
            ".bmp" => "image/bmp",
            ".webp" => "image/webp",
            ".pdf" => "application/pdf",
            ".txt" => "text/plain",
            ".csv" => "text/csv",
            ".doc" => "application/msword",
            ".docx" => "application/vnd.openxmlformats-officedocument.wordprocessingml.document",
            ".xls" => "application/vnd.ms-excel",
            ".xlsx" => "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
            ".ppt" => "application/vnd.ms-powerpoint",
            ".pptx" => "application/vnd.openxmlformats-officedocument.presentationml.presentation",
            ".zip" => "application/zip",
            ".rar" => "application/vnd.rar",
            ".7z" => "application/x-7z-compressed",
            ".mp4" => "video/mp4",
            ".mov" => "video/quicktime",
            ".avi" => "video/x-msvideo",
            ".mp3" => "audio/mpeg",
            ".wav" => "audio/wav",
            ".json" => "application/json",
            _ => "application/octet-stream"
        };

        /// <summary>
        /// 上传流：直接返回原始文件流。
        /// </summary>
        /// <remarks>
        /// 图片压缩能力已移除（SkiaSharp 的 native 依赖在发布包里占比过大，与收益不成正比）。
        /// quality / fileExt 参数保留是为了不改动两条上传链路的调用签名：
        /// 前端仍可传 Quality，但服务端不再据此转码，文件按原始字节落盘/上云。
        /// </remarks>
        private Task<Stream> CreateUploadStreamAsync(IFormFile formFile, int quality, string fileExt)
        {
            return Task.FromResult(formFile.OpenReadStream());
        }

        private static string CombineOssPath(params string[] segments)
        {
            return string.Join("/",
                segments
                    .Where(s => !string.IsNullOrWhiteSpace(s))
                    .Select(s => s.Trim().Trim('/', '\\')));
        }

        public PagedInfo<SysFileDto> GetSysFiles(SysFileQueryDto parm)
        {
            var predicate = Expressionable.Create<SysFile>();

            predicate = predicate.AndIF(parm.BeginCreate_time != null, it => it.Create_time >= parm.BeginCreate_time);
            predicate = predicate.AndIF(parm.EndCreate_time != null, it => it.Create_time <= parm.EndCreate_time);
            predicate = predicate.AndIF(parm.StoreType != null, it => it.StoreType == parm.StoreType);
            predicate = predicate.AndIF(parm.FileId != null, it => it.Id == parm.FileId);
            predicate = predicate.AndIF(parm.ClassifyType != null, it => it.ClassifyType == parm.ClassifyType);
            predicate = predicate.AndIF(parm.CategoryId > 0, it => it.CategoryId == parm.CategoryId);
            predicate = predicate.AndIF(parm.CategoryId == -1, it => it.CategoryId == 0);
            predicate = predicate.AndIF(parm.RealName.IsNotEmpty(), it => it.RealName.Contains(parm.RealName));

            var query = Queryable()
                .LeftJoin<SysFileGroup>((it, g) => it.CategoryId == g.GroupId)
                .Where(predicate.ToExpression())
                .OrderBy(it => it.Id, OrderByType.Desc)
                .Select((it, g) => new SysFileDto
                {
                    GroupName = g.GroupName,
                }, true);

            return query.ToPage(parm);
        }
    }
}
