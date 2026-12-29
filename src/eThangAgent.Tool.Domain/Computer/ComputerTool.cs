using System.Globalization;
using System.Text;
using eThangAgent.SharedKernel;

namespace eThangAgent.ToolDomain;

/// <summary>The 'computer' tool (task-11): the model's single door to desktop
///     automation. Input is parsed strictly by <see cref="ComputerToolInput"/>,
///     mapped onto the task-9 <see cref="ComputerCommand"/> records, executed
///     through <see cref="IComputerAccess"/>, and rendered on the fixed output
///     contract: observation trees verbatim, one ok line per action, screenshots
///     attached only when the model can see them, unchanged-effect advisories, and
///     typed failure blocks carrying the seam's retry hint. The seam never throws
///     domain errors - failures arrive as <see cref="ComputerOutcome.Failure"/>
///     values and are rendered, not caught.</summary>
public sealed class ComputerTool(IComputerAccess access, IImageInputCapability vision) : ITool
{
  private readonly IComputerAccess _access = access ?? throw new ArgumentNullException(nameof(access));
  private readonly IImageInputCapability _vision = vision ?? throw new ArgumentNullException(nameof(vision));

  /// <summary>The wire name of every admitted action, in advertisement order.</summary>
  private static readonly string[] ActionNames =
  [
    "list_apps", "list_windows", "list_monitors", "observe", "click", "drag", "scroll", "type",
    "set_value", "select_text", "select_option", "key", "paste", "perform_action", "stop",
    "locate_image", "read_text", "key_sequence", "read_clipboard", "changes", "sequence",
  ];

