using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Reflection;
using System.Text;
using System.Text.Json;
using Xunit;
using ZR.Infrastructure.AI;

namespace ZR.Tests;

public class AiSseParserTests
{
	private static readonly MethodInfo PushSseLineMethod = typeof(AiLlmClient).GetMethod("PushSseLine", BindingFlags.Static | BindingFlags.NonPublic);

	private static readonly MethodInfo FlushSseEventMethod = typeof(AiLlmClient).GetMethod("FlushSseEvent", BindingFlags.Static | BindingFlags.NonPublic);

	private static readonly MethodInfo TryParseCompleteJsonMethod = typeof(AiLlmClient).GetMethod("TryParseCompleteJson", BindingFlags.Static | BindingFlags.NonPublic);

	private static readonly MethodInfo TakeSseLineMethod = typeof(AiLlmClient).GetMethod("TakeSseLine", BindingFlags.Static | BindingFlags.NonPublic);

	private static readonly Type SseEventType = typeof(AiLlmClient).GetNestedType("SseEvent", BindingFlags.NonPublic);

	private static readonly PropertyInfo SseEventRawProperty = SseEventType.GetProperty("Raw");

	private static readonly int MaxSseLineChars = (int)typeof(AiLlmClient).GetField("MaxSseLineChars", BindingFlags.Static | BindingFlags.NonPublic).GetRawConstantValue();

	private static readonly int MaxSseEventChars = (int)typeof(AiLlmClient).GetField("MaxSseEventChars", BindingFlags.Static | BindingFlags.NonPublic).GetRawConstantValue();

	private static IList NewCompleted()
	{
		return (IList)Activator.CreateInstance(typeof(List<>).MakeGenericType(SseEventType));
	}

	private static List<string> Raws(IList completed)
	{
		return (from object e in completed
			select (string)SseEventRawProperty.GetValue(e)).ToList();
	}

	private static void Push(string line, StringBuilder eventData, IList completed)
	{
		try
		{
			PushSseLineMethod.Invoke(null, new object[3] { line, eventData, completed });
		}
		catch (TargetInvocationException ex) when (ex.InnerException != null)
		{
			throw ex.InnerException;
		}
	}

	private static void Flush(StringBuilder eventData, IList completed)
	{
		FlushSseEventMethod.Invoke(null, new object[2] { eventData, completed });
	}

	private static List<string> FeedAll(params string[] lines)
	{
		StringBuilder eventData = new StringBuilder();
		IList completed = NewCompleted();
		foreach (string line in lines)
		{
			Push(line, eventData, completed);
		}
		Flush(eventData, completed);
		return Raws(completed);
	}

	[Fact]
	public void 单行完整事件_应立即产出且缓冲清空()
	{
		StringBuilder stringBuilder = new StringBuilder();
		IList list = NewCompleted();
		Push("data: {\"choices\":[{\"delta\":{\"content\":\"hi\"}}]}", stringBuilder, list);
		Assert.Single(list);
		Assert.Equal("{\"choices\":[{\"delta\":{\"content\":\"hi\"}}]}", Raws(list)[0]);
		Assert.Equal(0, stringBuilder.Length);
	}

	[Fact]
	public void 多行data_应拼成一条事件且不误丢()
	{
		StringBuilder stringBuilder = new StringBuilder();
		IList list = NewCompleted();
		Push("data: {\"choices\":[{\"delta\":", stringBuilder, list);
		Assert.Empty(list);
		Push("data: {\"content\":\"hi\"}}]}", stringBuilder, list);
		Assert.Single(list);
		Assert.Equal("{\"choices\":[{\"delta\":\n{\"content\":\"hi\"}}]}", Raws(list)[0]);
		Assert.Equal(0, stringBuilder.Length);
	}

	[Fact]
	public void 空行作为事件结束_应产出尚未完成的累积内容()
	{
		StringBuilder stringBuilder = new StringBuilder();
		IList list = NewCompleted();
		Push("data: {\"a\":", stringBuilder, list);
		Assert.Empty(list);
		Push("", stringBuilder, list);
		Assert.Single(list);
		Assert.Equal("{\"a\":", Raws(list)[0]);
		Assert.Equal(0, stringBuilder.Length);
	}

	[Fact]
	public void 注释行与其它字段_应被忽略()
	{
		List<string> collection = FeedAll(": keep-alive", "event: message", "id: 42", "retry: 1000", "data:");
		Assert.Empty(collection);
	}

