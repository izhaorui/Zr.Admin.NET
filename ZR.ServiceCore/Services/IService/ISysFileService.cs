using Infrastructure.Enums;
using Microsoft.AspNetCore.Http;
using Infrastructure.Oss;
using ZR.Model;
using ZR.Model.Dto;
using ZR.Model.System;
using ZR.Model.System.Dto;

namespace ZR.ServiceCore.Services
{
    public interface ISysFileService : IBaseService<SysFile>
    {
        PagedInfo<SysFileDto> GetSysFiles(SysFileQueryDto parm);

        Task<long> InsertFile(SysFile file);

        /// <summary>
        /// 上传文件到本地
        /// </summary>
        /// <param name="formFile"></param>
        /// <param name="rootPath"></param>
        /// <param name="userName"></param>
        /// <param name="dto"></param>
        /// <param name="allowedExt">显式白名单（如头像仅允许图片），为空时使用 Upload.AllowedExt</param>
        /// <param name="maxSizeBytes">调用方额外指定的更小单文件上限，0 表示不额外限制</param>
        /// <param name="forceSignatureCheck">是否忽略全局开关强制执行魔数校验</param>
        /// <returns>文件对象</returns>
        Task<SysFile> SaveFileToLocal(string rootPath, UploadDto dto, string userName, IFormFile formFile, string[] allowedExt = null, long maxSizeBytes = 0, bool forceSignatureCheck = false);
        
        /// <summary>
        /// 上传文件到对象存储(OSS)
        /// </summary>
        /// <param name="file"></param>
        /// <param name="dto"></param>
        /// <param name="formFile"></param>
        /// <param name="storeType">存储类型：决定使用哪个对象存储实现（2=阿里云 / 6=S3 兼容），默认阿里云</param>
        /// <returns></returns>
        Task<SysFile> SaveFileToOss(SysFile file, UploadDto dto, IFormFile formFile, StoreType storeType = StoreType.ALIYUN);
        
        /// <summary>
        /// 按时间来创建文件夹
        /// </summary>
        /// <param name="path"></param>
        /// <param name="byTimeStore"></param>
        /// <returns>eg: 2020/11/3</returns>
        string GetdirPath(string path = "", bool byTimeStore = true);

        /// <summary>
        /// 取文件名的MD5值(16位)
        /// </summary>
        /// <param name="str">文件名，不包括扩展名</param>
        /// <returns></returns>
        string HashFileName(string str = null);

        int UpdateFile(SysFile parm);
    }
}
