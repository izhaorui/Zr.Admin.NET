using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Xunit;
using ZR.Workflow.Helper;

namespace ZR.Tests;

[Collection("WfTests")]
public class WfAttachmentTests
{
	private static readonly string FormItems = "[\n            {\"field\":\"title\",\"label\":\"标题\",\"type\":\"input\"},\n            {\"field\":\"status\",\"label\":\"状态\",\"type\":\"select\",\"dictType\":\"sys_status\"},\n            {\"field\":\"photo\",\"label\":\"照片\",\"type\":\"image\"},\n            {\"field\":\"contract\",\"label\":\"合同\",\"type\":\"file\"}\n        ]";

	private static readonly string FormContent = "{\n            \"title\":\"测试申请\",\n            \"status\":\"1\",\n            \"photo\":\"https://cdn.example.com/a.jpg,https://cdn.example.com/b.png\",\n            \"contract\":\"https://cdn.example.com/c.pdf\"\n        }";

	[Fact]
	public void ExtractAttachmentFields_仅提取image与file字段_忽略普通字段()
	{
		List<WfFormTextHelper.AttachmentFieldInfo> list = WfFormTextHelper.ExtractAttachmentFields(FormContent, FormItems);
		Assert.Equal(2, list.Count);
		Assert.Contains((IEnumerable<WfFormTextHelper.AttachmentFieldInfo>)list, (Predicate<WfFormTextHelper.AttachmentFieldInfo>)((WfFormTextHelper.AttachmentFieldInfo f) => f.Field == "photo" && f.Type == "image"));
		Assert.Contains((IEnumerable<WfFormTextHelper.AttachmentFieldInfo>)list, (Predicate<WfFormTextHelper.AttachmentFieldInfo>)((WfFormTextHelper.AttachmentFieldInfo f) => f.Field == "contract" && f.Type == "file"));
		Assert.DoesNotContain((IEnumerable<WfFormTextHelper.AttachmentFieldInfo>)list, (Predicate<WfFormTextHelper.AttachmentFieldInfo>)((WfFormTextHelper.AttachmentFieldInfo f) => f.Field == "title"));
		Assert.DoesNotContain((IEnumerable<WfFormTextHelper.AttachmentFieldInfo>)list, (Predicate<WfFormTextHelper.AttachmentFieldInfo>)((WfFormTextHelper.AttachmentFieldInfo f) => f.Field == "status"));
		WfFormTextHelper.AttachmentFieldInfo attachmentFieldInfo = list.First((WfFormTextHelper.AttachmentFieldInfo f) => f.Field == "photo");
		Assert.Equal(2, attachmentFieldInfo.Urls.Count);
		Assert.Contains("https://cdn.example.com/a.jpg", (IEnumerable<string>)attachmentFieldInfo.Urls);
		Assert.Contains("https://cdn.example.com/b.png", (IEnumerable<string>)attachmentFieldInfo.Urls);
	}

	[Fact]
	public async Task ParseAsync_image仅占位不抽文本_file生成条目()
	{
		List<WfAttachmentParser.AttachmentParseItem> items = await WfAttachmentParser.ParseAsync(FormContent, FormItems);
		Assert.Equal(3, items.Count);
		List<WfAttachmentParser.AttachmentParseItem> images = items.Where((WfAttachmentParser.AttachmentParseItem i) => WfAttachmentParser.IsImage(i)).ToList();
		Assert.Equal(2, images.Count);
		foreach (WfAttachmentParser.AttachmentParseItem img in images)
		{
			Assert.Equal("image", img.FileType);
			Assert.Null(img.Text);
			Assert.Equal("{}", img.Fields);
			Assert.False(string.IsNullOrEmpty(img.FileName));
		}
		WfAttachmentParser.AttachmentParseItem file = items.First((WfAttachmentParser.AttachmentParseItem i) => i.FileType == "file");
		Assert.Equal("https://cdn.example.com/c.pdf", file.Url);
		Assert.Equal("c.pdf", file.FileName);
		Assert.Null(file.Text);
	}

