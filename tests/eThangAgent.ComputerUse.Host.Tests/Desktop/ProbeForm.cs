using System.Globalization;

namespace eThangAgent.ComputerUse.Host.Tests.Desktop;

/// <summary>A real WinForms window with the control shapes a job application puts on one
///     screen: two text boxes, a combo box with a real option list, a check box, and a button
///     that records the fact it was pressed.
///     <para>It exists so the broker's form and element paths can be driven against a live
///     accessibility tree instead of a double. The defects it is here to catch are the kind
///     that only appear against a real provider: an action that addresses the wrong control,
///     a pattern that refuses, a write that does not land. A fake cannot fail those.</para>
///     <para>Every member the tests read is written on the UI thread and read from the test
///     thread, so each one takes the form's own lock rather than assuming it is safe.</para>
///     </summary>
internal sealed class ProbeForm : Form
{
  // The Controls collection disposes every child on the form's own disposal, so the fields
  // below are owned rather than leaked.
#pragma warning disable CA2213
  private readonly TextBox _firstName = new() { Name = "FirstNameBox", AccessibleName = "First Name", Location = new Point(20, 20), Width = 200 };
  private readonly TextBox _lastName = new() { Name = "LastNameBox", AccessibleName = "Last Name", Location = new Point(20, 60), Width = 200 };
  private readonly ComboBox _state = new() { Name = "StateBox", AccessibleName = "State", Location = new Point(20, 100), Width = 200 };
  private readonly CheckBox _veteran = new() { Name = "VeteranBox", AccessibleName = "Protected Veteran", Location = new Point(20, 140), Width = 200, Text = "Protected Veteran" };
  private readonly Button _submit = new() { Name = "SubmitButton", AccessibleName = "Submit", Location = new Point(20, 180), Width = 200, Text = "Submit" };
#pragma warning restore CA2213

  private readonly Lock _gate = new();
  private int _submitCount;

  /// <summary>A window titled uniquely per instance, so two runs never address each other's
  ///     window.</summary>
  public ProbeForm()
  {
    Text = "eThang probe " + Guid.NewGuid().ToString("N", CultureInfo.InvariantCulture);
    AccessibleName = Text;
    _state.Items.AddRange(["-- Select --", "Missouri", "Oregon"]);
    _state.SelectedIndex = 0;
    _state.DropDownStyle = ComboBoxStyle.DropDownList;
    _submit.Click += (_, _) => CountSubmit();
    Controls.Add(_firstName);
    Controls.Add(_lastName);
    Controls.Add(_state);
    Controls.Add(_veteran);
    Controls.Add(_submit);
    StartPosition = FormStartPosition.Manual;
    Location = new Point(40, 40);
    ClientSize = new Size(260, 230);
  }

  /// <summary>How many times the Submit button was pressed. The form path must never move
  ///     this: fill_form presses no button.</summary>
  public int SubmitCount
  {
    get
    {
      lock (_gate)
      {
        return _submitCount;
      }
    }
  }

  /// <summary>What the state combo box is selected on, as the control itself reports it.
  ///     </summary>
  public string StateSelection
  {
    get
    {
      lock (_gate)
      {
        return _state.Text;
      }
    }
  }

  /// <summary>Whether the veteran box is checked, as the control itself reports it.</summary>
  public bool VeteranChecked
  {
    get
    {
      lock (_gate)
      {
        return _veteran.Checked;
      }
    }
  }

  private void CountSubmit()
  {
    lock (_gate)
    {
      _submitCount++;
    }
  }
}
