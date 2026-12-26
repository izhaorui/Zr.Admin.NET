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
using ZR.Model.System;
using ZR.Model.System.Model;
using ZR.Repository;

namespace ZR.Tests
{
	[Collection("WfTests")]
	public class SaasTenantRoutingTests
	{
		private static readonly string[] CleanupSuffixes = new string[4] { "", "-wal", "-shm", "-journal" };

		[Fact]
		public void 未配置库配置项_系统库与业务主库都回退0()
		{
			IConfiguration configuration = InternalApp.Configuration;
			try
			{
				ResetConfig(new Dictionary<string, string>());
				Assert.Equal("0", App.SystemDbConfigId);
				Assert.Equal("0", App.BizMainDbConfigId);
				Assert.Equal("0", App.MainDbConfigId);
			}
			finally
			{
				InternalApp.Configuration = configuration;
			}
		}

		[Fact]
		public void 系统库固定0_业务主库可由BizMainDb独立配置()
		{
			IConfiguration configuration = InternalApp.Configuration;
			try
			{
				ResetConfig(new Dictionary<string, string>
				{
					{ "SystemDb", "7" },
					{ "MainDb", "3" },
					{ "BizMainDb", "5" }
				});
				Assert.Equal("0", App.SystemDbConfigId);
				Assert.Equal("0", App.MainDbConfigId);
				Assert.Equal("5", App.BizMainDbConfigId);
			}
			finally
			{
				InternalApp.Configuration = configuration;
			}
		}

		[Fact]
		public void 无租户上下文_默认租户回退系统库()
		{
			IConfiguration configuration = InternalApp.Configuration;
			string currentTenantId = TenantContext.CurrentTenantId;
			try
			{
				TenantContext.CurrentTenantId = null;
				ResetConfig(new Dictionary<string, string>
				{
					{ "SystemDb", "7" },
					{ "MainDb", "3" }
				});
				Assert.Equal("0", App.GetCurrentTenantId());
			}
			finally
			{
				InternalApp.Configuration = configuration;
				TenantContext.CurrentTenantId = currentTenantId;
			}
		}

		[Fact]
		public void 仅配置MainDb_系统库回退0_业务主库取MainDb()
		{
			IConfiguration configuration = InternalApp.Configuration;
			try
			{
				ResetConfig(new Dictionary<string, string> { { "MainDb", "3" } });
				Assert.Equal("0", App.SystemDbConfigId);
				Assert.Equal("3", App.BizMainDbConfigId);
			}
			finally
			{
				InternalApp.Configuration = configuration;
			}
		}

		[Fact]
		public void SaaS开启_按实体标记路由并真实落库()
		{
			IConfiguration configuration = InternalApp.Configuration;
			SqlSugarScope sugarScope = DbScoped.SugarScope;
			string currentTenantId = TenantContext.CurrentTenantId;
			List<string> files = new List<string>();
			SqlSugarScope sqlSugarScope = null;
			try
			{
				sqlSugarScope = (DbScoped.SugarScope = NewScope(files, "0", "3", "9"));
				ResetConfig(new Dictionary<string, string>
				{
					{ "TenantSettings:UseTenant", "true" },
					{ "SystemDb", "2" },
					{ "MainDb", "3" }
				});
				TenantContext.CurrentTenantId = "9";
				BaseRepository<SaasTestSystemEntity> baseRepository = new BaseRepository<SaasTestSystemEntity>();
				BaseRepository<SaasTestBizEntity> baseRepository2 = new BaseRepository<SaasTestBizEntity>();
				BaseRepository<SaasTestTenantEntity> baseRepository3 = new BaseRepository<SaasTestTenantEntity>();
				BaseRepository<SysFile> baseRepository4 = new BaseRepository<SysFile>();
				Assert.Equal("0", baseRepository.Context.CurrentConnectionConfig.ConfigId);
				Assert.Equal("3", baseRepository2.Context.CurrentConnectionConfig.ConfigId);
				Assert.Equal("9", baseRepository3.Context.CurrentConnectionConfig.ConfigId);
				Assert.Equal("0", baseRepository4.Context.CurrentConnectionConfig.ConfigId);
				sqlSugarScope.GetConnectionScope("0").CodeFirst.InitTables(typeof(SaasTestSystemEntity));
				sqlSugarScope.GetConnectionScope("3").CodeFirst.InitTables(typeof(SaasTestBizEntity));
				sqlSugarScope.GetConnectionScope("9").CodeFirst.InitTables(typeof(SaasTestTenantEntity));
				baseRepository.Insertable(new SaasTestSystemEntity
				{
					Id = 1L,
					Name = "sys"
				}).ExecuteCommand();
				baseRepository2.Insertable(new SaasTestBizEntity
				{
					Id = 1L,
					Name = "biz"
				}).ExecuteCommand();
				baseRepository3.Insertable(new SaasTestTenantEntity
				{
					Id = 1L,
					Name = "tenant"
				}).ExecuteCommand();
				Assert.Equal(1, sqlSugarScope.GetConnectionScope("0").Queryable<SaasTestSystemEntity>().Count());
				Assert.Equal(1, sqlSugarScope.GetConnectionScope("3").Queryable<SaasTestBizEntity>().Count());
				Assert.Equal(1, sqlSugarScope.GetConnectionScope("9").Queryable<SaasTestTenantEntity>().Count());
			}
			finally
			{
				DbScoped.SugarScope = sugarScope;
				InternalApp.Configuration = configuration;
				TenantContext.CurrentTenantId = currentTenantId;
				sqlSugarScope?.Dispose();
				Cleanup(files);
			}
		}

