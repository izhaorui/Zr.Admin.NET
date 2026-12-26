using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Infrastructure;
using Infrastructure.Model;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.DependencyInjection;
using SqlSugar;
using SqlSugar.IOC;
using Xunit;
using ZR.Infrastructure.AI;
using ZR.Model.AI;
using ZR.Model.AI.Dto;
using ZR.ServiceCore.AI.Governance;

namespace ZR.Tests;

[Collection("AiConfigStatic")]
public class AiConfigServiceSaveTests : IDisposable
{
	private sealed class HookDataProtectionProvider : IDataProtectionProvider
	{
		private sealed class HookProtector : IDataProtector, IDataProtectionProvider
		{
			private readonly Action _onProtect;

			public HookProtector(Action onProtect)
			{
				_onProtect = onProtect;
			}

			public IDataProtector CreateProtector(string purpose)
			{
				return this;
			}

			public byte[] Protect(byte[] plaintext)
			{
				_onProtect?.Invoke();
				return plaintext;
			}

			public byte[] Unprotect(byte[] protectedData)
			{
				return protectedData;
			}
		}

		private readonly Action _onProtect;

		public HookDataProtectionProvider(Action onProtect)
		{
			_onProtect = onProtect;
		}

		public IDataProtector CreateProtector(string purpose)
		{
			return new HookProtector(_onProtect);
		}
	}

	private readonly AiConfigTestHost _host;

	private readonly string _dbPath;

	private readonly SqlSugarScope _scope;

	private readonly SqlSugarScope _originScope = DbScoped.SugarScope;

	public AiConfigServiceSaveTests()
	{
		_host = new AiConfigTestHost();
		_host.UseEnvironment("Development").UseFileConfiguration(new Dictionary<string, string>()).UseRealDataProtection();
		AiConfigProtector.ResetCache();
		_dbPath = Path.Combine(Path.GetTempPath(), "zr_ai_config_" + Guid.NewGuid().ToString("N") + ".db");
		_scope = new SqlSugarScope(new List<ConnectionConfig>
		{
			new ConnectionConfig
			{
				ConfigId = "0",
				DbType = DbType.Sqlite,
				ConnectionString = "DataSource=" + _dbPath + ";Pooling=false;",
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
			}
		});
		DbScoped.SugarScope = _scope;
		_scope.CodeFirst.InitTables(typeof(AiConfig));
		_scope.Ado.ExecuteCommand("PRAGMA journal_mode=WAL;");
	}

	private static string Config(string apiKey, string model = "qwen-turbo")
	{
		return JsonSerializer.Serialize(new AiOptions
		{
			Enable = true,
			Provider = "qwen",
			Model = model,
			ApiKey = apiKey
		});
	}

	private AiConfig Read(long id)
	{
		return _scope.Queryable<AiConfig>().InSingle(id);
	}

	private string ReadApiKey(long id)
	{
		using JsonDocument jsonDocument = JsonDocument.Parse(AiConfigProtector.Unprotect(Read(id).ConfigJson));
		return jsonDocument.RootElement.GetProperty("ApiKey").GetString();
	}

	[Fact]
	public void 首次保存_版本为1且以密文落库()
	{
		AiConfigService aiConfigService = new AiConfigService();
		long id = aiConfigService.Save(new AiConfigSaveDto
		{
			ConfigJson = Config("sk-real-key-0001"),
			Remark = "首次保存"
		});
		AiConfig aiConfig = Read(id);
		Assert.Equal("Development", aiConfig.Environment);
		Assert.Equal("AiOptions", aiConfig.Section);
		Assert.Equal(1L, aiConfig.Version);
		Assert.Equal(0, aiConfig.Status);
		Assert.StartsWith("enc:v1:", aiConfig.ConfigJson);
		Assert.DoesNotContain("sk-real-key-0001", aiConfig.ConfigJson);
		Assert.Equal("sk-real-key-0001", ReadApiKey(id));
	}

	[Fact]
	public void 版本与库中不一致_拒绝保存且不覆盖他人内容()
	{
		AiConfigService service = new AiConfigService();
		long id = service.Save(new AiConfigSaveDto
		{
			ConfigJson = Config("sk-real-key-0001")
		});
		string configJson = Read(id).ConfigJson;
		CustomException ex = Assert.Throws<CustomException>(() => service.Save(new AiConfigSaveDto
		{
			ConfigJson = Config("sk-real-key-0002"),
			Version = 99L
		}));
		Assert.Contains("其他管理员", ex.Message);
		Assert.Contains("当前版本 1", ex.Message);
		Assert.Equal(configJson, Read(id).ConfigJson);
		Assert.Equal(1L, Read(id).Version);
	}

