using System.Reflection;

namespace Common.Utils
{
    /// <summary>
    /// 读取程序集级特性
    /// 以 <see cref="Assembly"/> 重载定位目标程序集；泛型重载只是"用目标程序集内任一类型间接指定程序集"的便捷写法，
    /// 静态类不能作为泛型类型实参（CS0718），此类调用方应直接传入 <see cref="Assembly"/>。
    /// </summary>
    public static class AssemblyAttributeReader
    {
        private const string DefaultCompany = "PMI";

        private const string DefaultProduct = "TestApp.GUI";

        /// <summary>读取 <paramref name="assembly"/> 的 <see cref="AssemblyCompanyAttribute"/>。</summary>
        public static string GetCompany(Assembly assembly)
        {
            ArgumentNullException.ThrowIfNull(assembly);

            var company = assembly.GetCustomAttribute<AssemblyCompanyAttribute>()?.Company;
            return string.IsNullOrEmpty(company) ? DefaultCompany : company;
        }

        /// <summary>读取 <paramref name="assembly"/> 的 <see cref="AssemblyProductAttribute"/>。</summary>
        public static string GetProduct(Assembly assembly)
        {
            ArgumentNullException.ThrowIfNull(assembly);

            var product = assembly.GetCustomAttribute<AssemblyProductAttribute>()?.Product;
            return string.IsNullOrEmpty(product) ? DefaultProduct : product;
        }

        /// <summary>读取 <typeparamref name="T"/> 所在程序集的 <see cref="AssemblyCompanyAttribute"/>。</summary>
        public static string GetCompany<T>() => GetCompany(typeof(T).Assembly);

        /// <summary>读取 <typeparamref name="T"/> 所在程序集的 <see cref="AssemblyProductAttribute"/>。</summary>
        public static string GetProduct<T>() => GetProduct(typeof(T).Assembly);
    }
}