  /// <inheritdoc />
  public ToolDefinition Definition { get; } = new(
      "computer",
      BuildDescription(),
      [
        new ToolParameter(ToolTimeout.ParameterName, ToolParameterType.WholeNumber, ToolTimeout.ParameterDescription, Minimum: 1),
        new ToolParameter("action", ToolParameterType.Text,
            "Exactly one of list_apps, list_windows, list_monitors, observe, click, drag, scroll, type, set_value, select_text, select_option, key, paste, perform_action, stop, locate_image, read_text, key_sequence, read_clipboard, changes, sequence (case-sensitive)."),
        new ToolParameter("app_ref", ToolParameterType.ObjectValue,
            "Object selecting the surface: exactly one of name (string), pid (integer), aumid (string), or monitor (integer display index), optionally plus window_id (integer) for an app. Required for list_windows and observe; optional elsewhere. The bare-string shorthand is not accepted."),
        new ToolParameter("target", ToolParameterType.ObjectValue,
            "{type: element, index: <int >= 0>}, {type: element, handle: <string>}, {type: element, role: <string>, name: <string>}, or {type: coordinate, x: <int >= 0>, y: <int >= 0>, frame: <string, optional>}. Required for click, scroll, set_value, select_text, select_option, perform_action; optional for type and paste."),
        new ToolParameter("include_screenshot", ToolParameterType.Flag,
            "Optional, observe only (default false): capture a screenshot of the window."),
        new ToolParameter("disable_diffing", ToolParameterType.Flag,
            "Optional, observe only (default false): skip tree diffing and return the full tree."),
        new ToolParameter("force", ToolParameterType.Flag,
            "Optional, observe only (default false): always re-scan and return the full tree, whatever the previous observation was. " +
            "Same effect as disable_diffing; use it when a delta or no-change answer looks wrong."),
        new ToolParameter("offset", ToolParameterType.WholeNumber,
            "Optional, observe only (default 0): the element index to start this page at. The tree text's paging line names the offset that reaches the next page."),
        new ToolParameter("limit", ToolParameterType.WholeNumber,
            "Optional, observe only (default 400, max 2000): how many elements this page carries. A larger tree is paged, never silently cut."),
        new ToolParameter("mouse_button", ToolParameterType.Text,
            "Optional, click only: left | right | middle (default left)."),
        new ToolParameter("click_count", ToolParameterType.WholeNumber,
            "Optional, click only: integer >= 1 (default 1). Never clamped."),
        new ToolParameter("modifiers", ToolParameterType.Text,
            "Optional, click and drag: plus-joined ctrl|alt|shift|win tokens, e.g. ctrl+shift (default none)."),
        new ToolParameter("strategy", ToolParameterType.Text,
            "Optional: auto | a11y | event (default auto). Accepted on click, scroll, type, set_value, and key."),
        new ToolParameter("return_state", ToolParameterType.Text,
            "Optional: compact | full | none (default compact) - request the post-action element tree. Accepted on every action except list_apps, list_windows, observe, and stop. Use none to opt out of the post-action state when you do not need it."),
        new ToolParameter("from_target", ToolParameterType.ObjectValue,
            "Required, drag only: the drag start target, same shape as target."),
        new ToolParameter("to", ToolParameterType.ObjectValue,
            "Required, drag only: the drag end target, same shape as target."),
        new ToolParameter("scroll_direction", ToolParameterType.Text,
            "Required, scroll only: up | down | left | right (case-sensitive)."),
        new ToolParameter("scroll_amount", ToolParameterType.WholeNumber,
            "Required, scroll only: integer 0..100 - how much of the region's content to move, as a PERCENTAGE (50 moves half a page). Never clamped."),
        new ToolParameter("text", ToolParameterType.Text,
            "Required for type, select_text, key, key_sequence, and paste: the characters to type, the text to select, a key name or X-keysym chord, the characters to press as keys, or the paste content. Non-empty. " +
            "Key names (case-insensitive): a-z, 0-9, F1-F24, Return, Enter, Tab, Escape, Esc, Backspace, Delete, Del, Insert, Home, End, PageUp, Prior, PageDown, Next, Up, Down, Left, Right, Space. " +
            "Modifiers join with '+' and come first: ctrl, control, alt, shift, win, super, meta (e.g. ctrl+shift+Tab, alt+F4). One key per call; repeat and hold_seconds repeat it."),
        new ToolParameter("value", ToolParameterType.Text,
            "Required, set_value only: the replacement value, non-empty."),
        new ToolParameter("prefix", ToolParameterType.Text,
            "Optional, select_text only: extend the selection forward by this text."),
        new ToolParameter("suffix", ToolParameterType.Text,
            "Optional, select_text only: extend the selection backward by this text."),
        new ToolParameter("selection_type", ToolParameterType.Text,
            "Optional, select_text only: text | cursor_before | cursor_after (default text)."),
        new ToolParameter("repeat", ToolParameterType.WholeNumber,
            "Optional, key only: integer 1..100 (default 1). Never clamped."),
        new ToolParameter("hold_seconds", ToolParameterType.WholeNumber,
            "Optional, key only: number 0..30 (default none). Never clamped."),
        new ToolParameter("format", ToolParameterType.Text,
            "Optional, paste only: text | md | html (default text)."),
        new ToolParameter("action_name", ToolParameterType.Text,
            "Required, perform_action only: the element action to invoke, non-empty; must be one the target element advertises (checked at execution time)."),
        new ToolParameter("reason", ToolParameterType.Text,
            "Optional, stop only: why computer control is being released."),
        new ToolParameter("template_path", ToolParameterType.Text,
            "Required, locate_image only: the image file to find inside the window's raster. The template needs visual variation (a shape, icon, or text); a flat patch is refused."),
        new ToolParameter("min_score", ToolParameterType.WholeNumber,
            "Optional, locate_image only: the match threshold 0..1 (default 0.8). Never clamped."),
        new ToolParameter("document_text", ToolParameterType.Flag,
            "Optional, observe only (default false): return the surface's document text in reading order instead of the element rows. " +
            "The tree's text rows are assembled into lines by the boxes they occupy, so a page whose tree splits every line into per-word fragments arrives as one block. " +
            "A document-text observation renders no rows, so index targets stay gated until a tree observation arrives."),        new ToolParameter("region", ToolParameterType.ObjectValue,
            "Optional, observe and read_text: {x, y, width, height} in DELIVERED-RASTER pixels. " +
            "observe crops the screenshot to that rect and resamples it up to fill the delivery ceiling, so text too small to read at whole-window scale arrives legible; " +
            "read_text restricts the OCR to that area. " +
            "A region that runs off the raster is delivered as the part that exists, and the header names that part. " +
            "The zoomed image's own pixels are what a coordinate target takes: the header's `zoom:` line states the region the image was cropped from, and a coordinate read off the zoomed image is resolved against that region as-is, never converted."),
      ],
      [ToolTimeout.ParameterName, "action"],
      Keywords: ["desktop", "screen", "screenshot", "capture screen", "take screenshot", "display", "grab", "mouse", "keyboard", "click", "window", "gui", "ui automation"]
      );