		[Fact]
		public void 非SaaS_业务主库标记走MainDb_系统实体走配置0()
		{
			IConfiguration configuration = InternalApp.Configuration;
			SqlSugarScope sugarScope = DbScoped.SugarScope;
			List<string> files = new List<string>();
			SqlSugarScope sqlSugarScope = null;
			try
			{
				sqlSugarScope = (DbScoped.SugarScope = NewScope(files, "0", "3"));
				ResetConfig(new Dictionary<string, string>
				{
					{ "SystemDb", "2" },
					{ "MainDb", "3" }
				});
				Assert.Equal("0", new BaseRepository<SaasTestSystemEntity>().Context.CurrentConnectionConfig.ConfigId);
				Assert.Equal("3", new BaseRepository<SaasTestBizEntity>().Context.CurrentConnectionConfig.ConfigId);
				Assert.Equal("0", new BaseRepository<SysFile>().Context.CurrentConnectionConfig.ConfigId);
			}
			finally
			{
				DbScoped.SugarScope = sugarScope;
				InternalApp.Configuration = configuration;
				sqlSugarScope?.Dispose();
				Cleanup(files);
			}
		}

		[Fact]
		public void 文件实体_同时具备主库接口与Tenant0标记()
		{
			Type[] array = new Type[2]
			{
				typeof(SysFile),
				typeof(SysFileGroup)
			};
			foreach (Type type in array)
			{
				Assert.True(typeof(IMainDbEntity).IsAssignableFrom(type), type.Name + " 未实现 IMainDbEntity");
				object[] customAttributes = type.GetCustomAttributes(typeof(TenantAttribute), inherit: true);
				object obj = Assert.Single(customAttributes);
				Assert.Equal("0", ((TenantAttribute)obj).configId?.ToString());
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
				string text2 = Path.Combine(Path.GetTempPath(), $"zr_saas_test_{text}_{Guid.NewGuid():N}.db");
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

		private static void Cleanup(List<string> files)
		{
			foreach (string file in files)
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
	}

	[SugarTable("saas_test_biz")]
	[Tenant("MainDb")]
	public class SaasTestBizEntity
	{
		[SugarColumn(IsPrimaryKey = true)]
		public long Id { get; set; }

		public string Name { get; set; }
	}

	[SugarTable("saas_test_system")]
	public class SaasTestSystemEntity : IMainDbEntity
	{
		[SugarColumn(IsPrimaryKey = true)]
		public long Id { get; set; }

		public string Name { get; set; }
	}

	[SugarTable("saas_test_tenant")]
	public class SaasTestTenantEntity
	{
		[SugarColumn(IsPrimaryKey = true)]
		public long Id { get; set; }

		public string Name { get; set; }
	}
}
