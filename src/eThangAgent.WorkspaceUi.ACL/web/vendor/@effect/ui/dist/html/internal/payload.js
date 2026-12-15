import { nonTextInputTypes } from "./editable.js";
import { modifiers, pointerTypeOf } from "./pointer.js";
const HTML = "http://www.w3.org/1999/xhtml";
/**
 * The `pointerType` of a click-like event's payload. A click with `detail`
 * 0, or a pointer event with an empty `pointerType`, came from no pointer:
 * the keyboard, or a script. A pointer event reports its own type. Otherwise
 * the last `pointerdown` says which pointer it was, since a browser may
 * report a tap's `click` as a mouse's, as WebKit does. Without one, the
 * event's own type, and `"mouse"` last.
 */
const pressedWith = (name, event, last) => {
  const own = pointerTypeOf(event);
  if (own === "" || name === "click" && event.detail === 0) {
    return "";
  }
  return (name.startsWith("pointer") ? own : last ?? own) ?? "mouse";
};
const fieldsOf = (form, submitter) => {
  let data;
  try {
    data = new FormData(form, submitter);
  } catch {
    data = new FormData(form);
  }
  // No prototype, so fields named `constructor` or `__proto__` are kept like any other.
  const fields = Object.create(null);
  const entries = [];
  data.forEach((value, name) => {
    if (typeof value !== "string") return;
    entries.push([name, value]);
    if (!Object.hasOwn(fields, name)) fields[name] = value;
  });
  return {
    fields,
    entries
  };
};
/** The payload of `input` and `change` from `source`, the control that changed. */
const controlPayload = (source, event) => {
  const control = source;
  const e = event;
  const composing = e?.isComposing === true;
  const inputType = typeof e?.inputType === "string" ? e.inputType : "";
  const edit = {
    composing,
    inputType,
    ...selectionOf(control)
  };
  return control.localName === "input" ? {
    value: control.value,
    checked: control.checked === true,
    files: control.files ? Array.from(control.files) : noFiles,
    ...edit
  } : {
    value: String(control.value ?? ""),
    ...edit
  };
};
const noFiles = [];
const noSelection = {
  selectionStart: null,
  selectionEnd: null
};
export const isEditable = target => {
  const element = target;
  if (element?.namespaceURI === HTML) {
    const tag = element.localName;
    if (tag === "textarea" || tag === "select") return true;
    if (tag === "input") {
      return !nonTextInputTypes.has(element.type);
    }
  }
  return element?.isContentEditable === true;
};
const selectionOf = target => {
  const field = target;
  const tag = field?.localName;
  if (tag !== "input" && tag !== "textarea") return noSelection;
  try {
    const start = field.selectionStart;
    const end = field.selectionEnd;
    return typeof start === "number" && typeof end === "number" ? {
      selectionStart: start,
      selectionEnd: end
    } : noSelection;
  } catch {
    // Older browsers throw, rather than return `null`, for an input type without a selection.
    return noSelection;
  }
};
/**
 * Snapshot clipboard data during dispatch, while it is accessible.
 * Read text and files independently so a denied read preserves the other.
 */
const pastePayload = event => {
  const e = event;
  let text = "";
  let files = noFiles;
  try {
    text = e.clipboardData?.getData("text/plain") ?? "";
  } catch {}
  try {
    files = Array.from(e.clipboardData?.files ?? noFiles);
  } catch {}
  return {
    text,
    files
  };
};
/**
 * Whether `target`, where focus came from or goes, is inside `element`.
 * `null`, another window or nowhere, is not. An event a script made can name
 * any event target, such as the window, and `contains` throws for one that
 * isn't a node. Only the browser can tell: a node from another realm, such as
 * an iframe's adopted into this document, fails `instanceof Node`, and an
 * object can fake `nodeType`.
 */
const containsTarget = (element, target) => {
  try {
    return element.contains(target);
  } catch {
    return false;
  }
};
export const isDisabled = target => typeof target?.matches === "function" && target.matches(":disabled");
const isFocusVisible = target => {
  if (typeof target?.matches !== "function") {
    return true;
  }
  try {
    return target.matches(":focus-visible");
  } catch {
    return true;
  }
};
const fieldOf = (target, element) => target !== null && "value" in target ? target : element;
const composingCodes = /*#__PURE__*/new Set();
// Cache the result after releasing the key so all listeners of the event agree.
const composingKeyups = /*#__PURE__*/new WeakSet();
// Safari reports the key that ends a composition with `isComposing` false and `keyCode` 229.
const isComposingKey = event => event.isComposing === true || event.keyCode === 229;
// Observe releases outside the host too, since focus can move while a key is held.
// Window blur clears pending keys whose releases may occur in another window or frame.
let watched = null;
const watch = view => {
  if (view === watched) return;
  watched?.removeEventListener("keyup", noteKey, true);
  watched?.removeEventListener("blur", forgetKeys);
  view?.addEventListener("keyup", noteKey, true);
  view?.addEventListener("blur", forgetKeys);
  watched = view;
};
const forgetKeys = () => {
  composingCodes.clear();
  watch(null);
};
/**
 * Preserves `composing: true` for a commit key released after `compositionend`.
 * Call for both keydown and keyup before reading the event payload.
 */
