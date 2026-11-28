namespace eThangAgent.ToolDomain.Tests;

/// <summary>Contract tests for the 'computer' tool (task-11 brief): dispatch to the
///     IComputerAccess seam, the exact output-annotation lines, vision withhold, the
///     effect-evidence advisory, failure formatting with retry hints, and cancellation
///     propagation.</summary>
public class ComputerToolTests
{
  // ---- scripted seam fake ----

  private sealed class ScriptedComputerAccess : IComputerAccess
  {
    public ComputerOutcome Next { get; set; } = new ComputerOutcome.Receipt(false, "accepted", null, null);
    public List<ComputerCommand> Commands { get; } = [];
    public List<CancellationToken> Tokens { get; } = [];

    public Task<ComputerOutcome> ExecuteAsync(ComputerCommand command, CancellationToken ct = default)
    {
      Commands.Add(command);
      Tokens.Add(ct);
      return Task.FromResult(Next);
    }
  }

  private sealed class FixedVision(bool accepts) : IImageInputCapability
  {
    public bool AcceptsImages => accepts;
  }

  private static ComputerTool Make(ScriptedComputerAccess fake, bool vision = true) =>
      new(fake, new FixedVision(vision));

  private static string Args(string inner) =>
      "{" + "\"timeoutSeconds\":120" + (inner.Length == 0 ? "" : "," + inner) + "}";

  private static async Task<ToolResult> Call(ScriptedComputerAccess fake, string inner, bool vision = true)
  {
    ComputerTool tool = Make(fake, vision);
    return await tool.ExecuteAsync(new RawToolInput("computer", Args(inner)),
        ct: TestContext.Current.CancellationToken).ConfigureAwait(true);
  }

  private static ComputerOutcome.Observation Obs(string tree = "# tree", bool withImage = false) => new(
      tree,
      "state-1",
      [new ComputerElement(3, "button", "Button", "OK", null, [1, 2, 3, 4], true, false,
          ["Invoke"], false, false, true, false, null, null, null)],
      new ComputerFrameRef("frame-1", 800, 600),
      null,
      withImage ? new ToolResultImage("image/png", Convert.ToBase64String([1, 2, 3])) : null);

  // ---- definition contract ----

  [Fact]
  public void Definition_NameAndRequired()
  {
    ComputerTool tool = Make(new ScriptedComputerAccess());
    Assert.Equal("computer", tool.Definition.Name);
    Assert.Equal(["timeoutSeconds", "action"], tool.Definition.RequiredParameters);
  }

  [Fact]
  public void Definition_DescriptionDocumentsActionsKeysAndOutputLines()
  {
    string d = Make(new ScriptedComputerAccess()).Definition.Description;
    // every action
    foreach (string a in new[] { "list_apps", "list_windows", "observe", "click", "drag",
             "scroll", "type", "set_value", "select_text", "select_option", "key", "paste", "perform_action", "stop" })
    {
      Assert.Contains(a, d, StringComparison.Ordinal);
    }

    // key surface
    foreach (string k in new[] { "app_ref", "include_screenshot", "disable_diffing", "target",
             "mouse_button", "click_count", "modifiers", "strategy", "return_state", "from_target",
             "to", "scroll_direction", "scroll_amount", "text", "value", "prefix", "suffix",
             "selection_type", "repeat", "hold_seconds", "format", "action_name", "reason" })
    {
      Assert.Contains(k, d, StringComparison.Ordinal);
    }

    // output contract lines verbatim
    Assert.Contains("[computer] ok", d, StringComparison.Ordinal);
    Assert.Contains("dispatch=", d, StringComparison.Ordinal);
    Assert.Contains("[computer] screenshot withheld: model has no image input", d, StringComparison.Ordinal);
    Assert.Contains("[computer] effect_evidence=unchanged", d, StringComparison.Ordinal);
    Assert.Contains("Error [Code]:", d, StringComparison.Ordinal);
    Assert.Contains("retry=", d, StringComparison.Ordinal);

    // error codes
    Assert.Contains("APP_NOT_FOUND", d, StringComparison.Ordinal);
    Assert.Contains("ELEMENT_UNAVAILABLE", d, StringComparison.Ordinal);

    // ranges
    Assert.Contains("0..100", d, StringComparison.Ordinal);

    // positivity rules (fix round 1, F6)
    Assert.Contains("pid must be positive", d, StringComparison.Ordinal);
    Assert.Contains("window_id must be positive", d, StringComparison.Ordinal);
    Assert.Contains("1..100", d, StringComparison.Ordinal);
    Assert.Contains("0..30", d, StringComparison.Ordinal);
  }