  /// <summary>The description IS the contract: every action, key, range, output
  ///     annotation line, error code, and retry hint appears verbatim so the model
  ///     never guesses what it is looking at.</summary>
  private static string BuildDescription()
  {
    StringBuilder d = new();
    _ = d.Append("Control the desktop: list running apps, list or observe an app's windows, list the displays, or observe and act on a whole display,")
        .Append(" click, drag, scroll, type, set values, select text, press keys, paste, invoke element actions, locate an image, read text from a raster, or stop computer control.")
        .Append(" timeoutSeconds is mandatory. action is exactly one of ")
        .Append(string.Join(", ", ActionNames))
        .Append(" (case-sensitive).")
        .Append(" app_ref is an object with exactly one of name (string), pid (integer; pid must be positive), aumid (string), or monitor (integer display index), optionally plus window_id (integer; window_id must be positive) for an app;")
        .Append(" it is required for list_windows and observe. target is an object: {type: element, index: <int >= 0>}, {type: element, handle: <string>}, {type: element, role: <string>, name: <string>}, or {type: coordinate, x: <int >= 0>, y: <int >= 0>};")
        .Append(" it is required for click, scroll, set_value, select_text, select_option, and perform_action, optional for type and paste.")
        .Append(" An element target takes EXACTLY ONE of index, handle, or role and name - naming two is an InvalidParameterValue error, because the tool cannot know which one you meant.")
        .Append(" Every element row carries a handle rendered as #<handle> immediately before its role, for example ` [71] #1a2b Button \"Open\"`; the handle is the control's UIA runtime id, so it names the SAME control for the life of its window.")
        .Append(" A handle SURVIVES re-observation while an index does not: the tree is renumbered whenever a container expands, collapses, or a control appears, so index 71 in one observation can be a different control in the next, while #1a2b is still the button it named.")
        .Append(" A handle target resolves to that element's CURRENT index in the latest observation, so a click by handle needs no fresh observe; address by handle when you have the row from an earlier observation and the tree may have moved.")
        .Append(" A handle the latest observation does not carry is ELEMENT_UNAVAILABLE naming the handle - the window may have closed or the control been rebuilt - so observe again to see the handles the window carries now.")
        .Append(" A row whose runtime id could not be read renders no #token, and no handle target can name it; address such a row by index.")
        .Append(" A row whose name is longer than 200 characters renders its first 200 characters, an ellipsis, and a name_len=<total characters> token: the name was cut for display only, so the row stays addressable by index or handle, and a role-and-name selector still matches the FULL name.")
        .Append(" The selector form names the control instead of its position, so it survives the tree being renumbered between observations: role is matched case-insensitively against the role the observe rows show (for example 'button'), and name is matched against the row's name.")
        .Append(" An EXACT name match wins outright; only when no element carries the exact name does a case-insensitive match apply, so a page holding both 'Open' and 'open' resolves 'open' to the element that reads 'open'.")
        .Append(" The selector resolves against the latest observation of the referenced window and travels to the app as an element index - it is the same click, addressed by name.")
        .Append(" No element matching the selector is ELEMENT_UNAVAILABLE naming the role and name searched; more than one match is AMBIGUOUS_ELEMENT listing every candidate's index, role, name, and box, so you pick one by index rather than observing again.")
        .Append(" Observe accepts include_screenshot, disable_diffing, force, offset, limit, region, and document_text (force always re-scans and returns the full tree); stop accepts reason; drag takes from_target and to; perform_action takes action_name;")
        .Append(" select_text takes prefix, suffix, and selection_type; select_option takes value; key takes repeat and hold_seconds; paste takes format; click takes mouse_button, click_count, and modifiers.")
        .Append(" select_option selects ONE option by name in a combo box, a list, or an option group, through the accessibility pattern rather than a click: the option is chosen by its name, so it works whether or not the control's popup is a separate window.")
        .Append(" It resolves in one of two ways, in this order: when the target is itself a selectable item, that item is selected; otherwise the target must open a popup, so it is expanded, the descendant whose name matches value is selected, and the popup is collapsed again.")
        .Append(" The receipt states what the control READS after the selection: `[computer] ok select_option action_sent=true dispatch=accepted reads=<what the control now reads>`. A read-back that does not reflect the option you named is refused as NOT_SELECTABLE quoting both the value you asked for and the value the control reads, never reported as success.")
        .Append(" A value matching no option is NOT_SELECTABLE listing the option names that do exist (at most 20, with the remainder counted), so you can name one of them instead of observing again.")
        .Append(" A target supporting neither the SelectionItem nor the ExpandCollapse pattern is NOT_SELECTABLE naming the patterns it does advertise: a plain text edit carries no option, and set_value or type is the action for it.")
        .Append(" perform_action accepts action_name 'select' when the element advertises SelectionItem, which selects that one list item or radio button without naming an option.")
        .Append(" locate_image takes template_path (an image file to find inside the window's raster) and min_score (0..1, default 0.8);").Append(" read_text takes an optional region {x, y, width, height} in raster pixels.")
        .Append(" read_clipboard takes no argument and returns the host clipboard's text as a `clipboard: <N> character(s)` line followed by the text verbatim, or `(the clipboard holds no text)` when it is empty: it is the read half of paste, so a copy made in any app (ctrl+c, or a Copy menu) arrives as text without a screenshot or an accessibility tree.")
        .Append(ChangesContract).Append(SequenceContract)
        .Append(" These two are the vision path for surfaces that expose pixels instead of an accessibility tree - a remote desktop, a video frame, a drawing:")
        .Append(" they render one line per finding carrying x, y, width, height, centre, and score (matches) or confidence (words), all in RASTER pixels - the same space a coordinate target accepts, so a reported centre is usable as-is.")
        .Append(" A template with no visual variation is refused rather than matched everywhere.")
        .Append(" Every input action naming an app_ref for an APP brings that window to the foreground first, automatically: injection reaches whatever window holds focus, so the tool focuses the target rather than requiring the caller to ask.")
        .Append(MonitorContract())
        .Append(" When the target still is not foreground, the FOREGROUND_REQUIRED refusal names the process that holds it - its pid, its executable file name, and its main window title - so you can see what you are competing with instead of guessing.")
        .Append(" The check is per WINDOW, not per process: an app with several windows can hold the foreground with one of them while the action is aimed at another, so a target naming window_id is verified against THAT window, and a target naming only a pid is verified against the app's first visible window. The refusal names both windows - the target window's pid and id, and the foreground window's pid, id, executable, and title - so a click that aimed at the wrong window of the right app reads as exactly that.")
        .Append(" An observation of a window states a `foreground:` line: either that this window holds the foreground, or which window does, with its pid, id, executable, and title - so you know before you act whether input aimed at this window will be refused.")
        .Append(" When a bring-forward was attempted, the refusal also states that it was attempted and what the attempt returned; when the foreground process's identity cannot be read (it exited, or its window has no title), the refusal names the pid alone and says the identity was unavailable rather than inventing a name.")
        .Append(" A native Open or Save dialog is an ordinary window, not a special case: observe it, set_value its file-name edit to the ABSOLUTE path, then click its Open or Save button by element index.")
        .Append(" Both steps are UIA operations on the dialog itself, so neither depends on which window holds focus; type and Return do, and are the fallback only when the edit exposes no Value pattern.")
        .Append(" Click the button by element rather than by coordinate - a coordinate on it lands on the type-ahead suggestion list, which is a separate popup over the button - and never type the path followed by Return, because Return goes to whatever holds focus and the dialog frequently does not.")
        .Append(" A set_value receipt is verified against the element's read-back over a short settle window; a write the element never took is refused as NOT_SETTABLE naming BOTH the value written and the value the element reads now, so a write that did nothing is never reported as success.")
         .Append(" Every observation carries a pointer block: the line `pointer: cursor=(x,y)` states where the cursor is, and each of the most recent pointer events since the previous observation follows as `at N: <kind> <button|direction> (x,y)` - a drag reads `at N: drag left (x,y) -> (x,y)` with both endpoints on the one line, never two clicks.")
         .Append(" The events are numbered from 1 and newest last, at most 10; an observation with no pointer input since the previous one says `no pointer events since the previous observation` rather than omitting the block.")
         .Append(" The pointer points are in the same space as the element boxes, so a point is usable as a coordinate target as-is. The trail is cleared by every observation, so the numbers always describe this result and never a stale one.")
         .Append(" When a screenshot is delivered the raster carries the overlay automatically - a crosshair at the cursor and one numbered disc at each point an `at` line names, numbered to match - so the image and the text cannot disagree. There is no parameter to request it, and it is drawn whether or not you asked for the screenshot.")
        .Append(" The accessibility tree is the first choice for every action: when an element you need is in the tree, address it by index - an element target is preferred whenever one exists, because it names the control rather than a pixel and survives the window moving, resizing, or being partly covered.")
        .Append(" A screenshot and coordinate targets are for surfaces with no tree - a canvas, a remote desktop, a video frame, a drawing - and for the cases the tree cannot express: a drag between two arbitrary points, or a control whose row you have but whose pattern refuses the action.")
        .Append(" Reaching for a coordinate while the element is listed is the slower and more fragile path, so prefer the element and fall back to pixels only when the element path is unavailable.")
         .Append(" When a click on an element fails as ACTION_UNAVAILABLE because the element advertises no invoke/toggle pattern, the refusal names the ONE action that works instead: ")
         .Append("an element that advertises SelectionItem or ExpandCollapse is addressed by select_option, which selects the named option through that pattern and needs no coordinate at all; ")
         .Append("an element that advertises neither is addressed by a coordinate click, and the refusal states that element's own box - the same `box=[x,y,w,h]` its observe row carries, in the same space a coordinate target accepts - so the coordinate to click is named in the refusal rather than left for you to guess.")
        .Append(ScrollContract())
        .Append(" Membership: mouse_button left|right|middle; modifiers plus-joined ctrl|alt|shift|win; strategy auto|a11y|event;")
        .Append(" return_state compact|full|none; selection_type text|cursor_before|cursor_after; paste format text|md|html; scroll_direction up|down|left|right.")
        .Append(" Key names are case-insensitive: a-z, 0-9, F1-F24, punctuation, Return, Enter, Tab, Escape, Esc, Backspace, Delete, Del, Insert, Home, End, PageUp, Prior, PageDown, Next, Up, Down, Left, Right, Space;")
        .Append(" punctuation resolves through the active keyboard layout, so '.' is the period key and '!' carries the shift it needs;")
        .Append(" modifiers ctrl|control|alt|shift|win|super|meta join with '+' and come first (ctrl+shift+Tab). One key per call.")
        .Append(" key_sequence takes literal text in text and presses it one character at a time, each character as the key chord the active keyboard layout produces for it - the physical-keyboard path, for surfaces that read key codes and drop injected text (a canvas, a remote console). A newline presses Return and a tab presses Tab. The whole sequence is expanded before the first key is pressed, so a character the active layout cannot produce refuses the call naming the character and its position with nothing pressed at all. text is at most 2000 characters per call; the receipt states `[computer] <N> key chords dispatched`, and a send that fails part-way reports dispatch=possibly_sent naming how many chords landed.")
        .Append(" document_text true returns the observed surface's document text in reading order instead of the element rows: the tree's text rows are assembled into lines by the boxes they occupy - rows sharing a line joined in x order, lines in y order - so a page whose accessibility tree splits every line into per-word fragments arrives as the block it reads as. The header states how many lines were assembled from how many text rows. A surface whose tree carries no text rows says so and names how many rows it does carry. A document-text observation renders no rows, so index targets stay gated until a tree observation arrives, while a role-and-name or handle target still resolves against the observation on record.")
        .Append(" Observe shows one page of the element tree: 400 elements by default, starting at offset. When elements exist beyond the page, the tree text ends with a `paging:` line naming the total and the offset that reaches the next page - so a large tree is walked page by page and never silently cut. A tree deeper than the walk's depth cap says so in that line, and elements below that depth are not reachable by paging.")
        .Append(" Output: observe renders the element tree text as content; with include_screenshot true the screenshot is attached as an image when the model has image input,")
        .Append(" otherwise the line `[computer] screenshot withheld: model has no image input` is appended (the capture is still requested).")
        .Append(" A screenshot is downscaled so its longest edge is at most 1280 pixels, and the tree header's `coordinates:` line states the contract exactly:")
        .Append(" a coordinate target takes DELIVERED-RASTER pixels - the pixel you read off the image, never multiplied by anything. When the text in a region is too small to read, observe again with region={x,y,width,height} to get that area zoomed.")
        .Append(" A zoomed observation adds a `zoom:` line naming the region the image was cropped from and stating that its x and y are pixels of THAT zoomed image: a coordinate target resolves such a pixel against that region, so the pixel you read off the zoomed image is used as-is and needs no conversion.")
        .Append(" Every delivered raster also adds a `frame:` line naming the id its image was registered under. A coordinate target takes an optional frame member carrying that id and then resolves its pixel against THAT image, whatever was delivered after it; omitting frame addresses the newest delivered image. So a pixel read off a full-window image is still addressable after a zoom, and a pixel read off a zoom is addressable while it is the newest image.")
        .Append(" When this observation's raster is a different size from the previous observation of the same window, the header adds a `size changed:` line naming the previous size and stating that a coordinate read from that earlier image is not valid for this one - read the coordinate off the image in THIS result.")
        .Append(" An observation whose raster size matches the previous one, or the first observation of a window, states neither line.")
        .Append(" Every other action renders one line `[computer] ok <action> action_sent=<true|false> dispatch=<accepted|possibly_sent>`;")
        .Append(" when the command requested a post-action state and the receipt carries a tree, that tree is appended;")
        .Append(" when a click, drag, or scroll reports effect_evidence=unchanged, the line `[computer] effect_evidence=unchanged - the app state is byte-identical; do not repeat the same coordinate; prefer an element index or keyboard` is appended.")
        .Append(" Failures render `Error [Code]: <message>` plus a `retry=<hint>` line where hint is reobserve (ELEMENT_UNAVAILABLE, AMBIGUOUS_ELEMENT, STALE_STATE - the desktop moved or the selector was not specific enough, observe first),")
        .Append(" correct (COORDINATE_OUT_OF_RASTER - the pixel lies outside the delivered image and the call's own arguments are what must change),")
        .Append(" never (CONTROLLER_BUSY, CONTROL_STOPPED, NOT_SETTABLE, NOT_SELECTABLE, ACTION_UNAVAILABLE, VERSION_MISMATCH - repeating cannot help), or retry (everything else).")
        .Append(" Error codes: APP_NOT_FOUND, AMBIGUOUS_APP, ELEMENT_UNAVAILABLE, AMBIGUOUS_ELEMENT, STALE_STATE, COORDINATE_OUT_OF_RASTER, NOT_SETTABLE, NOT_SELECTABLE, ACTION_UNAVAILABLE, FOREGROUND_REQUIRED,")
        .Append(" CONTROLLER_BUSY, CONTROL_STOPPED, HELPER_UNAVAILABLE, VERSION_MISMATCH, TIMEOUT, INVALID_APP, LAUNCH_FAILED, INTERNAL. Parser errors use Error [Code]: too.");
    return d.ToString();
  }

