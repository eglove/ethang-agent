using System.Globalization;
using System.Text;

namespace eThangAgent.CapabilityDomain;

public static class CapabilityReferenceRenderer
{
  public static string Render(ICapabilityRegistry registry)
  {
    ArgumentNullException.ThrowIfNull(registry);
    StringBuilder sb = new("## Available actions");
    foreach (ProviderCapabilities provider in registry.Providers)
    {
      string names = string.Join(", ", provider.Actions.Select(a => a.Name));
      _ = sb.Append('\n').Append(CultureInfo.InvariantCulture, $"{provider.Id}: {names}");
    }
    _ = sb.Append('\n').Append(DetailLine);
    return sb.ToString();
  }

  /// <summary>The one line that sends the model to the surfaces carrying the detail: the
  ///     name index above says what exists, and these two say what it takes.</summary>
  public const string DetailLine =
      "Call Tools.List() for every action with its parameters, and Tools.Describe(\"<name>\") " +
      "for one action's full contract.";
}
