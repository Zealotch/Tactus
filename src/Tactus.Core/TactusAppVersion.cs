using System.Reflection;

namespace Tactus.Core;

public static class TactusAppVersion
{
    public const string Fallback = "1.0.0";

    public static string Current { get; } = Resolve(typeof(TactusAppVersion).Assembly);

    public static string Resolve(Assembly? assembly)
    {
        if (assembly is null)
            return Fallback;

        var info = assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        if (!string.IsNullOrWhiteSpace(info))
        {
            var plusIdx = info.IndexOf('+');
            var clean = (plusIdx > 0 ? info[..plusIdx] : info).Trim();
            if (!string.IsNullOrWhiteSpace(clean))
                return clean;
        }

        return assembly.GetName().Version?.ToString(3) ?? Fallback;
    }
}