	[Fact]
	public void DONE_应先产出没发完的事件再产出结束标记()
	{
		StringBuilder eventData = new StringBuilder();
		IList completed = NewCompleted();
		Push("data: {\"a\":", eventData, completed);
		Push("data: [DONE]", eventData, completed);
		Assert.Equal(new string[2] { "{\"a\":", "[DONE]" }, Raws(completed));
	}

	[Fact]
	public void 流结束冲刷_未以空行收尾的尾部事件不应丢失()
	{
		StringBuilder stringBuilder = new StringBuilder();
		IList list = NewCompleted();
		Push("data: {\"choices\":[]}", stringBuilder, list);
		Push("data: {\"tail\":", stringBuilder, list);
		Assert.Single(list);
		Flush(stringBuilder, list);
		Assert.Equal(2, list.Count);
		Assert.Equal("{\"tail\":", Raws(list)[1]);
		Assert.Equal(0, stringBuilder.Length);
	}

	[Fact]
	public void 非JSON片段_应立即产出为独立事件()
	{
		StringBuilder stringBuilder = new StringBuilder();
		IList list = NewCompleted();
		Push("data: 你好", stringBuilder, list);
		Assert.Single(list);
		Assert.Equal("你好", Raws(list)[0]);
		Assert.Equal(0, stringBuilder.Length);
	}

	[Fact]
	public void 单行超限_应抛异常而不是无限吃内存()
	{
		string tooLong = "data: " + new string('x', MaxSseLineChars + 1);
		HttpRequestException ex = Assert.Throws<HttpRequestException>(() =>
		{
			Push(tooLong, new StringBuilder(), NewCompleted());
		});
		Assert.Contains("单行数据超过上限", ex.Message);
	}

	[Fact]
	public void 单事件超限_应抛异常而不是无限吃内存()
	{
		string chunk = new string('x', Math.Min(MaxSseLineChars - 16, 921600));
		HttpRequestException ex = Assert.Throws<HttpRequestException>(() =>
		{
			StringBuilder eventData = new StringBuilder();
			IList completed = NewCompleted();
			for (int i = 0; i < 6; i++)
			{
				Push("data: {\"a\":\"" + chunk + "\"", eventData, completed);
			}
		});
		Assert.Contains("单个事件超过上限", ex.Message);
	}

	[Theory]
	[InlineData(new object[] { "{\"a\":1}", true })]
	[InlineData(new object[] { "[1,2]", true })]
	[InlineData(new object[] { "{\"a\":\n1}", true })]
	[InlineData(new object[] { "{\"a\":", false })]
	[InlineData(new object[] { "{\"a\":1", false })]
	[InlineData(new object[] { "[DONE]", false })]
	[InlineData(new object[] { "你好", false })]
	[InlineData(new object[] { "", false })]
	public void 完整JSON判定(string text, bool expected)
	{
		object[] array = new object[2] { text, null };
		bool actual = (bool)TryParseCompleteJsonMethod.Invoke(null, array);
		(array[1] as JsonDocument)?.Dispose();
		Assert.Equal(expected, actual);
	}

	[Fact]
	public void 行缓冲取出_应解码去空白并清空_避免残留影响下一行()
	{
		MemoryStream memoryStream = new MemoryStream(Encoding.UTF8.GetBytes("  data: {\"a\":1}\r"));
		string actual = (string)TakeSseLineMethod.Invoke(null, new object[1] { memoryStream });
		Assert.Equal("data: {\"a\":1}", actual);
		Assert.Equal(0L, memoryStream.Length);
	}

	[Fact]
	public void 模拟一次完整响应_多行事件与无换行末行都能解析()
	{
		List<string> list = FeedAll(": ping", "data: {\"choices\":[{\"delta\":{\"content\":\"你\"}}]}", "", "data: {\"choices\":[{\"delta\":{\"content\":\"好\"}}]}", "data: [DONE]");
		Assert.Equal(3, list.Count);
		Assert.Contains("\"你\"", list[0]);
		Assert.Contains("\"好\"", list[1]);
		Assert.Equal("[DONE]", list[2]);
	}

	[Fact]
	public void 上限常量_应有合理取值()
	{
		Assert.True(MaxSseLineChars >= 65536, "单行上限过小会把正常大分片误判为异常");
		Assert.True(MaxSseEventChars >= MaxSseLineChars, "单事件上限不应小于单行上限");
	}
}