  /// <summary>The selector form and its two failure codes are part of the contract: a model
  ///     that does not read them re-observes to find an index it could have named, and reads
  ///     AMBIGUOUS_ELEMENT as an internal fault instead of a request to pick one candidate.
  ///     </summary>
  [Fact]
  public void Definition_DescriptionDocumentsTheElementSelectorAndAmbiguousElement()
  {
    string d = Make(new ScriptedComputerAccess()).Definition.Description;

    Assert.Contains("{type: element, role: <string>, name: <string>}", d, StringComparison.Ordinal);
    Assert.Contains("{type: element, handle: <string>}", d, StringComparison.Ordinal);
    Assert.Contains("An element target takes EXACTLY ONE of index, handle, or role and name - naming two is an InvalidParameterValue error", d, StringComparison.Ordinal);
    Assert.Contains("role is matched case-insensitively against the role the observe rows show", d, StringComparison.Ordinal);
    Assert.Contains("An EXACT name match wins outright", d, StringComparison.Ordinal);
    Assert.Contains("AMBIGUOUS_ELEMENT", d, StringComparison.Ordinal);
    Assert.Contains("reobserve (ELEMENT_UNAVAILABLE, AMBIGUOUS_ELEMENT, STALE_STATE", d, StringComparison.Ordinal);
  }

  /// <summary>A handle is the addressing form that survives renumbering, so the contract has to
  ///     say so: a model that reads only the index form re-observes after every expansion to
  ///     find an index it could have carried from the observation it already had.</summary>
  [Fact]
  public void Definition_DescriptionStatesThatAHandleSurvivesReObservation()
  {
    string d = Make(new ScriptedComputerAccess()).Definition.Description;

    Assert.Contains("Every element row carries a handle rendered as #<handle> immediately before its role",
        d, StringComparison.Ordinal);
    Assert.Contains("A handle SURVIVES re-observation while an index does not", d, StringComparison.Ordinal);
    Assert.Contains("A handle target resolves to that element's CURRENT index in the latest observation, so a click by handle needs no fresh observe",
        d, StringComparison.Ordinal);
    Assert.Contains("A handle the latest observation does not carry is ELEMENT_UNAVAILABLE naming the handle",
        d, StringComparison.Ordinal);
    Assert.Contains("A row whose runtime id could not be read renders no #token", d, StringComparison.Ordinal);
  }

  /// <summary>The standing preference is part of the contract: the tree is the first choice
  ///     for every action, and pixels are for surfaces that have no tree. A caller that does
  ///     not read this reaches for a coordinate while the element it wants is listed.</summary>
  [Fact]
  public void Definition_DescriptionStatesTheAccessibilityTreeIsPreferredOverPixels()
  {
    string d = Make(new ScriptedComputerAccess()).Definition.Description;

    Assert.Contains(
        "The accessibility tree is the first choice for every action: when an element you need is in the tree, address it by index - " +
        "an element target is preferred whenever one exists, because it names the control rather than a pixel and survives the window moving, resizing, or being partly covered.",
        d, StringComparison.Ordinal);
    Assert.Contains(
        "A screenshot and coordinate targets are for surfaces with no tree - a canvas, a remote desktop, a video frame, a drawing - " +
        "and for the cases the tree cannot express: a drag between two arbitrary points, or a control whose row you have but whose pattern refuses the action.",
        d, StringComparison.Ordinal);
  }

  /// <summary>The scroll disclosure is documented verbatim: the row token, the header line,
  ///     and the three states the header names.</summary>
  [Fact]
  public void Definition_DescriptionDocumentsTheScrollTokenAndHeaderLine()
  {
    string d = Make(new ScriptedComputerAccess()).Definition.Description;

    Assert.Contains("`scroll=<position>%/<view>%`", d, StringComparison.Ordinal);
    Assert.Contains("`horizontal=<position>%`", d, StringComparison.Ordinal);
    Assert.Contains("one `scroll:` line per scrollable element", d, StringComparison.Ordinal);
    Assert.Contains("at the top, at the end, or partway down with more below", d, StringComparison.Ordinal);
  }

