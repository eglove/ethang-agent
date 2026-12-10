namespace eThangAgent.Storage.ACL.Ef;

public sealed class ModelCatalogCacheRow
{
  public string Provider { get; set; } = null!;

  public string PayloadJson { get; set; } = null!;

  public DateTimeOffset FetchedAt { get; set; }
}
