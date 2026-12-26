using System;
using System.Linq;
using Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using Infrastructure.Attribute;

namespace ZR.Tests
{
	public class AppServiceConventionTests
	{
		private static ServiceDescriptor DescriptorOf(Type serviceType)
		{
			ServiceCollection serviceCollection = new ServiceCollection();
			AppServiceExtensions.Register(serviceCollection, typeof(AppServiceConventionTests).Assembly);
			return serviceCollection.First((ServiceDescriptor d) => d.ServiceType == serviceType);
		}

		[Fact]
		public void 约定推断_类名对应接口_注册接口与指定生命周期()
		{
			ServiceDescriptor serviceDescriptor = DescriptorOf(typeof(IConvService));
			Assert.Equal(typeof(ConvService), serviceDescriptor.ImplementationType);
			Assert.Equal(ServiceLifetime.Transient, serviceDescriptor.Lifetime);
		}

		[Fact]
		public void 约定推断_多接口实现_优先命中I加类名的接口()
		{
			ServiceDescriptor serviceDescriptor = DescriptorOf(typeof(IMultiService));
			Assert.Equal(typeof(MultiService), serviceDescriptor.ImplementationType);
		}

		[Fact]
		public void 无接口_裸标注_注册为自身且默认Scoped()
		{
			ServiceDescriptor serviceDescriptor = DescriptorOf(typeof(SelfOnlyService));
			Assert.Equal(typeof(SelfOnlyService), serviceDescriptor.ImplementationType);
			Assert.Equal(ServiceLifetime.Scoped, serviceDescriptor.Lifetime);
		}

		[Fact]
		public void 定位构造_显式指定服务类型与生命周期()
		{
			ServiceDescriptor serviceDescriptor = DescriptorOf(typeof(IExplicitService));
			Assert.Equal(typeof(ExplicitService), serviceDescriptor.ImplementationType);
			Assert.Equal(ServiceLifetime.Scoped, serviceDescriptor.Lifetime);
		}

		[Fact]
		public void 旧具名参数写法_继续有效()
		{
			ServiceDescriptor serviceDescriptor = DescriptorOf(typeof(ILegacyService));
			Assert.Equal(typeof(LegacyService), serviceDescriptor.ImplementationType);
			Assert.Equal(ServiceLifetime.Transient, serviceDescriptor.Lifetime);
		}
	}

	[AppService(LifeTime.Transient)]
	public class ConvService : IConvService
	{
	}

	[AppService(typeof(IExplicitService), LifeTime.Scoped)]
	public class ExplicitService : IExplicitService
	{
	}

	public interface IConvService
	{
	}

	public interface IExplicitService
	{
	}

	public interface ILegacyService
	{
	}

	public interface IMultiService
	{
	}

	public interface IUnrelated
	{
	}

	[AppService(ServiceType = typeof(ILegacyService), ServiceLifetime = LifeTime.Transient)]
	public class LegacyService : ILegacyService
	{
	}

	[AppService]
	public class MultiService : IUnrelated, IMultiService
	{
	}

	[AppService]
	public class SelfOnlyService
	{
	}
}
