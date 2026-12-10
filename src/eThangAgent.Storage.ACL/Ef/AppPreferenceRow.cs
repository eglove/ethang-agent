namespace eThangAgent.Storage.ACL.Ef;

public sealed class AppPreferenceRow
{
  public string Key { get; set; } = null!;

  public string Value { get; set; } = null!;

  public DateTimeOffset UpdatedAt { get; set; }
}