  /// <summary>The sequence contract: one call performs an ordered list of actions, stopping on
  ///     the first failure.</summary>
  private const string SequenceContract =
      " sequence takes steps: a non-empty array of action objects, each the same shape as a single call (its own action, app_ref, target, and arguments). The steps run in order, one after another, and the sequence stops at the first step that fails: the failure names the step that failed and its index, and the steps after it do not run. Each step's receipt is appended to the result in order. A step cannot itself be a sequence.";

  /// <summary>The changes contract: what the watcher's change log answers, and how an
  ///     observe result carries the same section.</summary>
  private const string ChangesContract =
      " changes takes app_ref and returns what the background watcher saw change in that window since your last observation, without a full observe: one line per change naming how many elements were added and removed, one row per element, and a transient line when an element appeared and disappeared while you were thinking. A window whose accessibility tree never moves is compared by its pixels instead: a change there reads `pixels changed, about N% of the window` with no element rows, and a window whose size changed reads `the window's size changed`. A change the harness has put into words carries a `what changed: <sentence>` line under its own line; a change with no words yet carries only its rows. An observe result carries the same section automatically when the watcher recorded changes since your last look. A window nothing changed in says so rather than returning an empty success.";

  /// <summary>The display contract: what a monitor ref observes, what it does NOT do (bring a
  ///     window forward or demand a foreground), and how a display is named.</summary>
  private static string MonitorContract() =>
      " A display is a surface like a window, named app_ref={monitor: <index>} from list_monitors: observe returns a screenshot of that display and the element tree of every window on it - the taskbar, the desktop, and each app's controls - in ONE index space, so a control on the display is addressed by index, handle, or role and name exactly as it is inside a single window."
      + " A display target brings NO window forward and demands no foreground: input goes to whatever holds focus, and the observation's `focus:` line names that window, so where a keystroke lands is stated rather than assumed. A click at a coordinate lands on whatever is at that point."
      + " A window that straddles two displays appears in both, because the part of it that is on screen there is addressable there."
      + " list_monitors renders one line per display: its index, device name, bounds in physical pixels, DPI scale, and whether it is primary. A monitor index that does not exist is INVALID_APP naming the displays that do exist.";

