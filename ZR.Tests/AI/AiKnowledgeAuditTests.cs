using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Xunit;
using ZR.AiKnowledge;
using ZR.Infrastructure.AI.Knowledge;
using ZR.Model.AI.Dto;

namespace ZR.Tests;

[Collection("AiConfigStatic")]
public sealed class AiKnowledgeAuditTests : IDisposable
{
	private sealed class FakeKnowledgeProvider : IKnowledgeProvider
	{
		public string Name => "fake";

		public KnowledgeSearchResult Result { get; set; } = new KnowledgeSearchResult();

		public Exception Error { get; set; }

		public KnowledgeQuery LastQuery { get; private set; }

		public Task<KnowledgeSearchResult> SearchAsync(KnowledgeQuery query, KnowledgeConnection connection, CancellationToken cancellationToken = default(CancellationToken))
		{
			LastQuery = query;
			if (Error == null)
			{
				return Task.FromResult(Result);
			}
			throw Error;
		}
	}

	private sealed class CapturingAuditor : IKnowledgeQueryAuditor
	{
		public List<KnowledgeQueryAudit> Records { get; } = new List<KnowledgeQueryAudit>();

		public Task RecordAsync(KnowledgeQueryAudit record, CancellationToken cancellationToken = default(CancellationToken))
		{
			Records.Add(record);
			return Task.CompletedTask;
		}
	}

	private sealed class ThrowingAuditor : IKnowledgeQueryAuditor
	{
		public Task RecordAsync(KnowledgeQueryAudit record, CancellationToken cancellationToken = default(CancellationToken))
		{
			throw new InvalidOperationException("audit db down");
		}
	}

	private readonly CapturingAuditor _auditor = new CapturingAuditor();

	private readonly FakeKnowledgeProvider _provider = new FakeKnowledgeProvider();

	public AiKnowledgeAuditTests()
	{
		AiKnowledgeSettings.Resolver = () => new AiKnowledgeOptions
		{
			Enable = true,
			KnowledgeBases = new List<AiKnowledgeBaseOptions>
			{
				new AiKnowledgeBaseOptions
				{
					Id = "policy",
					Name = "制度库",
					Provider = "fake",
					Endpoint = "https://kb.example.com/search"
				}
			}
		};
	}

	public void Dispose()
	{
		AiKnowledgeSettings.Resolver = null;
	}

	[Fact]
	public async Task 有命中_记success并带命中数与最高分()
	{
		_provider.Result = new KnowledgeSearchResult
		{
			KbName = "制度库",
			Hits = new List<KnowledgeHit>
			{
				new KnowledgeHit
				{
					Content = "报销需在 30 天内提交",
					Score = 0.91,
					Title = "报销制度"
				},
				new KnowledgeHit
				{
					Content = "发票需提供原件",
					Score = 0.72,
					Title = "报销制度"
				},
				new KnowledgeHit
				{
					Content = "差旅标准见附件",
					Score = 0.66,
					Title = "费用管理"
				}
			}
		};
		Assert.True((await CreateTool().ExecuteAsync("search_knowledge", "{\"query\":\"报销流程\"}", 7L)).Ok);
		KnowledgeQueryAudit record = Assert.Single(_auditor.Records);
		Assert.Equal("success", record.Status);
		Assert.Equal(3, record.HitCount);
		Assert.Equal(0.91, record.TopScore);
		Assert.Equal(7L, record.UserId);
		Assert.Equal("fake", record.Provider);
		Assert.Equal("制度库", record.KbName);
		Assert.Equal("报销流程", record.Question);
		Assert.Contains("报销制度", record.HitTitles);
		Assert.Contains("费用管理", record.HitTitles);
	}

	[Fact]
	public async Task 空结果_记empty而不是failed()
	{
		_provider.Result = new KnowledgeSearchResult
		{
			KbName = "制度库"
		};
		Assert.True((await CreateTool().ExecuteAsync("search_knowledge", "{\"query\":\"量子计算采购流程\"}", 7L)).Ok);
		KnowledgeQueryAudit record = Assert.Single(_auditor.Records);
		Assert.Equal("empty", record.Status);
		Assert.Equal(0, record.HitCount);
		Assert.Null(record.ErrorCode);
		Assert.Null(record.HitTitles);
	}

