namespace eThangAgent.WorkflowDomain.Tests;

public class WorkflowValidationReportTests
{
  [Fact]
  public void AValidReport_IsValid_AndCarriesTheNodeCount()
  {
    WorkflowValidationReport report = WorkflowValidationReport.Valid(3);
    Assert.True(report.IsValid);
    Assert.Equal(3, report.NodeCount);
    Assert.Empty(report.Errors);
  }

  [Fact]
  public void AnInvalidReport_IsInvalid_AndKeepsTheErrorsInDocumentOrder()
  {
    WorkflowValidationReport report = WorkflowValidationReport.Invalid([
        WorkflowValidationError.Node("first", WorkflowValidationErrorKind.UnknownActionKind,
            "'NotAThing' is not an action kind."),
        WorkflowValidationError.Node("second", WorkflowValidationErrorKind.InvalidStructure,
            "an action needs a kind."),
    ]);
    Assert.False(report.IsValid);
    Assert.Equal(["first", "second"],
        [.. report.Errors.Select(error => error.ActionId ?? string.Empty)]);
  }

  [Fact]
  public void ADocumentLevelError_CarriesNoActionId()
  {
    WorkflowValidationReport report = WorkflowValidationReport.Invalid(
        WorkflowValidationError.Document(WorkflowValidationErrorKind.WrongRootKind,
            "the root kind is Dialog; a workflow's root kind is Workflow."));
    WorkflowValidationError error = Assert.Single(report.Errors);
    Assert.Null(error.ActionId);
    Assert.Equal(WorkflowValidationErrorKind.WrongRootKind, error.Kind);
  }

  [Fact]
  public void ANodeError_RendersTheActionIdFirst()
  {
    WorkflowValidationError error = WorkflowValidationError.Node("score",
        WorkflowValidationErrorKind.UnknownActionKind, "'NotAThing' is not an action kind.");
    Assert.Equal("score: 'NotAThing' is not an action kind.", error.ToString());
  }

  [Fact]
  public void ADocumentError_RendersTheMessageAlone()
  {
    WorkflowValidationError error = WorkflowValidationError.Document(
        WorkflowValidationErrorKind.MalformedYaml, "line 4: mapping values are not allowed here.");
    Assert.Equal("line 4: mapping values are not allowed here.", error.ToString());
  }

  [Fact]
  public void TheReport_RendersOneLinePerFault()
  {
    WorkflowValidationReport report = WorkflowValidationReport.Invalid([
        WorkflowValidationError.Document(WorkflowValidationErrorKind.MalformedYaml, "line 2: bad"),
        WorkflowValidationError.Node("n1", WorkflowValidationErrorKind.InvalidStructure, "no kind"),
    ]);
    Assert.Equal(["line 2: bad", "n1: no kind"], report.Lines);
  }
}
