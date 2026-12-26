using System.Collections.Generic;
using Xunit;
using ZR.Infrastructure.AI;

namespace ZR.Tests;

public class AiPromptRenderTests
{
	private static Dictionary<string, string> Vars(params (string Key, string Value)[] items)
	{
		Dictionary<string, string> dictionary = new Dictionary<string, string>();
		for (int i = 0; i < items.Length; i++)
		{
			(string Key, string Value) tuple = items[i];
			string item = tuple.Key;
			string item2 = tuple.Value;
			dictionary[item] = item2;
		}
		return dictionary;
	}

	[Fact]
	public void 单个占位符_被替换为变量值()
	{
		string actual = PromptLoader.Render("当前系统时间：{{now}}", Vars(("now", "2026-10-11 09:30")));
		Assert.Equal("当前系统时间：2026-10-11 09:30", actual);
	}

	[Fact]
	public void 多个占位符与重复占位符_全部替换()
	{
		string actual = PromptLoader.Render("用户{{userId}}在{{now}}提问，{{userId}}需鉴权", Vars(("now", "T"), ("userId", "7")));
		Assert.Equal("用户7在T提问，7需鉴权", actual);
	}

	[Fact]
	public void 点名缺失的变量_也提供时_渲染后无残留()
	{
		string text = PromptLoader.Render("{{now}}/{{userId}}", Vars(("now", "T"), ("userId", "1")));
		Assert.Empty(PromptLoader.FindUnresolvedPlaceholders(text));
	}

	[Fact]
	public void 未提供变量_占位符原样保留不被清除()
	{
		string actual = PromptLoader.Render("用户{{userId}}在{{now}}提问", Vars(("now", "T")));
		Assert.Equal("用户{{userId}}在T提问", actual);
	}

	[Fact]
	public void 变量值里的占位符形态_不会被二次替换()
	{
		string actual = PromptLoader.Render("正文：{{userInput}}，时间：{{now}}", Vars(("userInput", "我把 {{now}} 写进了输入"), ("now", "T")));
		Assert.Equal("正文：我把 {{now}} 写进了输入，时间：T", actual);
	}

	[Fact]
	public void 变量值含正则特殊字符_按字面替换()
	{
		string actual = PromptLoader.Render("金额：{{amount}}", Vars(("amount", "$1 ${x} \\d")));
		Assert.Equal("金额：$1 ${x} \\d", actual);
	}

	[Fact]
	public void 占位符名两侧空格_按名字匹配替换()
	{
		string actual = PromptLoader.Render("时间：{{ now }}", Vars(("now", "T")));
		Assert.Equal("时间：T", actual);
	}

	[Fact]
	public void 占位符名大小写敏感_不匹配则原样保留()
	{
		string actual = PromptLoader.Render("时间：{{NOW}}", Vars(("now", "T")));
		Assert.Equal("时间：{{NOW}}", actual);
	}

	[Theory]
	[InlineData(null)]
	[InlineData(new object[] { "" })]
	public void 文本为空_原样返回(string text)
	{
		Assert.Equal(text, PromptLoader.Render(text, Vars(("now", "T"))));
	}

	[Fact]
	public void 变量表为null_文本原样返回()
	{
		Assert.Equal("时间：{{now}}", PromptLoader.Render("时间：{{now}}", null));
	}

	[Fact]
	public void 文本无占位符_原样返回()
	{
		string actual = PromptLoader.Render("你是一个助手。", Vars(("now", "T")));
		Assert.Equal("你是一个助手。", actual);
	}

	[Fact]
	public void 检测残留_去重且保持出现顺序()
	{
		IReadOnlyList<string> actual = PromptLoader.FindUnresolvedPlaceholders("{{b}} {{a}} {{b}} {{c}}");
		Assert.Equal(new string[3] { "b", "a", "c" }, actual);
	}

	[Fact]
	public void 检测残留_忽略空名字()
	{
		Assert.Empty(PromptLoader.FindUnresolvedPlaceholders("{{ }}"));
	}

	[Theory]
	[InlineData(null)]
	[InlineData(new object[] { "" })]
	public void 检测残留_空文本返回空列表(string text)
	{
		Assert.Empty(PromptLoader.FindUnresolvedPlaceholders(text));
	}

	[Fact]
	public void 检测残留_单花括号与格式串不算占位符()
	{
		IReadOnlyList<string> actual = PromptLoader.FindUnresolvedPlaceholders("保留 {0}、{name}、%s、{{var}}");
		Assert.Equal(new string[1] { "var" }, actual);
	}

	[Fact]
	public void 检测残留_嵌套花括号仍能识别内层占位符()
	{
		Assert.Equal(new string[1] { "a" }, PromptLoader.FindUnresolvedPlaceholders("{{{a}}}"));
	}
}