  /// <summary>The zoom space and the size change are documented verbatim: a caller that does not
  ///     read this carries a coordinate from an earlier image into this one, or converts a zoomed
  ///     pixel it should have used as-is.</summary>
  [Fact]
  public void Definition_DescriptionDocumentsTheZoomSpaceAndTheSizeChange()
  {
    string d = Make(new ScriptedComputerAccess()).Definition.Description;

    Assert.Contains(
        "A zoomed observation adds a `zoom:` line naming the region the image was cropped from and stating that its x and y are pixels of THAT zoomed image: " +
        "a coordinate target resolves such a pixel against that region, so the pixel you read off the zoomed image is used as-is and needs no conversion.",
        d, StringComparison.Ordinal);
    Assert.Contains(
        "When this observation's raster is a different size from the previous observation of the same window, the header adds a `size changed:` line naming the previous size " +
        "and stating that a coordinate read from that earlier image is not valid for this one - read the coordinate off the image in THIS result.",
        d, StringComparison.Ordinal);
    Assert.Contains(
        "An observation whose raster size matches the previous one, or the first observation of a window, states neither line.",
        d, StringComparison.Ordinal);
  }

  /// <summary>The region parameter states the zoomed image's own pixels are what a coordinate
  ///     target takes, and that a region running off the raster is reported as the part that
  ///     exists.</summary>
  [Fact]
  public void Definition_RegionParameter_StatesTheZoomedSpaceAndTheClamp()
  {
    IReadOnlyList<ToolParameter> parameters = Make(new ScriptedComputerAccess()).Definition.Parameters;
    ToolParameter region = Assert.Single(parameters, p => p.Name == "region");

    Assert.Contains("A region that runs off the raster is delivered as the part that exists, and the header names that part.",
        region.Description, StringComparison.Ordinal);
    Assert.Contains("a coordinate read off the zoomed image is resolved against that region as-is, never converted",
        region.Description, StringComparison.Ordinal);
  }

  /// <summary>A click that cannot run has to leave the caller with one followable alternative.
  ///     The contract names both branches and states that the refusal carries the element's own
  ///     box, so a caller that reads it knows the coordinate it is being sent to instead of
  ///     guessing at bounds it was never shown.</summary>
  [Fact]
  public void Definition_DescriptionDocumentsTheClickRefusalAndItsTwoAlternatives()
  {
    string d = Make(new ScriptedComputerAccess()).Definition.Description;

    Assert.Contains(
        "When a click on an element fails as ACTION_UNAVAILABLE because the element advertises no invoke/toggle pattern, the refusal names the ONE action that works instead",
        d, StringComparison.Ordinal);
    Assert.Contains(
        "an element that advertises SelectionItem or ExpandCollapse is addressed by select_option, which selects the named option through that pattern and needs no coordinate at all",
        d, StringComparison.Ordinal);
    Assert.Contains(
        "an element that advertises neither is addressed by a coordinate click, and the refusal states that element's own box - the same `box=[x,y,w,h]` its observe row carries, in the same space a coordinate target accepts - so the coordinate to click is named in the refusal rather than left for you to guess.",
        d, StringComparison.Ordinal);
  }

  /// <summary>select_option's contract is documented verbatim: the action, the resolution
  ///     order, the read-back the receipt states, and the two failure wordings. A model that
  ///     does not read them clicks the dropdown arrow, which lands on whatever is under the
  ///     point because the popup is a separate window.</summary>
  [Fact]
  public void Definition_DescriptionDocumentsSelectOptionAndItsResolutionOrder()
  {
    string d = Make(new ScriptedComputerAccess()).Definition.Description;

    Assert.Contains("select_option selects ONE option by name in a combo box, a list, or an option group", d, StringComparison.Ordinal);
    Assert.Contains(
        "It resolves in one of two ways, in this order: when the target is itself a selectable item, that item is selected; " +
        "otherwise the target must open a popup, so it is expanded, the descendant whose name matches value is selected, and the popup is collapsed again.",
        d, StringComparison.Ordinal);
    Assert.Contains("reads=<what the control now reads>", d, StringComparison.Ordinal);
    Assert.Contains("quoting both the value you asked for and the value the control reads, never reported as success", d, StringComparison.Ordinal);
    Assert.Contains("A value matching no option is NOT_SELECTABLE listing the option names that do exist (at most 20, with the remainder counted)", d, StringComparison.Ordinal);
    Assert.Contains("A target supporting neither the SelectionItem nor the ExpandCollapse pattern is NOT_SELECTABLE naming the patterns it does advertise", d, StringComparison.Ordinal);
    Assert.Contains("perform_action accepts action_name 'select' when the element advertises SelectionItem", d, StringComparison.Ordinal);
  }

