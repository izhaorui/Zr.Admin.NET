using System;
using System.IO;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Xunit;
using ZR.ServiceCore.Email;

namespace ZR.Tests;

public class EmailAttachmentResolverTests : IDisposable
{
	private sealed class FakeWebHostEnvironment : IWebHostEnvironment, IHostEnvironment
	{
		public string ApplicationName { get; set; } = "ZR.Tests";

		public IFileProvider WebRootFileProvider { get; set; } = new NullFileProvider();

		public string WebRootPath { get; set; }

		public string EnvironmentName { get; set; } = "Development";

		public string ContentRootPath { get; set; }

		public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
	}

	private readonly string root;

	private readonly string webRoot;

	public EmailAttachmentResolverTests()
	{
		root = Path.Combine(Path.GetTempPath(), "zr-email-attach-" + Guid.NewGuid().ToString("N"));
		webRoot = Path.Combine(root, "wwwroot");
		Directory.CreateDirectory(Path.Combine(webRoot, "email"));
		File.WriteAllText(Path.Combine(webRoot, "email", "a.txt"), "hello");
	}

	public void Dispose()
	{
		try
		{
			if (Directory.Exists(root))
			{
				Directory.Delete(root, recursive: true);
			}
		}
		catch
		{
		}
	}

	[Fact]
	public void 上传目录内的相对路径_应通过()
	{
		EmailAttachmentResolver emailAttachmentResolver = CreateResolver(webRoot);
		Assert.True(emailAttachmentResolver.TryResolve("/email/a.txt", out var fullPath, out var _));
		Assert.Equal(Path.GetFullPath(Path.Combine(webRoot, "email", "a.txt")), fullPath);
	}

	[Fact]
	public void 上传目录内的访问URL_应通过()
	{
		EmailAttachmentResolver emailAttachmentResolver = CreateResolver(webRoot);
		Assert.True(emailAttachmentResolver.TryResolve("http://localhost:8888/email/a.txt", out var _, out var _));
	}

	[Fact]
	public void 上级目录穿越_应拒绝()
	{
		File.WriteAllText(Path.Combine(root, "secret.txt"), "secret");
		EmailAttachmentResolver emailAttachmentResolver = CreateResolver(webRoot);
		Assert.False(emailAttachmentResolver.TryResolve("/email/../secret.txt", out var _, out var error));
		Assert.Contains("上级目录", error);
	}

	[Fact]
	public void 服务器绝对路径_应拒绝()
	{
		EmailAttachmentResolver emailAttachmentResolver = CreateResolver(webRoot);
		string fullPath;
		if (OperatingSystem.IsWindows())
		{
			Assert.False(emailAttachmentResolver.TryResolve("C:\\Windows\\win.ini", out fullPath, out var error));
			Assert.Contains("绝对路径", error);
		}
		else
		{
			Assert.False(emailAttachmentResolver.TryResolve("/etc/passwd", out fullPath, out var _));
		}
	}

	[Fact]
	public void 父目录软链指向根外_应拒绝()
	{
		EmailAttachmentResolver emailAttachmentResolver = CreateResolver(webRoot);
		string text = Path.Combine(root, "outside");
		Directory.CreateDirectory(text);
		File.WriteAllText(Path.Combine(text, "secret.txt"), "secret");
		string linkPath = Path.Combine(webRoot, "leak");
		if (TryCreateDirectoryLink(linkPath, text))
		{
			Assert.False(emailAttachmentResolver.TryResolve("/leak/secret.txt", out var _, out var error));
			Assert.Contains("上传目录", error);
		}
	}

	[Fact]
	public void 根目录本身是软链_内部文件应通过()
	{
		string text = Path.Combine(root, "realwwwroot");
		Directory.CreateDirectory(Path.Combine(text, "email"));
		File.WriteAllText(Path.Combine(text, "email", "b.txt"), "hello");
		string text2 = Path.Combine(root, "linkwwwroot");
		if (TryCreateDirectoryLink(text2, text))
		{
			EmailAttachmentResolver emailAttachmentResolver = CreateResolver(text2);
			Assert.True(emailAttachmentResolver.TryResolve("/email/b.txt", out var fullPath, out var _));
			Assert.Equal(Path.GetFullPath(Path.Combine(text, "email", "b.txt")), fullPath);
		}
	}

	private static EmailAttachmentResolver CreateResolver(string webRootPath)
	{
		return new EmailAttachmentResolver(new FakeWebHostEnvironment
		{
			WebRootPath = webRootPath,
			ContentRootPath = Path.GetDirectoryName(webRootPath)
		});
	}

	private static bool TryCreateDirectoryLink(string linkPath, string targetPath)
	{
		try
		{
			Directory.CreateSymbolicLink(linkPath, targetPath);
			return true;
		}
		catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is PlatformNotSupportedException)
		{
			return false;
		}
	}
}
