using System.Reflection;

namespace eThangAgent.Cli;

/// <summary>The version a deployment carries.
///     <para>READ FROM THE ASSEMBLY THE BUILD STAMPED: a release stamps the tag's version into
///     the build, a local build carries the placeholder in Directory.Build.props, and the
///     informational version carries the source revision appended after a '+', which is not
///     part of the version.</para></summary>
internal static class ProductVersion
{
  /// <summary>The version this launcher carries.</summary>
  internal static string Current => Of(typeof(ProductVersion).Assembly);

  /// <summary>The version one assembly carries, without the source revision suffix.</summary>
  /// <param name="assembly">The assembly to read.</param>
  internal static string Of(Assembly assembly)
  {
    ArgumentNullException.ThrowIfNull(assembly);

    string? informational = assembly
        .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
    string version = informational ?? assembly.GetName().Version?.ToString() ?? "0.0.0";
    int suffix = version.IndexOf('+', StringComparison.Ordinal);
    return suffix < 0 ? version : version[..suffix];
  }
}