  /// <summary>The receipt states what the control reads, not only that something was sent:
  ///     a select_option receipt without the read-back is the claim this action exists to
  ///     replace.</summary>
  [Fact]
  public async Task SelectOption_ReceiptStatesWhatTheControlNowReads()
  {
    ScriptedComputerAccess fake = new()
    {
      Next = new ComputerOutcome.Receipt(true, "accepted", null, null) { Reads = "Yes" },
    };

    ToolResult result = await Call(fake,
        "\"action\":\"select_option\",\"target\":{\"type\":\"element\",\"index\":3},\"value\":\"Yes\"").ConfigureAwait(true);

    Assert.Equal("[computer] ok select_option action_sent=true dispatch=accepted reads=Yes", result.Content);
  }

  /// <summary>An action that observes nothing carries no read-back, so its ok line is
  ///     byte-identical to what it was before select_option existed.</summary>
  [Fact]
  public async Task ReceiptWithoutAReadBack_RendersNoReadsSuffix()
  {
    ScriptedComputerAccess fake = new() { Next = new ComputerOutcome.Receipt(true, "accepted", null, null) };

    ToolResult result = await Call(fake,
        "\"action\":\"click\",\"target\":{\"type\":\"element\",\"index\":3}").ConfigureAwait(true);

    Assert.Equal("[computer] ok click action_sent=true dispatch=accepted", result.Content);
  }

  [Fact]
  public void Definition_ObjectShapedParameters_AreAdvertisedAsObject()
  {
    // The wire schema must advertise app_ref/target/from_target/to as JSON
    // objects: a "string" schema made the model JSON-encode the object into a
    // string, which the strict parser then rejected as InvalidParameterType.
    IReadOnlyList<ToolParameter> parameters = Make(new ScriptedComputerAccess()).Definition.Parameters;
    foreach (string name in new[] { "app_ref", "target", "from_target", "to" })
    {
      ToolParameter p = Assert.Single(parameters, q => q.Name == name);
      Assert.Equal(ToolParameterType.ObjectValue, p.Type);
    }
  }

  // ---- parser errors surface as Error [code]: message ----

  [Fact]
  public async Task UnknownAction_SurfacesParserError()
  {
    ToolResult result = await Call(new ScriptedComputerAccess(), "\"action\":\"warp\"");
    Assert.True(result.IsError);
    Assert.StartsWith("Error [InvalidAction]:", result.Content, StringComparison.Ordinal);
  }

  [Fact]
  public async Task MissingAppRef_SurfacesMissingParameter()
  {
    ToolResult result = await Call(new ScriptedComputerAccess(), "\"action\":\"observe\"");
    Assert.True(result.IsError);
    Assert.StartsWith("Error [MissingParameter]:", result.Content, StringComparison.Ordinal);
  }

  /// <summary>scroll_amount is a percentage of the region's content, and the contract says so
  ///     in the parameter and in the description: a page count or a wheel notch moves a
  ///     content-dependent amount, so a caller told 'pages' cannot ask for half a page.
  ///     </summary>
  [Fact]
  public void Definition_ScrollAmountIsAPercentageOfTheRegionsContent()
  {
    ToolDefinition definition = Make(new ScriptedComputerAccess()).Definition;
    ToolParameter amount = Assert.Single(definition.Parameters, p => p.Name == "scroll_amount");

    Assert.Contains("as a PERCENTAGE", amount.Description, StringComparison.Ordinal);
    Assert.Contains(
        "scroll_amount is a PERCENTAGE of the scrolled region's own content, not a page count and not a wheel notch: 50 moves half of it.",
        definition.Description, StringComparison.Ordinal);
    Assert.Contains(
        "a wheel is only the fallback where no scrollable region is behind the point.",
        definition.Description, StringComparison.Ordinal);
  }