	[Fact]
	public async Task ParseAsync_无附件字段_返回空列表()
	{
		string plain = "{\"title\":\"x\",\"status\":\"1\"}";
		Assert.Empty(await WfAttachmentParser.ParseAsync(plain, FormItems));
	}

	[Fact]
	public async Task ParseAsync_formContent为空_返回空列表()
	{
		Assert.Empty(await WfAttachmentParser.ParseAsync("", FormItems));
		Assert.Empty(await WfAttachmentParser.ParseAsync(null, FormItems));
	}

	[Fact]
	public void TranslateToText_字典字段直接显示原始值_不做翻译()
	{
		string actualString = WfFormTextHelper.TranslateToText(FormContent, FormItems);
		Assert.Contains("标题：测试申请", actualString);
		Assert.Contains("状态：1", actualString);
		Assert.Contains("照片：https://cdn.example.com/a.jpg,https://cdn.example.com/b.png", actualString);
		Assert.Contains("合同：https://cdn.example.com/c.pdf", actualString);
	}

	[Fact]
	public void TranslateToText_formContent为空_返回null()
	{
		Assert.Null(WfFormTextHelper.TranslateToText("", FormItems));
		Assert.Null(WfFormTextHelper.TranslateToText(null, FormItems));
	}

	[Fact]
	public void TranslateToText_formContent非法JSON_回退原样()
	{
		string text = "not-a-json";
		Assert.Equal(text, WfFormTextHelper.TranslateToText(text, FormItems));
	}

	[Fact]
	public void FileNameOf_从URL提取文件名()
	{
		Assert.Equal("a.jpg", WfFormTextHelper.FileNameOf("https://cdn.example.com/path/a.jpg?token=1"));
		Assert.Equal("doc.pdf", WfFormTextHelper.FileNameOf("http://x.com/doc.pdf"));
		Assert.Equal("weird", WfFormTextHelper.FileNameOf("weird"));
	}

	[Fact]
	public void IsUrlAllowed_拒绝内网与白名单外主机()
	{
		Assert.False(WfAttachmentHelper.IsUrlAllowed("http://localhost/a.jpg"));
		Assert.False(WfAttachmentHelper.IsUrlAllowed("http://127.0.0.1/a.jpg"));
		Assert.False(WfAttachmentHelper.IsUrlAllowed("http://192.168.1.1/a.jpg"));
		Assert.False(WfAttachmentHelper.IsUrlAllowed("ftp://cdn.example.com/a.jpg"));
		Assert.False(WfAttachmentHelper.IsUrlAllowed("https://other.com/a.jpg"));
	}

	[Fact]
	public void SerializeDeserialize_往返一致()
	{
		List<WfAttachmentParser.AttachmentParseItem> items = new List<WfAttachmentParser.AttachmentParseItem>
		{
			new WfAttachmentParser.AttachmentParseItem
			{
				Url = "https://cdn.example.com/a.jpg",
				FileName = "a.jpg",
				FileType = "image",
				Text = null,
				Metadata = "",
				Fields = "{}"
			}
		};
		string json = WfAttachmentParser.Serialize(items);
		List<WfAttachmentParser.AttachmentParseItem> list = WfAttachmentParser.Deserialize(json);
		Assert.Single(list);
		Assert.Equal("https://cdn.example.com/a.jpg", list[0].Url);
		Assert.Equal("image", list[0].FileType);
		Assert.Null(list[0].Text);
		Assert.Equal("{}", list[0].Fields);
	}

	[Fact]
	public void Deserialize_非法JSON_返回空列表()
	{
		Assert.Empty(WfAttachmentParser.Deserialize("not-json"));
		Assert.Empty(WfAttachmentParser.Deserialize(""));
		Assert.Empty(WfAttachmentParser.Deserialize(null));
	}
}