  /// <summary>The scroll contract: what scroll_amount measures, where a region's position is
  ///     reported, and the ranges that are never clamped.</summary>
  private static string ScrollContract() =>
      " A scrollable region states its position on its own row as `scroll=<position>%/<view>%` - how far down it is scrolled and how much of its content is visible - plus `horizontal=<position>%` when it also scrolls sideways, and the tree header carries one `scroll:` line per scrollable element saying whether that region is at the top, at the end, or partway down with more below."
    + " Read that line before scrolling again: a region already at the end will not move, and a region partway down is the evidence that the content continues below what you were shown."
    + " Ranges, never clamped: scroll_amount 0..100, click_count >= 1, repeat 1..100, hold_seconds 0..30."
    + " scroll_amount is a PERCENTAGE of the scrolled region's own content, not a page count and not a wheel notch: 50 moves half of it. The region under a coordinate target is positioned through its accessibility scroll pattern, so the amount means the same in every app; a wheel is only the fallback where no scrollable region is behind the point.";

  /// <inheritdoc />
  public Task<ToolResult> ExecuteAsync(RawToolInput input, CancellationToken ct = default)
  {
    ArgumentNullException.ThrowIfNull(input);
    Result<ComputerToolInput> parsed = ComputerToolInput.Create(input.JsonArguments);
    if (!parsed.IsSuccess)
    {
      return Task.FromResult(Err(parsed.Error));
    }

    Result<ToolCallEnvelope> budget = ToolCallEnvelopeParser.Parse(input.Name, input.JsonArguments);
    return !budget.IsSuccess
      ? Task.FromResult(Err(budget.Error))
      : ToolExecution.RunAsync(input.Name, budget.Value.Timeout, token => RunAsync(parsed.Value, token), ct);
  }