  [Fact]
  public async Task OutOfRangeScrollAmount_SurfacesInvalidParameterValue()
  {
    ToolResult result = await Call(new ScriptedComputerAccess(),
        "\"action\":\"scroll\",\"target\":{\"type\":\"element\",\"index\":1},\"scroll_direction\":\"down\",\"scroll_amount\":101");
    Assert.True(result.IsError);
    Assert.StartsWith("Error [InvalidParameterValue]:", result.Content, StringComparison.Ordinal);
  }

  [Fact]
  public async Task ParserError_NeverTouchesTheSeam()
  {
    ScriptedComputerAccess fake = new();
    _ = await Call(fake, "\"action\":\"warp\"");
    Assert.Empty(fake.Commands);
  }

  // ---- observe: tree as content, images attach, withhold notice ----

  [Fact]
  public async Task Observe_RendersTreeTextAsContent()
  {
    ScriptedComputerAccess fake = new() { Next = Obs() };
    ToolResult result = await Call(fake, "\"action\":\"observe\",\"app_ref\":{\"pid\":42}");
    Assert.False(result.IsError);
    Assert.Equal("# tree", result.Content);
    Assert.Null(result.Images);
    ComputerCommand.Observe command = Assert.IsType<ComputerCommand.Observe>(Assert.Single(fake.Commands));
    Assert.False(command.IncludeScreenshot);
  }

  [Fact]
  public async Task Observe_ScreenshotAttachesWhenModelAcceptsImages()
  {
    ScriptedComputerAccess fake = new() { Next = Obs(withImage: true) };
    ToolResult result = await Call(fake,
        "\"action\":\"observe\",\"app_ref\":{\"pid\":42},\"include_screenshot\":true", vision: true);
    Assert.False(result.IsError);
    Assert.Equal("# tree", result.Content);
    ToolResultImage image = Assert.Single(result.Images!);
    Assert.Equal("image/png", image.MediaType);
    ComputerCommand.Observe command = Assert.IsType<ComputerCommand.Observe>(Assert.Single(fake.Commands));
    Assert.True(command.IncludeScreenshot);
  }

  [Fact]
  public async Task Observe_ScreenshotWithheldWhenModelHasNoImageInput()
  {
    ScriptedComputerAccess fake = new() { Next = Obs(withImage: true) };
    ToolResult result = await Call(fake,
        "\"action\":\"observe\",\"app_ref\":{\"pid\":42},\"include_screenshot\":true", vision: false);
    Assert.False(result.IsError);
    Assert.Contains("# tree", result.Content, StringComparison.Ordinal);
    Assert.Contains("[computer] screenshot withheld: model has no image input", result.Content, StringComparison.Ordinal);
    Assert.Null(result.Images);
    ComputerCommand.Observe command = Assert.IsType<ComputerCommand.Observe>(Assert.Single(fake.Commands));
    Assert.True(command.IncludeScreenshot);
  }

  [Fact]
  public async Task Observe_RequestedScreenshotButSeamReturnsNone_AttachesNothing()
  {
    ScriptedComputerAccess fake = new() { Next = Obs() };
    ToolResult result = await Call(fake,
        "\"action\":\"observe\",\"app_ref\":{\"pid\":42},\"include_screenshot\":true", vision: true);
    Assert.False(result.IsError);
    Assert.Null(result.Images);
    Assert.DoesNotContain("withheld", result.Content, StringComparison.Ordinal);
  }

  // ---- receipt: ok line, dispatch status, return_state tree, advisory ----

  [Fact]
  public async Task Click_RendersExactOkLine()
  {
    ScriptedComputerAccess fake = new() { Next = new ComputerOutcome.Receipt(true, "accepted", null, null) };
    ToolResult result = await Call(fake, "\"action\":\"click\",\"target\":{\"type\":\"element\",\"index\":3}");
    Assert.False(result.IsError);
    Assert.Equal("[computer] ok click action_sent=true dispatch=accepted", result.Content);
  }

  [Fact]
  public async Task Stop_RendersOkLineWithPossiblySent()
  {
    ScriptedComputerAccess fake = new() { Next = new ComputerOutcome.Receipt(false, "possibly_sent", null, null) };
    ToolResult result = await Call(fake, "\"action\":\"stop\"");
    Assert.False(result.IsError);
    Assert.Equal("[computer] ok stop action_sent=false dispatch=possibly_sent", result.Content);
  }

