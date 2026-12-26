using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using Infrastructure;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Moq;
using ZR.Infrastructure.AI;
using Xunit;

namespace ZR.Tests
{
	public sealed class AiConfigTestHost : IDisposable
	{
		public const string CollectionName = "AiConfigStatic";

		private static readonly PropertyInfo AppSettingsConfiguration = typeof(AppSettings).GetProperty("Configuration", BindingFlags.Static | BindingFlags.NonPublic);

		private readonly IServiceProvider _originProvider = InternalApp.ServiceProvider;

		private readonly IWebHostEnvironment _originEnvironment = InternalApp.WebHostEnvironment;

		private readonly IConfiguration _originConfiguration = InternalApp.Configuration;

		private readonly object _originAppSettingsConfiguration = AppSettingsConfiguration?.GetValue(null);

		private readonly string _keyRingDirectory = Path.Combine(Path.GetTempPath(), "zr_ai_config_keys_" + Guid.NewGuid().ToString("N"));

		public AiConfigTestHost UseEnvironment(string environmentName)
		{
			InternalApp.WebHostEnvironment = Mock.Of((IWebHostEnvironment e) => e.EnvironmentName == environmentName);
			return this;
		}

		public AiConfigTestHost UseServices(Action<IServiceCollection> configure)
		{
			ServiceCollection serviceCollection = new ServiceCollection();
			configure?.Invoke(serviceCollection);
			InternalApp.ServiceProvider = serviceCollection.BuildServiceProvider();
			InternalApp.ScopedServiceProvider.Value = null;
			return this;
		}

		public AiConfigTestHost UseRealDataProtection()
		{
			Directory.CreateDirectory(_keyRingDirectory);
			IDataProtectionProvider provider = DataProtectionProvider.Create(new DirectoryInfo(_keyRingDirectory));
			return UseServices((IServiceCollection services) =>
			{
				services.AddSingleton(provider);
			});
		}

		public AiConfigTestHost UseFileConfiguration(IDictionary<string, string> values)
		{
			new AppSettings(InternalApp.Configuration = new ConfigurationBuilder().AddInMemoryCollection(values ?? new Dictionary<string, string>()).Build());
			return this;
		}

		public void Dispose()
		{
			InternalApp.ServiceProvider = _originProvider;
			InternalApp.WebHostEnvironment = _originEnvironment;
			InternalApp.Configuration = _originConfiguration;
			InternalApp.ScopedServiceProvider.Value = null;
			AppSettingsConfiguration?.SetValue(null, _originAppSettingsConfiguration);
			AiConfigProtector.ResetCache();
			try
			{
				if (Directory.Exists(_keyRingDirectory))
				{
					Directory.Delete(_keyRingDirectory, recursive: true);
				}
			}
			catch (IOException)
			{
			}
		}
	}

	[CollectionDefinition("AiConfigStatic", DisableParallelization = true)]
	public sealed class AiConfigStaticCollection
	{
	}

	public sealed class FakeAiConfigStore : IAiConfigStore
	{
		public string Json { get; set; }

		public string Error { get; set; }

		public bool Fail { get; set; }

		public int Reads { get; private set; }

		public string GetSectionJson(string section)
		{
			string json;
			string error;
			return TryGetSectionJson(section, out json, out error) ? json : null;
		}

		public bool TryGetSectionJson(string section, out string json, out string error)
		{
			Reads++;
			json = (Fail ? null : Json);
			error = (Fail ? (Error ?? "模拟读取失败") : null);
			return !Fail;
		}
	}

	public sealed class FakeAiProviderStore : IAiProviderStore
	{
		public List<AiProviderSnapshot> Providers { get; set; } = new List<AiProviderSnapshot>();

		public int Reads { get; private set; }

		public IReadOnlyList<AiProviderSnapshot> GetEnabledProviders()
		{
			Reads++;
			List<AiProviderSnapshot> providers = Providers;
			IReadOnlyList<AiProviderSnapshot> result;
			if (providers == null || providers.Count <= 0)
			{
				IReadOnlyList<AiProviderSnapshot> readOnlyList = Array.Empty<AiProviderSnapshot>();
				result = readOnlyList;
			}
			else
			{
				IReadOnlyList<AiProviderSnapshot> readOnlyList = Providers;
				result = readOnlyList;
			}
			return result;
		}
	}
}
