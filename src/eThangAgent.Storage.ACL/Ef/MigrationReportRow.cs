namespace eThangAgent.Storage.ACL.Ef;

public sealed class MigrationReportRow
{
  public int MigrationVersion { get; set; }

  public string PayloadJson { get; set; } = null!;

  public DateTimeOffset RecordedAt { get; set; }
}
