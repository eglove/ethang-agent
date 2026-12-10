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
  [InlineData(-1)]
  [InlineData(-7)]
  public void New_WithConcurrencyBelowZero_IsRefusedNamingTheValue(int maxConcurrency)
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
    Assert.True(definition.HasConcurrencyLimit);
  }

  /// <summary>A DEFINITION MAY DECLARE NO CEILING, and that is a different fact from declaring a
  ///     limit of one.
  ///     <para>THE DIFFERENCE IS WHAT THE SCRIPT GETS. A limit of one runs every fan-out one item
  ///     at a time; no limit leaves the script's own <c>maxConcurrency</c> as the only number in
  ///     force, which is what a workflow created from a file carries - the file's script is the
  ///     author's own statement of what it wants.</para></summary>
  [Fact]
  public void New_WithNoCeiling_IsNotTheSameAsALimitOfOne()
  {
    WorkflowDefinition unlimited = WorkflowDefinition.New("demo", Script, null, null, null, Now,
        WorkflowDefinition.NoConcurrencyLimit);

    Assert.Equal(WorkflowDefinition.NoConcurrencyLimit, unlimited.MaxConcurrency);
    Assert.False(unlimited.HasConcurrencyLimit);
    Assert.NotEqual(WorkflowDefinition.DefaultMaxConcurrency, unlimited.MaxConcurrency);
  }

  /// <summary>The documented default is unchanged for the inline route: a caller who says nothing
  ///     still gets one session at a time.</summary>
  [Fact]
  public void New_WithAnOmittedLimit_TakesTheStatedFallback()
  {
    Assert.Equal(1, New().MaxConcurrency);
    Assert.Equal(WorkflowDefinition.NoConcurrencyLimit,
        WorkflowDefinition.New("demo", Script, null, null, null, Now,
            WorkflowDefinition.NoConcurrencyLimit).MaxConcurrency);
  }

  [Fact]
  public void WithMaxConcurrency_Zero_ClearsTheCeiling()
  {
    WorkflowDefinition limited = New(maxConcurrency: 2);

    WorkflowDefinition cleared = limited.WithMaxConcurrency(0, Now.AddMinutes(1));

    Assert.False(cleared.HasConcurrencyLimit);
    Assert.Equal(limited.NextVersion, cleared.Version);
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
  public void WithMaxConcurrency_BelowZero_IsRefusedNamingTheValue()
  {
    WorkflowDefinition definition = New();
    WorkflowInputException refusal = Assert.Throws<WorkflowInputException>(
        () => definition.WithMaxConcurrency(-1, Now.AddMinutes(1)));
    Assert.Contains("-1", refusal.Message, StringComparison.Ordinal);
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
