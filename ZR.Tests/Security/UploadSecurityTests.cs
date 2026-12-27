using System.Text;
using Infrastructure.Controllers;
using Microsoft.AspNetCore.Http;
using Xunit;
using ZR.ServiceCore.Services;

namespace ZR.Tests;

public class UploadSecurityTests
{
    [Theory]
    [InlineData("evil.html.", ".html")]
    [InlineData("evil.php. ", ".php")]
    [InlineData("evil.HTML", ".html")]
    [InlineData("a.php::$DATA", ".php")]
    [InlineData("C:\\temp\\x.svg.", ".svg")]
    [InlineData("noext", "")]
    public void 扩展名清洗_尾部点号不能绕过黑名单(string fileName, string expected)
    {
        var ext = SysFileService.GetSafeFileExt(fileName);

        Assert.Equal(expected, ext);
        if (expected is ".html" or ".php" or ".svg")
        {
            Assert.True(SysFileService.IsForbiddenExt(ext));
        }
    }

    [Theory]
    [InlineData(".xml")]
    [InlineData(".xsd")]
    [InlineData(".xsl")]
    [InlineData(".xslt")]
    [InlineData(".mhtml")]
    public void XML系列扩展名被禁止(string ext)
    {
        Assert.True(SysFileService.IsForbiddenExt(ext));
    }

    [Fact]
    public void 导入文件_扩展名不在白名单被拒绝()
    {
        using var stream = new MemoryStream(Encoding.UTF8.GetBytes("hello"));
        var file = new FormFile(stream, 0, stream.Length, "file", "test.txt");

        var error = TestImportController.Validate(file);

        Assert.NotNull(error);
        Assert.Contains("仅支持导入", error);
    }

    [Fact]
    public void 导入文件_伪造xlsx扩展名被魔数校验拒绝()
    {
        using var stream = new MemoryStream(Encoding.UTF8.GetBytes("not a zip"));
        var file = new FormFile(stream, 0, stream.Length, "file", "fake.xlsx");

        var error = TestImportController.Validate(file);

        Assert.Equal("文件内容与扩展名不符", error);
    }

    [Fact]
    public void 导入文件_合法xlsx文件头通过校验()
    {
        using var stream = new MemoryStream(new byte[] { 0x50, 0x4B, 0x03, 0x04, 0x00, 0x00 });
        var file = new FormFile(stream, 0, stream.Length, "file", "ok.xlsx");

        Assert.Null(TestImportController.Validate(file));
    }

    [Fact]
    public void 导入行数_超过上限返回失败()
    {
        var rows = Enumerable.Range(0, TestImportController.MaxRows + 1);

        Assert.False(TestImportController.TryRead(rows, out var result));
        Assert.Null(result);
    }

    [Fact]
    public void 导入行数_未超过上限正常返回()
    {
        var rows = Enumerable.Range(0, TestImportController.MaxRows);

        Assert.True(TestImportController.TryRead(rows, out var result));
        Assert.Equal(TestImportController.MaxRows, result.Count);
    }

    private sealed class TestImportController : BaseController
    {
        public static int MaxRows => ImportMaxRows;

        public static string Validate(IFormFile file) => ValidateImportFile(file);

        public static bool TryRead<T>(IEnumerable<T> rows, out List<T> result) => TryReadImportRows(rows, out result);
    }
}
