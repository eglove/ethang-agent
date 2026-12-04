namespace eThangAgent.WorkflowDomain.Tests;

public class WorkflowDefinitionTests
{
  private const string Script = "return 1;";

  private static readonly DateTimeOffset Now = new(2026, 12, 3, 20, 4, 36, TimeSpan.Zero);

  private static WorkflowDefinition New(string? name = "demo", string? script = Script,
      int? maxConcurrency = null) =>
      WorkflowDefinition.New(name, script, null, maxConcurrency, null, Now);

  [Fact]
  public void New_StartsAtTheFirstVersion_WithAnUnassignedId()
  {
    WorkflowDefinition definition = New();
    Assert.Equal(WorkflowDefinition.FirstVersion, definition.Version);
    Assert.Equal(1, definition.Version);
    Assert.Equal(0, definition.Id);
    Assert.Equal(Now, definition.CreatedAt);
    Assert.Equal(Now, definition.UpdatedAt);
  }

  [Theory]
  [InlineData(null)]
  [InlineData("")]
  [InlineData("   ")]
  public void New_WithABlankName_IsRefusedNamingTheField(string? name)
  {
    WorkflowInputException refusal = Assert.Throws<WorkflowInputException>(() => New(name: name));
    Assert.Contains("name", refusal.Message, StringComparison.OrdinalIgnoreCase);
  }

  [Theory]
  [InlineData(null)]
  [InlineData("")]
  [InlineData("  \n  ")]
  public void New_WithABlankScript_IsRefusedNamingTheField(string? script)
  {
    WorkflowInputException refusal = Assert.Throws<WorkflowInputException>(() => New(script: script));
    Assert.Contains("script", refusal.Message, StringComparison.OrdinalIgnoreCase);
  }

  [Theory]
  [InlineData(0)]
  [InlineData(-1)]
  [InlineData(-7)]
  public void New_WithConcurrencyBelowOne_IsRefusedNamingTheValue(int maxConcurrency)
  {
    WorkflowInputException refusal = Assert.Throws<WorkflowInputException>(() => New(maxConcurrency: maxConcurrency));
    Assert.Contains(maxConcurrency.ToString(System.Globalization.CultureInfo.InvariantCulture),
        refusal.Message, StringComparison.Ordinal);
  }

  [Fact]
  public void New_WithConcurrencyUnset_TakesTheDocumentedDefault()
  {
    Assert.Equal(1, WorkflowDefinition.DefaultMaxConcurrency);
    Assert.Equal(WorkflowDefinition.DefaultMaxConcurrency, New().MaxConcurrency);
  }

  [Fact]
  public void New_WithConcurrencyOne_IsOneSessionAtATime()
  {
    WorkflowDefinition definition = New(maxConcurrency: 1);
    Assert.Equal(1, definition.MaxConcurrency);
  }

  [Fact]
  public void EachEdit_ProducesTheNextVersion()
  {
    WorkflowDefinition first = New();
    WorkflowDefinition second = first.WithScript("kind: Workflow\nid: edited", Now.AddMinutes(1));
    WorkflowDefinition third = second.WithName("renamed", Now.AddMinutes(2));
    Assert.Equal(1, first.Version);
    Assert.Equal(2, second.Version);
    Assert.Equal(3, third.Version);
  }

  [Fact]
  public void AnEdit_DoesNotMutateTheVersionItCameFrom()
  {
    WorkflowDefinition first = New();
    WorkflowDefinition second = first.WithDescription("prose", Now.AddMinutes(1));
    Assert.Equal(1, first.Version);
    Assert.Equal(2, second.Version);
    Assert.Null(first.Description);
    Assert.Equal("prose", second.Description);
  }

  [Fact]
  public void WithScript_WithABlankScript_IsRefused_AndLeavesTheVersionAlone()
  {
    WorkflowDefinition definition = New();
    _ = Assert.Throws<WorkflowInputException>(() => definition.WithScript("  ", Now.AddMinutes(1)));
    Assert.Equal(1, definition.Version);
  }

  [Fact]
  public void WithName_WithABlankName_IsRefusedNamingTheField()
  {
    WorkflowDefinition definition = New();
    WorkflowInputException refusal = Assert.Throws<WorkflowInputException>(
        () => definition.WithName(" ", Now.AddMinutes(1)));
    Assert.Contains("name", refusal.Message, StringComparison.OrdinalIgnoreCase);
  }

  [Fact]
  public void WithMaxConcurrency_BelowOne_IsRefusedNamingTheValue()
  {
    WorkflowDefinition definition = New();
    WorkflowInputException refusal = Assert.Throws<WorkflowInputException>(
        () => definition.WithMaxConcurrency(0, Now.AddMinutes(1)));
    Assert.Contains("0", refusal.Message, StringComparison.Ordinal);
  }

  [Fact]
  public void ABlankDescriptionAndEvidence_AreStoredAsNull()
  {
    WorkflowDefinition definition = WorkflowDefinition.New("demo", Script, "  ", null, "  ", Now);
    Assert.Null(definition.Description);
    Assert.Null(definition.EvidenceJson);
  }

  [Fact]
  public void TheScriptIsCarriedVerbatim() => Assert.Equal(Script, New().Script);
}
