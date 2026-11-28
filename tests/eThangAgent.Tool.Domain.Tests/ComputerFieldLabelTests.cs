namespace eThangAgent.ToolDomain.Tests;

/// <summary>A fill_form field's label is the control it addresses, rendered so a caller can
///     read it back. It is not a dump of the target record: that repeated every unset member
///     and buried the one fact the line exists to carry.</summary>
public class ComputerFieldLabelTests
{
  [Fact]
  public void Label_ForAnIndexedTarget_IsTheElementIndex()
  {
    ComputerFormField field = new(ComputerTarget.Element(7), "set_value", "Ada");

    Assert.Equal("element 7", field.Label);
  }

  [Fact]
  public void Label_ForARoleAndNameTarget_NamesBoth()
  {
    ComputerFormField field = new(ComputerTarget.Selector("Edit", "First Name"), "set_value", "Ada");

    Assert.Equal("element by role 'Edit' and name 'First Name'", field.Label);
  }

  [Fact]
  public void Label_ForAHandleTarget_NamesTheHandle()
  {
    ComputerFormField field = new(ComputerTarget.ByHandle("2a.d0a74"), "set_value", "Ada");

    Assert.Equal("element by handle 2a.d0a74", field.Label);
  }

  /// <summary>The label never contains the record's own rendering, which is what a caller
  ///     used to be handed.</summary>
  [Fact]
  public void Label_NeverRendersTheTargetRecord()
  {
    ComputerFormField field = new(ComputerTarget.Element(1), "set_value", "Ada");

    Assert.DoesNotContain("ComputerTarget", field.Label, StringComparison.Ordinal);
    Assert.DoesNotContain("ElementIndex", field.Label, StringComparison.Ordinal);
  }
}