  [Fact]
  public async Task Receipt_TreeTextAppendsPostActionTree()
  {
    ScriptedComputerAccess fake = new() { Next = new ComputerOutcome.Receipt(true, "accepted", null, "# post tree") };
    ToolResult result = await Call(fake,
        "\"action\":\"click\",\"target\":{\"type\":\"element\",\"index\":3},\"return_state\":\"compact\"");
    Assert.False(result.IsError);
    Assert.Equal("[computer] ok click action_sent=true dispatch=accepted\n# post tree", result.Content);
  }

  [Fact]
  public async Task Receipt_UnchangedEffectEvidence_AppendsAdvisoryOnPointerAction()
  {
    ScriptedComputerAccess fake = new() { Next = new ComputerOutcome.Receipt(true, "accepted", "unchanged", null) };
    ToolResult result = await Call(fake, "\"action\":\"click\",\"target\":{\"type\":\"element\",\"index\":3}");
    Assert.False(result.IsError);
    Assert.Contains("[computer] effect_evidence=unchanged - the app state is byte-identical; do not repeat the same coordinate; prefer an element index or keyboard",
        result.Content, StringComparison.Ordinal);
  }

  [Fact]
  public async Task Receipt_ChangedEffectEvidence_NoAdvisory()
  {
    ScriptedComputerAccess fake = new() { Next = new ComputerOutcome.Receipt(true, "accepted", "clicked", null) };
    ToolResult result = await Call(fake, "\"action\":\"click\",\"target\":{\"type\":\"element\",\"index\":3}");
    Assert.False(result.IsError);
    Assert.DoesNotContain("effect_evidence=unchanged", result.Content, StringComparison.Ordinal);
  }

  [Fact]
  public async Task Receipt_UnchangedEvidence_OnKeyboardAction_NoAdvisory()
  {
    ScriptedComputerAccess fake = new() { Next = new ComputerOutcome.Receipt(true, "accepted", "unchanged", null) };
    ToolResult result = await Call(fake, "\"action\":\"key\",\"text\":\"Return\"");
    Assert.False(result.IsError);
    Assert.DoesNotContain("effect_evidence=unchanged", result.Content, StringComparison.Ordinal);
  }

  // ---- failure formatting with retry hints ----

  [Theory]
  [InlineData("APP_NOT_FOUND", "retry")]
  [InlineData("ELEMENT_UNAVAILABLE", "reobserve")]
  [InlineData("STALE_STATE", "reobserve")]
  [InlineData("CONTROLLER_BUSY", "never")]
  [InlineData("NOT_SETTABLE", "never")]
  [InlineData("INTERNAL", "retry")]
  public async Task Failure_RendersErrorBlockWithRetryHint(string code, string hint)
  {
    ScriptedComputerAccess fake = new() { Next = new ComputerOutcome.Failure(code, "boom") };
    ToolResult result = await Call(fake, "\"action\":\"click\",\"target\":{\"type\":\"element\",\"index\":3}");
    Assert.True(result.IsError);
    Assert.Contains("Error [" + code + "]: boom", result.Content, StringComparison.Ordinal);
    Assert.Contains("retry=" + hint, result.Content, StringComparison.Ordinal);
  }

  // ---- command building and cancellation ----

  [Fact]
  public async Task Commands_BuildSeamRecordsFromValidInput()
  {
    ScriptedComputerAccess fake = new() { Next = new ComputerOutcome.Receipt(true, "accepted", null, null) };
    _ = await Call(fake, "\"action\":\"type\",\"text\":\"hi\",\"return_state\":\"full\"");
    ComputerCommand.TypeText command = Assert.IsType<ComputerCommand.TypeText>(Assert.Single(fake.Commands));
    Assert.Equal("hi", command.Text);
    Assert.Equal("full", command.ReturnState);
  }

  [Fact]
  public async Task CallerCancellation_PropagatesIntoTheSeam()
  {
    using CancellationTokenSource cts = new();
    await cts.CancelAsync().ConfigureAwait(true);
    ScriptedComputerAccess fake = new();
    ComputerTool tool = Make(fake);
    // the caller's token rides into the seam's ExecuteAsync
    _ = await tool.ExecuteAsync(new RawToolInput("computer", Args("\"action\":\"list_apps\"")), cts.Token).ConfigureAwait(true);
    Assert.True(Assert.Single(fake.Tokens).IsCancellationRequested);
  }
}
