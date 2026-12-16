using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;

namespace Infrastructure.Helper
{
    public static class AssemblyUtils
    {
        /// <summary>输出目录扫描结果缓存。程序集在进程生命周期内不会变化，
        /// 缓存后可避免每个动态 API 控制器（ApiConvention → GetGenericTypeByName）、校验器装配重复扫盘 + LoadFrom。</summary>
        private static readonly object ScanLock = new object();
        private static List<Assembly> _cachedAssemblies;

        /// <summary>
        /// 获取应用中的所有程序集。
        /// 单个 dll 加载失败只告警并跳过、不中断启动：典型场景是模块已从新版本移除，
        /// 但服务器旧发布目录里残留了该 dll（其依赖 dll / 同级模块已被删），
        /// 此时直接 LoadFrom + 类型枚举会在启动阶段抛 FileNotFoundException / ReflectionTypeLoadException，
        /// 而 ApplicationParts 与 AddValidatorsFromAssemblies 两处装配都没有兜底，会导致整个宿主起不来。
        /// </summary>
        /// <returns></returns>
        public static IEnumerable<Assembly> GetAssemblies()
        {
            var cached = Volatile.Read(ref _cachedAssemblies);
            if (cached != null)
            {
                return cached;
            }

            lock (ScanLock)
            {
                if (_cachedAssemblies != null)
                {
                    return _cachedAssemblies;
                }

                var basePath = AppContext.BaseDirectory;
                // 从入口程序集名称推断项目前缀（如 ZR.Admin.WebApi -> ZR）
                // 这样即使项目类库被整体重命名（如改为 Foo.Model、Foo.Service），也能自动适配
                var entryAssembly = Assembly.GetEntryAssembly();
                var prefix = entryAssembly?.GetName()?.Name?.Split('.')?.FirstOrDefault() ?? "ZR";

                string[] files;
                try
                {
                    files = Directory.GetFiles(basePath, $"{prefix}*.dll");
                }
                catch (Exception ex)
                {
                    Log.WriteLine(ConsoleColor.Yellow, $"[Assembly] 扫描输出目录失败（{basePath}），本次不加载业务程序集：{ex.Message}");
                    files = Array.Empty<string>();
                }

                var loaded = new List<Assembly>(files.Length);
                foreach (var file in files)
                {
                    var fileName = Path.GetFileName(file);
                    try
                    {
                        var assembly = Assembly.LoadFrom(file);
                        // 立即触发一次类型枚举：缺依赖的残留 dll 会在这里以 ReflectionTypeLoadException 暴露，
                        // 而不是等到 MVC 装配控制器、装配校验器时才把宿主拖崩。
                        assembly.GetTypes();
                        loaded.Add(assembly);
                    }
                    catch (ReflectionTypeLoadException ex)
                    {
                        var detail = string.Join("; ", ex.LoaderExceptions
                            .Where(e => e != null)
                            .Select(e => e.Message)
                            .Distinct()
                            .Take(3));
                        Log.WriteLine(ConsoleColor.Yellow, $"[Assembly] 跳过 {fileName}：类型加载失败（多为模块已被移除、依赖 dll 不存在）：{detail}");
                    }
                    catch (Exception ex)
                    {
                        Log.WriteLine(ConsoleColor.Yellow, $"[Assembly] 跳过 {fileName}：{ex.GetType().Name}: {ex.Message}");
                    }
                }

                Log.WriteLine(ConsoleColor.DarkGray, $"[Assembly] 输出目录加载 {loaded.Count} 个程序集，跳过 {files.Length - loaded.Count} 个");
                _cachedAssemblies = loaded;
                return loaded;
            }
        }

        /// <summary>
        /// 获取应用中的所有Type
        /// </summary>
        /// <returns></returns>
        public static IEnumerable<Type> GetAllTypes()
        {
            var assemblies = GetAssemblies();
            return assemblies.SelectMany(p => p.GetTypes());
        }
        //获取泛型类名
        public static Type GetGenericTypeByName(string genericTypeName)
        {
            Type type = null;
            foreach (var assembly in GetAssemblies())
            {
                var baseType = assembly.GetTypes()
                    .FirstOrDefault(t => t.IsGenericType &&
                                         t.GetGenericTypeDefinition().Name.Equals(genericTypeName, StringComparison.Ordinal));
                if (baseType != null)
                {
                    return baseType?.GetGenericTypeDefinition();
                }
                

            }

            return type;
        }
        public static bool IsDerivedFromGenericBaseRepository(this Type? type, Type genericBase)
        {
            // 改用 FullName 比较，避免 GetGenericTypeByName 经 Assembly.LoadFrom 重复加载程序集
            // 导致 genericBase 与运行时 Type 不是同一实例、引用相等(==)判断失败，进而误删所有 action。
            var genericBaseFullName = genericBase.FullName;
            while (type != null && type != typeof(object))
            {
                var cur = type.IsGenericType ? type.GetGenericTypeDefinition() : type;
                if (genericBaseFullName != null && string.Equals(genericBaseFullName, cur.FullName, StringComparison.Ordinal))
                {
                    return true;
                }
                type = type.BaseType;
            }
            return false;
        }
    }
}