  private async Task<ToolResult> RunAsync(ComputerToolInput v, CancellationToken ct)
  {
    ComputerOutcome outcome = await _access.ExecuteAsync(v.ToCommand(), ct).ConfigureAwait(false);
    return outcome switch
    {
      ComputerOutcome.Observation observation => RenderObservation(v, observation),
      ComputerOutcome.Receipt receipt => RenderReceipt(v, receipt),
      ComputerOutcome.VisionResult seen => RenderVision(v, seen),
      ComputerOutcome.Failure failure => RenderFailure(failure),
      _ => throw new InvalidOperationException("unreachable: outcome is a validated record family"),
    };
  }

  /// <summary>Observe: the tree text verbatim; the screenshot attaches only when the
  ///     model has image input, and a requested-but-unseeable capture appends the
  ///     withhold notice. The capture is requested from the seam regardless.</summary>
  private ToolResult RenderObservation(ComputerToolInput v, ComputerOutcome.Observation observation)
  {
    bool requested = v.Action == ComputerAction.Observe && v.IncludeScreenshot == true;
    string content = observation.TreeText;
    if (requested && !_vision.AcceptsImages)
    {
      content += "\n[computer] screenshot withheld: model has no image input";
    }

    IReadOnlyList<ToolResultImage>? images =
        observation.Screenshot is ToolResultImage shot && _vision.AcceptsImages ? [shot] : null;
    return new ToolResult(content, false, Images: images);
  }

