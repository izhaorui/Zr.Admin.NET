using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using ZR.Workflow.Service;
using ZR.Workflow.Service.IService;

namespace ZR.Tests;

public class AppServiceScanTests
{
	[Fact]
	public void 扫描_以ZRWorkflow为根_收集ZR业务程序集并排除第三方()
	{
		List<Assembly> list = AppServiceExtensions.ResolveScanAssemblies(typeof(WfEngineService).Assembly);
		HashSet<string> hashSet = list.Select((Assembly a) => a.GetName().Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
		Assert.Contains("ZR.Workflow", hashSet);
		Assert.Contains("ZR.ServiceCore", hashSet);
		Assert.Contains("ZR.Repository", hashSet);
		Assert.DoesNotContain("Newtonsoft.Json", hashSet);
		Assert.DoesNotContain("Quartz", hashSet);
		Assert.Equal(hashSet.Count, list.Count);
	}

	[Fact]
	public void 注册_扫描结果包含已知AppService服务()
	{
		List<Assembly> source = AppServiceExtensions.ResolveScanAssemblies(typeof(WfEngineService).Assembly);
		ServiceCollection services = new ServiceCollection();
		int num = source.Sum((Assembly a) => AppServiceExtensions.Register(services, a));
		Assert.True(num > 0);
		Assert.Contains((IEnumerable<ServiceDescriptor>)services, (Predicate<ServiceDescriptor>)((ServiceDescriptor d) => d.ServiceType == typeof(IWfEngineService)));
		Assert.Contains((IEnumerable<ServiceDescriptor>)services, (Predicate<ServiceDescriptor>)((ServiceDescriptor d) => d.ServiceType == typeof(IWfWebhookService)));
	}
}
