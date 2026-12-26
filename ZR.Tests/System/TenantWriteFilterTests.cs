using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using Infrastructure;
using Microsoft.Extensions.Configuration;
using SqlSugar;
using SqlSugar.IOC;
using Xunit;
using ZR.Model;
using ZR.Repository;
using ZR.ServiceCore.SqlSugar;

namespace ZR.Tests;

[Collection("WfTests")]
public class TenantWriteFilterTests
{
	private sealed class TestContext : IDisposable
	{
		private readonly List<string> _files = new List<string>();

		private readonly IConfiguration _prevConfig;

		private readonly SqlSugarScope _prevScope;

		private readonly string _prevTenant;

		public SqlSugarScope Scope { get; }

		private TestContext()
		{
			_prevConfig = InternalApp.Configuration;
			_prevScope = DbScoped.SugarScope;
			_prevTenant = TenantContext.CurrentTenantId;
			Scope = NewScope(_files, "0", "t1", "t2");
			DbScoped.SugarScope = Scope;
			ResetConfig(new Dictionary<string, string>
			{
				{ "TenantSettings:UseTenant", "true" },
				{ "SystemDb", "0" }
			});
			SqlSugarScopeProvider connectionScope = Scope.GetConnectionScope("0");
			TenantFilter.Apply(connectionScope);
			connectionScope.CodeFirst.InitTables<SysUserMsg>();
		}

		public static TestContext Create()
		{
			return new TestContext();
		}

		public void WithTenant(string tenantId, Action action)
		{
			TenantContext.CurrentTenantId = tenantId;
			action();
		}

		public ISugarQueryable<T> Raw<T>() where T : class, new()
		{
			return Scope.GetConnectionScope("0").Queryable<T>().ClearFilter();
		}

		public void SeedMessages()
		{
			SqlSugarScopeProvider connectionScope = Scope.GetConnectionScope("0");
			connectionScope.Insertable(new List<SysUserMsg>
			{
				new SysUserMsg
				{
					MsgId = 1L,
					TenantId = "t1",
					Content = "t1-msg",
					IsDelete = 0,
					IsRead = 0
				},
				new SysUserMsg
				{
					MsgId = 2L,
					TenantId = "t2",
					Content = "t2-msg",
					IsDelete = 0,
					IsRead = 0
				},
				new SysUserMsg
				{
					MsgId = 3L,
					TenantId = "t1",
					Content = "t1-msg-2",
					IsDelete = 0,
					IsRead = 0
				},
				new SysUserMsg
				{
					MsgId = 4L,
					TenantId = "t1",
					Content = "t1-deleted",
					IsDelete = 1,
					IsRead = 0
				}
			}).ExecuteCommand();
		}

		public void Dispose()
		{
			DbScoped.SugarScope = _prevScope;
			InternalApp.Configuration = _prevConfig;
			TenantContext.CurrentTenantId = _prevTenant;
			Scope?.Dispose();
			foreach (string file in _files)
			{
				string[] cleanupSuffixes = CleanupSuffixes;
				foreach (string text in cleanupSuffixes)
				{
					try
					{
						if (File.Exists(file + text))
						{
							File.Delete(file + text);
						}
					}
					catch (IOException)
					{
					}
				}
			}
		}

		private static void ResetConfig(Dictionary<string, string> settings)
		{
			new AppSettings(InternalApp.Configuration = new ConfigurationBuilder().AddInMemoryCollection(settings).Build());
		}

		private static SqlSugarScope NewScope(List<string> files, params string[] configIds)
		{
			List<ConnectionConfig> list = new List<ConnectionConfig>();
			foreach (string text in configIds)
			{
				string text2 = Path.Combine(Path.GetTempPath(), $"zr_tenant_write_test_{text}_{Guid.NewGuid():N}.db");
				files.Add(text2);
				list.Add(new ConnectionConfig
				{
					ConfigId = text,
					DbType = DbType.Sqlite,
					ConnectionString = "DataSource=" + text2 + ";Pooling=false;",
					IsAutoCloseConnection = true,
					ConfigureExternalServices = new ConfigureExternalServices
					{
						EntityService = (PropertyInfo property, EntityColumnInfo column) =>
						{
							if (column.IsPrimarykey && column.IsIdentity && property.PropertyType == typeof(long))
							{
								column.DataType = "INTEGER";
							}
							else if (!column.IsPrimarykey)
							{
								column.IsNullable = true;
							}
						}
					}
				});
			}
			return new SqlSugarScope(list);
		}
	}