  /// <summary>A vision result: one line per finding, each carrying the raster-pixel box
  ///     the model needs to address it. A locate_image with no match says so explicitly
  ///     rather than rendering an empty success, because "not found" is the answer.
  ///     </summary>
  private static ToolResult RenderVision(ComputerToolInput v, ComputerOutcome.VisionResult result)
  {
    StringBuilder sb = new();
    _ = sb.Append(CultureInfo.InvariantCulture,
        $"[computer] ok {ActionName(v.Action)} raster={result.RasterWidth}x{result.RasterHeight}");
    if (v.Action == ComputerAction.LocateImage)
    {
      _ = sb.Append(CultureInfo.InvariantCulture, $" matches={result.Matches.Count}");
      foreach (VisionMatch match in result.Matches)
      {
        _ = sb.Append(CultureInfo.InvariantCulture,
            $"\nmatch x={match.Bounds.X} y={match.Bounds.Y} width={match.Bounds.Width} height={match.Bounds.Height} centre=({match.Bounds.Centre.X},{match.Bounds.Centre.Y}) score={match.Score:0.###}");
      }

      if (result.Matches.Count == 0)
      {
        _ = sb.Append("\n[computer] no match at or above the threshold: the template is not in this raster, or the threshold is too high.");
      }
    }
    else
    {
      _ = sb.Append(CultureInfo.InvariantCulture, $" words={result.Words.Count}");
      foreach (VisionWord word in result.Words)
      {
        _ = sb.Append(CultureInfo.InvariantCulture,
            $"\nword \"{word.Text}\" x={word.Bounds.X} y={word.Bounds.Y} width={word.Bounds.Width} height={word.Bounds.Height} centre=({word.Bounds.Centre.X},{word.Bounds.Centre.Y}) confidence={word.Confidence:0.##}");
      }

      if (result.Words.Count == 0)
      {
        _ = sb.Append("\n[computer] no text was recognised in this raster or region.");
      }
    }

    _ = sb.Append("\n[computer] bounds are raster pixels: convert to a screen coordinate with the factor the observe header states.");
    return new ToolResult(sb.ToString(), false);
  }

