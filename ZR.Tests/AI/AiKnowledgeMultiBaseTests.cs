using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Infrastructure;
using Xunit;
using ZR.AiKnowledge;
using ZR.Infrastructure.AI.Knowledge;
using ZR.Model.AI.Dto;
using ZR.Model.System.Dto;
using ZR.ServiceCore.Services;

namespace ZR.Tests;

[Collection("AiConfigStatic")]
public sealed class AiKnowledgeMultiBaseTests : IDisposable
{
	private sealed class FakeKnowledgeProvider : IKnowledgeProvider
	{
		public string Name => "fake";

		public KnowledgeSearchResult Result { get; set; } = new KnowledgeSearchResult();

		public Exception Error { get; set; }

		public KnowledgeQuery LastQuery { get; private set; }

		public KnowledgeConnection LastConnection { get; private set; }

		public Task<KnowledgeSearchResult> SearchAsync(KnowledgeQuery query, KnowledgeConnection connection, CancellationToken cancellationToken = default(CancellationToken))
		{
			LastQuery = query;
			LastConnection = connection;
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

	private sealed class FakePermissionService : ISysPermissionService
	{
		public List<string> Perms { get; } = new List<string>();

		public List<string> GetRolePermission(SysUserDto user)
		{
			return Perms;
		}

		public List<string> GetMenuPermission(SysUserDto user)
		{
			return Perms;
		}
	}

	private readonly CapturingAuditor _auditor = new CapturingAuditor();

	private readonly FakeKnowledgeProvider _provider = new FakeKnowledgeProvider();

	private readonly FakePermissionService _permissions = new FakePermissionService();

	public void Dispose()
	{
		AiKnowledgeSettings.Resolver = null;
	}

	private void UseTwoBases()
	{
		AiKnowledgeSettings.Resolver = () => new AiKnowledgeOptions
		{
			Enable = true,
			Permission = "ai:kb:list",
			KnowledgeBases = new List<AiKnowledgeBaseOptions>
			{
				new AiKnowledgeBaseOptions
				{
					Id = "hr",
					Name = "人事库",
					Provider = "fake",
					Endpoint = "https://kb-hr.example.com/search",
					ApiKey = "top-secret",
					TopK = 5,
					MinScore = 0.3,
					Description = "考勤、假期"
				},
				new AiKnowledgeBaseOptions
				{
					Id = "fin",
					Name = "财务库",
					Provider = "fake",
					Endpoint = "https://kb-fin.example.com/search",
					ApiKey = "top-secret",
					TopK = 5,
					MinScore = 0.3,
					IsDefault = true,
					Permission = "ai:kb:fin"
				}
			}
		};
	}

	[Fact]
	public void 未配置库列表_无可用库()
	{
		AiKnowledgeSettings.Resolver = () => new AiKnowledgeOptions
		{
			Enable = true
		};
		Assert.Empty(AiKnowledgeSettings.Current.BuildBases());
	}

	[Fact]
	public void 库级字段省略时_用默认值()
	{
		AiKnowledgeSettings.Resolver = () => new AiKnowledgeOptions
		{
			Enable = true,
			KnowledgeBases = new List<AiKnowledgeBaseOptions>
			{
				new AiKnowledgeBaseOptions
				{
					Endpoint = "https://kb.example.com/search"
				}
			}
		};
		AiKnowledgeBaseOptions aiKnowledgeBaseOptions = Assert.Single(AiKnowledgeSettings.Current.BuildBases());
		Assert.Equal("kb1", aiKnowledgeBaseOptions.Id);
		Assert.Equal("kb1", aiKnowledgeBaseOptions.Name);
		Assert.Equal("generic", aiKnowledgeBaseOptions.Provider);
		Assert.Equal(5, aiKnowledgeBaseOptions.TopK);
		Assert.Equal(0.0, aiKnowledgeBaseOptions.MinScore);
		Assert.Equal(15, aiKnowledgeBaseOptions.TimeoutSeconds);
		Assert.Null(aiKnowledgeBaseOptions.Permission);
		Assert.True(aiKnowledgeBaseOptions.IsDefault);
	}

	[Fact]
	public void 标记默认库_排到第一位()
	{
		UseTwoBases();
		List<AiKnowledgeBaseOptions> list = AiKnowledgeSettings.Current.BuildBases();
		Assert.Equal("fin", list[0].Id);
		Assert.True(list[0].IsDefault);
		Assert.False(list[1].IsDefault);
	}

	[Fact]
	public async Task 指定kbId_用该库的地址与名称()
	{
		UseTwoBases();
		_permissions.Perms.Add("ai:kb:list");
		_provider.Result = new KnowledgeSearchResult
		{
			Hits = new List<KnowledgeHit>
			{
				new KnowledgeHit
				{
					Content = "年假 5 天",
					Score = 0.9,
					Title = "假期制度"
				}
			}
		};
		Assert.True((await CreateTool().ExecuteAsync("search_knowledge", "{\"query\":\"年假几天\",\"kbId\":\"hr\"}", 7L)).Ok);
		Assert.Equal("https://kb-hr.example.com/search", _provider.LastConnection.Endpoint);
		Assert.Equal("人事库", _provider.LastConnection.KbName);
		KnowledgeQueryAudit record = Assert.Single(_auditor.Records);
		Assert.Equal("hr", record.KbId);
		Assert.Equal("人事库", record.KbName);
	}

	[Fact]
	public async Task 不传kbId_用默认库()
	{
		UseTwoBases();
		_permissions.Perms.Add("ai:kb:list");
		_permissions.Perms.Add("ai:kb:fin");
		_provider.Result = new KnowledgeSearchResult
		{
			Hits = new List<KnowledgeHit>
			{
				new KnowledgeHit
				{
					Content = "差旅标准",
					Score = 0.8,
					Title = "费用制度"
				}
			}
		};
		Assert.True((await CreateTool().ExecuteAsync("search_knowledge", "{\"query\":\"差旅报销标准\"}", 7L)).Ok);
		Assert.Equal("https://kb-fin.example.com/search", _provider.LastConnection.Endpoint);
		Assert.Equal("fin", Assert.Single(_auditor.Records).KbId);
	}

	[Fact]
	public async Task kbId不存在_报kb_not_found且不请求上游()
	{
		UseTwoBases();
		_permissions.Perms.Add("ai:kb:list");
		AiToolExecResult result = await CreateTool().ExecuteAsync("search_knowledge", "{\"query\":\"年假\",\"kbId\":\"legal\"}", 7L);
		Assert.False(result.Ok);
		Assert.Contains("legal", result.Content);
		Assert.Null(_provider.LastQuery);
		KnowledgeQueryAudit record = Assert.Single(_auditor.Records);
		Assert.Equal("kb_not_found", record.ErrorCode);
		Assert.Equal("legal", record.KbId);
	}

	[Fact]
	public async Task 无库权限_拒绝且提示不泄露配置()
	{
		UseTwoBases();
		_permissions.Perms.Add("ai:kb:list");
		AiToolExecResult result = await CreateTool().ExecuteAsync("search_knowledge", "{\"query\":\"差旅标准\",\"kbId\":\"fin\"}", 7L);
		Assert.False(result.Ok);
		Assert.Contains("无权访问", result.Content);
		Assert.Null(_provider.LastQuery);
		KnowledgeQueryAudit record = Assert.Single(_auditor.Records);
		Assert.Equal("permission", record.ErrorCode);
		Assert.DoesNotContain("http", result.Content);
	}

	[Fact]
	public async Task 管理员通配权限_可用所有库()
	{
		UseTwoBases();
		_permissions.Perms.Add(GlobalConstant.AdminPerm);
		_provider.Result = new KnowledgeSearchResult
		{
			Hits = new List<KnowledgeHit>
			{
				new KnowledgeHit
				{
					Content = "预算流程",
					Score = 0.7,
					Title = "预算管理"
				}
			}
		};
		Assert.True((await CreateTool().ExecuteAsync("search_knowledge", "{\"query\":\"预算审批流程\",\"kbId\":\"fin\"}", 7L)).Ok);
		Assert.Equal("fin", Assert.Single(_auditor.Records).KbId);
	}

	[Fact]
	public void 停用的库不生效()
	{
		AiKnowledgeSettings.Resolver = () => new AiKnowledgeOptions
		{
			Enable = true,
			KnowledgeBases = new List<AiKnowledgeBaseOptions>
			{
				new AiKnowledgeBaseOptions
				{
					Id = "hr",
					Name = "人事库",
					Provider = "fake",
					Endpoint = "https://kb-hr.example.com/search"
				},
				new AiKnowledgeBaseOptions
				{
					Id = "old",
					Name = "旧库",
					Provider = "fake",
					Endpoint = "https://kb-old.example.com/search",
					Enabled = false
				}
			}
		};
		List<AiKnowledgeBaseOptions> list = AiKnowledgeSettings.Current.BuildBases();
		Assert.Single(list);
		Assert.Equal("hr", list[0].Id);
	}

	[Fact]
	public async Task 全部库停用_报未配置()
	{
		AiKnowledgeSettings.Resolver = () => new AiKnowledgeOptions
		{
			Enable = true,
			KnowledgeBases = new List<AiKnowledgeBaseOptions>
			{
				new AiKnowledgeBaseOptions
				{
					Id = "hr",
					Name = "人事库",
					Provider = "fake",
					Endpoint = "https://kb-hr.example.com/search",
					Enabled = false
				}
			}
		};
		Assert.Empty(AiKnowledgeSettings.Current.BuildBases());
		AiToolExecResult result = await CreateTool().ExecuteAsync("search_knowledge", "{\"query\":\"年假\"}", 7L);
		Assert.False(result.Ok);
		Assert.Contains("已全部停用", result.Content);
		Assert.Null(_provider.LastQuery);
		Assert.Equal("config", Assert.Single(_auditor.Records).ErrorCode);
	}

	[Fact]
	public void 多库时工具描述带库清单与kbId参数()
	{
		UseTwoBases();
		AiToolDef aiToolDef = Assert.Single(CreateTool().GetToolDefs());
		Assert.Contains("hr", aiToolDef.Description);
		Assert.Contains("财务库", aiToolDef.Description);
		Assert.Contains("默认库", aiToolDef.Description);
	}

	[Fact]
	public void 单库时工具描述不下发kbId参数()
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
		AiToolDef aiToolDef = Assert.Single(CreateTool().GetToolDefs());
		Assert.DoesNotContain("kbId", aiToolDef.Description);
	}

	private AiKnowledgeSearchToolProvider CreateTool()
	{
		return new AiKnowledgeSearchToolProvider(new FakeKnowledgeProvider[1] { _provider }, _auditor, _permissions);
	}
}