	private static readonly string[] CleanupSuffixes = new string[4] { "", "-wal", "-shm", "-journal" };

	[Fact]
	public void 共享表写操作_按当前租户隔离()
	{
		TestContext ctx = TestContext.Create();
		try
		{
			ctx.WithTenant("t1", () =>
			{
				BaseRepository<SysUserMsg> baseRepository = new BaseRepository<SysUserMsg>();
				ctx.SeedMessages();
				int actual = baseRepository.Update(new SysUserMsg
				{
					MsgId = 2L,
					TenantId = "t2",
					Content = "hacked",
					IsDelete = 0
				});
				Assert.Equal(0, actual);
				Assert.Equal(1, baseRepository.Update(new SysUserMsg
				{
					MsgId = 1L,
					TenantId = "t1",
					Content = "t1-updated",
					IsDelete = 0
				}));
				Assert.Equal("t1-updated", ctx.Raw<SysUserMsg>().InSingle(1).Content);
				int actual2 = baseRepository.Update(new SysUserMsg
				{
					MsgId = 2L,
					TenantId = "t2",
					Content = "hacked"
				}, (SysUserMsg it) => new { it.Content });
				Assert.Equal(0, actual2);
				int actual3 = baseRepository.Update((SysUserMsg x) => x.MsgId == 2, (SysUserMsg it) => new SysUserMsg
				{
					IsRead = 1
				});
				Assert.Equal(0, actual3);
				int actual4 = baseRepository.Update(new SysUserMsg
				{
					Content = "hacked"
				}, (SysUserMsg it) => new { it.Content }, (SysUserMsg x) => x.TenantId == "t2");
				Assert.Equal(0, actual4);
				Assert.Equal(2, baseRepository.Update(new SysUserMsg
				{
					Content = "t1-batch"
				}, (SysUserMsg it) => new { it.Content }, (SysUserMsg x) => x.TenantId == "t1"));
				int actual5 = baseRepository.Delete(2);
				Assert.Equal(0, actual5);
				SysUserMsg sysUserMsg = ctx.Raw<SysUserMsg>().InSingle(2);
				Assert.NotNull(sysUserMsg);
				Assert.Equal("t2-msg", sysUserMsg.Content);
				Assert.Equal(0, sysUserMsg.IsRead);
				int actual6 = baseRepository.DeleteTable();
				Assert.Equal(2, actual6);
				Assert.True(ctx.Raw<SysUserMsg>().Any((SysUserMsg x) => x.MsgId == 2));
				Assert.False(ctx.Raw<SysUserMsg>().Any((SysUserMsg x) => x.MsgId == 1 || x.MsgId == 3));
				Assert.True(ctx.Raw<SysUserMsg>().Any((SysUserMsg x) => x.MsgId == 4));
			});
		}
		finally
		{
			ctx.Dispose();
		}
	}

	[Fact]
	public void 共享表批量删除_主键数组按当前租户隔离()
	{
		TestContext ctx = TestContext.Create();
		try
		{
			ctx.WithTenant("t1", () =>
			{
				BaseRepository<SysUserMsg> baseRepository = new BaseRepository<SysUserMsg>();
				ctx.SeedMessages();
				int actual = baseRepository.Delete(new long[3] { 1L, 2L, 3L });
				Assert.Equal(2, actual);
				Assert.False(ctx.Raw<SysUserMsg>().Any((SysUserMsg x) => x.MsgId == 1 || x.MsgId == 3));
				Assert.True(ctx.Raw<SysUserMsg>().Any((SysUserMsg x) => x.MsgId == 2));
			});
		}
		finally
		{
			ctx.Dispose();
		}
	}

	[Fact]
	public void 共享表Truncate_按当前租户过滤_不清空其他租户()
	{
		TestContext ctx = TestContext.Create();
		try
		{
			ctx.WithTenant("t1", () =>
			{
				BaseRepository<SysUserMsg> baseRepository = new BaseRepository<SysUserMsg>();
				ctx.SeedMessages();
				Assert.True(baseRepository.Truncate());
				Assert.False(ctx.Raw<SysUserMsg>().Any((SysUserMsg x) => x.MsgId == 1 || x.MsgId == 3));
				Assert.True(ctx.Raw<SysUserMsg>().Any((SysUserMsg x) => x.MsgId == 2));
				Assert.True(ctx.Raw<SysUserMsg>().Any((SysUserMsg x) => x.MsgId == 4));
			});
		}
		finally
		{
			ctx.Dispose();
		}
	}
}