  /// <summary>A seam failure: the standard error block plus the code's retry hint
  ///     line - the model reads the hint verbatim to plan its next move.</summary>
  private static ToolResult RenderFailure(ComputerOutcome.Failure failure) => new(
      $"Error [{failure.Code}]: {failure.Message}\nretry={ComputerErrorCodes.RetryHint(failure.Code)}", true);

  /// <summary>Actions: one ok line, then the unchanged-effect advisory for pointer
  ///     actions, then the post-action tree when one was requested and delivered.</summary>
  private static ToolResult RenderReceipt(ComputerToolInput v, ComputerOutcome.Receipt receipt)
  {
    StringBuilder sb = new();
    _ = sb.Append(CultureInfo.InvariantCulture,
          $"[computer] ok {ActionName(v.Action)} action_sent={(receipt.ActionSent ? "true" : "false")} dispatch={receipt.DispatchStatus}");

    if (receipt.Reads is { } reads)
    {
      _ = sb.Append(CultureInfo.InvariantCulture, $" reads={reads}");
    }

    if (receipt.Detail is { Length: > 0 } detail)
    {
      // Every line carries the prefix: a multi-line detail is one account of what the action
      // did, and an unprefixed continuation line would read as the tool's own output.
      foreach (string line in detail.Split('\n'))
      {
        _ = sb.Append('\n').Append(CultureInfo.InvariantCulture, $"[computer] {line}");
      }
    }

    if (receipt.EffectEvidence == "unchanged" && IsPointer(v.Action))
    {
      _ = sb.Append("\n[computer] effect_evidence=unchanged - the app state is byte-identical; do not repeat the same coordinate; prefer an element index or keyboard");
    }

    if (RequestedPostState(v) && receipt.TreeText is not null)
    {
      _ = sb.Append('\n').Append(receipt.TreeText);
    }

    return new ToolResult(sb.ToString(), false);
  }

  private static bool IsPointer(ComputerAction action) => action is ComputerAction.Click or ComputerAction.Drag or ComputerAction.Scroll;

  private static bool RequestedPostState(ComputerToolInput v) => v.ReturnState is not (null or "none");

  private static string ActionName(ComputerAction action) => ActionNames[(int)action];

  private static ToolResult Err(DomainError error) => new($"Error [{error.Code}]: {error.Message}", true);
}
