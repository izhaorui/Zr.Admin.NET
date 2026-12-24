using Infrastructure;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using ZR.Infrastructure.AI;

namespace ZR.AiMcp.Tests.Configuration;

[TestClass]
[DoNotParallelize]
public sealed class AiOptionsResolverTests
{
    private ServiceProvider? _services;

    [TestCleanup]
    public void Cleanup()
    {
        InternalApp.ServiceProvider = null!;
        _services?.Dispose();
    }

    [TestMethod]
    public void StrictDatabaseMode_RejectsProviderReadFailure()
    {
        var provider = new FakeProviderStore { Failure = new InvalidOperationException("read failed") };
        Configure("db", provider);

        var error = Assert.ThrowsExactly<CustomException>(() => AiOptionsResolver.Resolve(false));

        StringAssert.Contains(error.Message, "读取 AI 渠道失败");
    }

    [TestMethod]
    public void StrictDatabaseMode_RejectsMissingProviderStore()
    {
        Configure("db", null);

        var error = Assert.ThrowsExactly<CustomException>(() => AiOptionsResolver.Resolve(false));

        StringAssert.Contains(error.Message, "读取 AI 渠道失败");
    }

    [TestMethod]
    public void StrictDatabaseMode_EmptyProvidersStillUsesFileConfiguration()
    {
        Configure("db", new FakeProviderStore());

        var result = AiOptionsResolver.Resolve(false);

        Assert.AreEqual("ai.json", result.ProviderSource);
        Assert.AreEqual("file-key", result.Options.Providers.Single().ApiKey);
    }

    [TestMethod]
    public void EmptyProviders_ReportsDatabaseGlobalConfigurationAsSource()
    {
        Configure("db", new FakeProviderStore(), """{"Provider":"qwen","Providers":[{"Provider":"qwen","ApiKey":"db-key"}]}""");

        var result = AiOptionsResolver.Resolve(false);

        Assert.AreEqual("ai_config", result.ProviderSource);
        Assert.AreEqual("db-key", result.Options.Providers.Single().ApiKey);
    }

    [TestMethod]
    public void AutoMode_ProviderFailureFallsBackWithWarning()
    {
        Configure("auto", new FakeProviderStore { Failure = new InvalidOperationException("read failed") });

        var result = AiOptionsResolver.Resolve(false);

        Assert.AreEqual("ai.json", result.ProviderSource);
        Assert.AreEqual("file-key", result.Options.Providers.Single().ApiKey);
        Assert.IsTrue(result.Warnings.Any(x => x.Contains("读取 AI 渠道失败")));
    }

    [TestMethod]
    public void DatabaseProviders_AreReadAgainAndReplaceOldKey()
    {
        var provider = new FakeProviderStore { Items = [Snapshot("first-key")] };
        Configure("db", provider);

        var first = AiOptionsResolver.Resolve(false);
        provider.Items = [Snapshot("second-key")];
        var second = AiOptionsResolver.Resolve(false);

        Assert.AreEqual("ai_provider", first.ProviderSource);
        Assert.AreEqual("first-key", AiLlmClient.ResolveProvider(first.Options).ApiKey);
        Assert.AreEqual("second-key", AiLlmClient.ResolveProvider(second.Options).ApiKey);
        Assert.AreEqual(2, provider.ReadCount);
    }

    [TestMethod]
    public void FileMode_DoesNotReadProviderStore()
    {
        var provider = new FakeProviderStore { Failure = new InvalidOperationException("must not read") };
        Configure("file", provider);

        var result = AiOptionsResolver.Resolve(false);

        Assert.AreEqual("ai.json", result.ProviderSource);
        Assert.AreEqual(0, provider.ReadCount);
    }

    private void Configure(string source, FakeProviderStore? provider, string? globalJson = null)
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["AiConfig:Source"] = source,
            ["AiOptions:Provider"] = "qwen",
            ["AiOptions:Providers:0:Provider"] = "qwen",
            ["AiOptions:Providers:0:ApiKey"] = "file-key"
        }).Build();
        _ = new AppSettings(configuration);
        var services = new ServiceCollection().AddSingleton<IAiConfigStore>(new FakeConfigStore(globalJson));
        if (provider != null) services.AddSingleton<IAiProviderStore>(provider);
        _services = services.BuildServiceProvider();
        InternalApp.ServiceProvider = _services;
        InternalApp.WebHostEnvironment = null!;
    }

    private static AiProviderSnapshot Snapshot(string key) => new()
    {
        Provider = "qwen",
        Name = "primary",
        BaseUrl = "https://example.test",
        ApiKey = key,
        Model = "model"
    };

    private sealed class FakeConfigStore(string? value) : IAiConfigStore
    {
        public string GetSectionJson(string section) => value!;
        public bool TryGetSectionJson(string section, out string json, out string error)
        {
            json = GetSectionJson(section);
            error = null!;
            return true;
        }
    }

    private sealed class FakeProviderStore : IAiProviderStore
    {
        public IReadOnlyList<AiProviderSnapshot> Items { get; set; } = [];
        public Exception? Failure { get; init; }
        public int ReadCount { get; private set; }

        public IReadOnlyList<AiProviderSnapshot> GetEnabledProviders()
        {
            ReadCount++;
            if (Failure != null) throw Failure;
            return Items;
        }
    }
}