export const noteKey = event => {
  const e = event;
  if (!e.code) return;
  if (e.type === "keydown" && isComposingKey(e)) {
    const node = event.target;
    watch((node.ownerDocument ?? node).defaultView ?? null);
    composingCodes.add(e.code);
    return;
  }
  // Auto-repeat after compositionend still belongs to the held commit key.
  if (e.type === "keydown" && e.repeat) return;
  if (composingCodes.delete(e.code)) {
    if (e.type === "keyup") composingKeyups.add(event);
    if (composingCodes.size === 0) watch(null);
  }
};
/**
 * Builds the payload a handler gets: plain data, read from the event and the
 * elements involved.
 */
export const payloadOf = (name, event, target, element, pointer) => {
  switch (name) {
    case "click":
    case "dblclick":
    case "contextmenu":
    case "mousedown":
    case "mouseup":
    case "pointerdown":
    case "pointermove":
    case "pointerup":
    case "pointercancel":
    case "pointerenter":
    case "pointerleave":
      {
        const e = event;
        return {
          button: e.button ?? 0,
          x: e.clientX ?? 0,
          y: e.clientY ?? 0,
          ...modifiers(event),
          pointerId: e.pointerId ?? -1,
          pointerType: pressedWith(name, event, pointer)
        };
      }
    case "keydown":
    case "keyup":
      {
        const e = event;
        return {
          key: e.key ?? "",
          code: e.code ?? "",
          ...modifiers(event),
          composing: isComposingKey(e) || composingKeyups.has(event),
          repeat: e.repeat === true,
          editable: isEditable(event.composedPath()[0] ?? target),
          ...selectionOf(target)
        };
      }
    case "input":
    case "change":
      return controlPayload(fieldOf(target, element), event);
    case "compositionend":
      return {
        value: String(fieldOf(target, element).value ?? "")
      };
    case "selectionchange":
      return selectionOf(element);
    case "paste":
      return pastePayload(event);
    case "submit":
      {
        const form = element.localName === "form" ? element : target;
        return fieldsOf(form, event.submitter ?? null);
      }
    case "toggle":
      {
        const e = event;
        // A popover's state is its own; a `details` or `dialog` reads `open`, with states derived where the
        // browser has no `ToggleEvent`.
        const open = element.hasAttribute("popover") ? e.newState === "open" : element.open === true;
        const newState = e.newState === "open" || e.newState === "closed" ? e.newState : open ? "open" : "closed";
        const oldState = e.oldState === "open" || e.oldState === "closed" ? e.oldState : newState === "open" ? "closed" : "open";
        return {
          open,
          newState,
          oldState
        };
      }
    case "close":
      return {
        returnValue: element.returnValue ?? ""
      };
    case "cancel":
      return {
        cancelable: event.cancelable
      };
    case "scroll":
      return {
        top: element.scrollTop,
        left: element.scrollLeft
      };
    case "focus":
      return {
        focusVisible: isFocusVisible(target)
      };
    case "blur":
      // A window listener's `blur` has no element that lost focus.
      return target === element ? {
        disabled: isDisabled(target)
      } : {};
    case "focusin":
      return {
        within: containsTarget(element, event.relatedTarget)
      };
    case "focusout":
      return {
        within: containsTarget(element, event.relatedTarget),
        disabled: isDisabled(target)
      };
    default:
      return {};
  }
};
export const fieldStateOf = target => {
  const {
    selectionEnd,
    selectionStart
  } = selectionOf(target);
  if (selectionStart === null || selectionEnd === null) return undefined;
  const field = target;
  return {
    value: field.value,
    start: selectionStart,
    end: selectionEnd,
    direction: field.selectionDirection ?? "none"
  };
};
export const offsetIn = (current, next, offset) => {
  const max = Math.min(current.length, next.length);
  let prefix = 0;
  while (prefix < max && current.charCodeAt(prefix) === next.charCodeAt(prefix)) prefix++;
  if (offset <= prefix) return offset;
  let suffix = 0;
  while (suffix < max - prefix && current.charCodeAt(current.length - 1 - suffix) === next.charCodeAt(next.length - 1 - suffix)) suffix++;
  const fromEnd = current.length - offset;
  return fromEnd <= suffix ? next.length - fromEnd : Math.min(offset, next.length - suffix);
};
//# sourceMappingURL=payload.js.map