	[Fact]
	public void 版本一致_更新成功且版本递增()
	{
		AiConfigService aiConfigService = new AiConfigService();
		long id = aiConfigService.Save(new AiConfigSaveDto
		{
			ConfigJson = Config("sk-real-key-0001")
		});
		aiConfigService.Save(new AiConfigSaveDto
		{
			ConfigJson = Config("sk-real-key-0002"),
			Version = 1L,
			Remark = "改模型"
		});
		AiConfig aiConfig = Read(id);
		Assert.Equal(2L, aiConfig.Version);
		Assert.Equal("改模型", aiConfig.Remark);
		Assert.Equal("sk-real-key-0002", ReadApiKey(id));
	}

	[Fact]
	public void 读到旧版本后他人抢先提交_条件更新失败并提示最新版本()
	{
		AiConfigService service = new AiConfigService();
		long id = service.Save(new AiConfigSaveDto
		{
			ConfigJson = Config("sk-real-key-0001")
		});
		string configJson = Read(id).ConfigJson;
		AiConfigProtector.ResetCache();
		HookDataProtectionProvider implementationInstance = new HookDataProtectionProvider(() =>
		{
			(from x in _scope.Updateable<AiConfig>().SetColumns((AiConfig x) => x.Version == 9)
				where x.Id == id
				select x).ExecuteCommand();
		});
		InternalApp.ServiceProvider = ((IServiceCollection)new ServiceCollection()).AddSingleton((IDataProtectionProvider)implementationInstance).BuildServiceProvider();
		CustomException ex = Assert.Throws<CustomException>(() => service.Save(new AiConfigSaveDto
		{
			ConfigJson = Config("sk-real-key-0002"),
			Version = 1L
		}));
		Assert.Contains("当前版本 9", ex.Message);
		Assert.Equal(9L, Read(id).Version);
		Assert.Equal(configJson, Read(id).ConfigJson);
	}

	[Fact]
	public async Task 两个请求带同一版本并发保存_只有一个成功()
	{
		AiConfigService service = new AiConfigService();
		long id = service.Save(new AiConfigSaveDto
		{
			ConfigJson = Config("sk-real-key-0001")
		});
		int successes = 0;
		List<Exception> failures = new List<Exception>();
		Task[] tasks = (from i in Enumerable.Range(0, 2)
			select Task.Run(() =>
			{
				try
				{
					new AiConfigService().Save(new AiConfigSaveDto
					{
						ConfigJson = Config($"sk-real-key-000{i + 2}"),
						Version = 1L
					});
					Interlocked.Increment(ref successes);
				}
				catch (Exception item)
				{
					lock (failures)
					{
						failures.Add(item);
					}
				}
			})).ToArray();
		await Task.WhenAll(tasks);
		Assert.Equal(1, successes);
		Assert.Single(failures);
		Assert.IsType<CustomException>(failures[0]);
		Assert.Contains("其他管理员", failures[0].Message);
		Assert.Equal(2L, Read(id).Version);
	}

	[Fact]
	public void 前端提交掩码_保存时回填库中真实密钥()
	{
		AiConfigService aiConfigService = new AiConfigService();
		aiConfigService.Save(new AiConfigSaveDto
		{
			ConfigJson = Config("sk-real-key-9999")
		});
		AiConfigCurrentDto current = aiConfigService.GetCurrent();
		Assert.DoesNotContain("sk-real-key-9999", current.ConfigJson);
		Assert.Contains("****", current.ConfigJson);
		aiConfigService.Save(new AiConfigSaveDto
		{
			ConfigJson = current.ConfigJson,
			Version = current.Version
		});
		long id = _scope.Queryable<AiConfig>().First().Id;
		Assert.Equal("sk-real-key-9999", ReadApiKey(id));
	}

	[Fact]
	public void 掩码在原配置里找不到对应项_拒绝保存()
	{
		AiConfigService service = new AiConfigService();
		service.Save(new AiConfigSaveDto
		{
			ConfigJson = "{\"items\":[{\"provider\":\"old\",\"apiKey\":\"real-key\"}]}"
		}, "AiTestSection");
		CustomException ex = Assert.Throws<CustomException>(() => service.Save(new AiConfigSaveDto
		{
			ConfigJson = "{\"items\":[{\"provider\":\"new\",\"apiKey\":\"****abcd\"}]}"
		}, "AiTestSection"));
		Assert.Contains("仍是掩码", ex.Message);
		Assert.Contains("items[0].apiKey", ex.Message);
	}

	public void Dispose()
	{
		_host.Dispose();
		DbScoped.SugarScope = _originScope;
		_scope?.Dispose();
		try
		{
			string[] array = new string[4] { "", "-wal", "-shm", "-journal" };
			foreach (string text in array)
			{
				string path = _dbPath + text;
				if (File.Exists(path))
				{
					File.Delete(path);
				}
			}
		}
		catch (IOException)
		{
		}
	}
}