	[Fact]
	public async Task 内容为空的片段不计入命中()
	{
		_provider.Result = new KnowledgeSearchResult
		{
			Hits = new List<KnowledgeHit>
			{
				new KnowledgeHit
				{
					Content = "   ",
					Score = 0.99,
					Title = "空片段"
				}
			}
		};
		Assert.True((await CreateTool().ExecuteAsync("search_knowledge", "{\"query\":\"备份要求\"}", 7L)).Ok);
		KnowledgeQueryAudit record = Assert.Single(_auditor.Records);
		Assert.Equal("empty", record.Status);
		Assert.Equal(0, record.HitCount);
	}

	[Fact]
	public async Task 上游可预期异常_记failed并保留错误分类()
	{
		_provider.Error = new KnowledgeProviderException("知识库请求超时 url=https://kb.example.com timeout=15s", "知识库响应超时（15s），请稍后重试。", "timeout");
		AiToolExecResult result = await CreateTool().ExecuteAsync("search_knowledge", "{\"query\":\"年假天数\"}", 7L);
		Assert.False(result.Ok);
		Assert.Equal("知识库响应超时（15s），请稍后重试。", result.Content);
		KnowledgeQueryAudit record = Assert.Single(_auditor.Records);
		Assert.Equal("failed", record.Status);
		Assert.Equal("timeout", record.ErrorCode);
		Assert.Contains("url=https://kb.example.com", record.ErrorMessage);
	}

	[Fact]
	public async Task 非预期异常_记exception而不是抛出()
	{
		_provider.Error = new InvalidOperationException("boom");
		Assert.False((await CreateTool().ExecuteAsync("search_knowledge", "{\"query\":\"值班表\"}", 7L)).Ok);
		KnowledgeQueryAudit record = Assert.Single(_auditor.Records);
		Assert.Equal("failed", record.Status);
		Assert.Equal("exception", record.ErrorCode);
		Assert.Equal("boom", record.ErrorMessage);
	}

	[Fact]
	public async Task 审计写入失败_检索结果照常返回()
	{
		_provider.Result = new KnowledgeSearchResult
		{
			Hits = new List<KnowledgeHit>
			{
				new KnowledgeHit
				{
					Content = "值班表在 OA 首页",
					Score = 0.8,
					Title = "值班"
				}
			}
		};
		AiToolExecResult result = await CreateTool(new ThrowingAuditor()).ExecuteAsync("search_knowledge", "{\"query\":\"值班表\"}", 7L);
		Assert.True(result.Ok);
		Assert.Contains("值班表在 OA 首页", result.Content);
	}

	[Fact]
	public async Task 关闭审计_不产生任何记录()
	{
		AiKnowledgeSettings.Resolver = () => new AiKnowledgeOptions
		{
			Enable = true,
			AuditEnabled = false,
			KnowledgeBases = new List<AiKnowledgeBaseOptions>
			{
				new AiKnowledgeBaseOptions
				{
					Id = "policy",
					Name = "制度库",
					Provider = "fake",
					Endpoint = "https://kb.example.com/search"
				}
			}
		};
		_provider.Result = new KnowledgeSearchResult
		{
			Hits = new List<KnowledgeHit>
			{
				new KnowledgeHit
				{
					Content = "内容",
					Score = 0.5,
					Title = "标题"
				}
			}
		};
		Assert.True((await CreateTool().ExecuteAsync("search_knowledge", "{\"query\":\"任意问题\"}", 7L)).Ok);
		Assert.Empty(_auditor.Records);
	}

	[Fact]
	public async Task 未启用_不写审计也不请求上游()
	{
		AiKnowledgeSettings.Resolver = () => new AiKnowledgeOptions
		{
			Enable = false
		};
		Assert.False((await CreateTool().ExecuteAsync("search_knowledge", "{\"query\":\"任意问题\"}", 7L)).Ok);
		Assert.Empty(_auditor.Records);
		Assert.Null(_provider.LastQuery);
	}

	[Fact]
	public async Task query为空_记invalid_args()
	{
		Assert.False((await CreateTool().ExecuteAsync("search_knowledge", "{}", 7L)).Ok);
		KnowledgeQueryAudit record = Assert.Single(_auditor.Records);
		Assert.Equal("failed", record.Status);
		Assert.Equal("invalid_args", record.ErrorCode);
		Assert.Equal(0, record.HitCount);
	}

	[Fact]
	public async Task 其它工具名_直接返回null且不记审计()
	{
		Assert.Null(await CreateTool().ExecuteAsync("query_todo", "{}", 7L));
		Assert.Empty(_auditor.Records);
	}

	private AiKnowledgeSearchToolProvider CreateTool(IKnowledgeQueryAuditor auditor = null)
	{
		return new AiKnowledgeSearchToolProvider(new FakeKnowledgeProvider[1] { _provider }, auditor ?? _auditor);
	}
}
