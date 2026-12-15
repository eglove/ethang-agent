import * as Kernel from "../../internal/kernel.js";
import * as transitionRun from "../../internal/transitionRun.js";
import * as documentHead from "./documentHead.js";
import { attributeName, isCustomTag, svgTagSet } from "./elements.js";
import * as modalHolds from "./modals.js";
import { bubblingEvents, ownEvents } from "./ownEvents.js";
import { fieldStateOf, noteKey, offsetIn, payloadOf } from "./payload.js";
import { pointerTypeOf } from "./pointer.js";
import * as submit from "./submit.js";
import * as url from "./url.js";
/** @internal */
export const SVG = "http://www.w3.org/2000/svg";
/** @internal */
export const attributeOf = (element, name) => {
  const html = attributeName(name, false);
  return html === name || element.namespaceURI !== SVG ? html : attributeName(name, true);
};
/** @internal */
export const controlled = /*#__PURE__*/new Set(["value", "checked", "selected", "open", "popoverOpen"]);
const restoring = /*#__PURE__*/new Set(["input", "change", "compositionend", "toggle", "close", "reset"]);
const dropTargetEvents = /*#__PURE__*/new Set(["dragenter", "dragleave", "dragover", "drop"]);
const typesOf = event => Array.from(event.dataTransfer?.types ?? [], type => type.toLowerCase());
const boxOf = (event, element) => {
  const rect = element.getBoundingClientRect();
  return {
    x: (event.clientX ?? 0) - rect.left,
    y: (event.clientY ?? 0) - rect.top,
    width: rect.width,
    height: rect.height
  };
};
const isDialog = node => node.localName === "dialog";
export const matches = (element, selector) => {
  try {
    return element.matches(selector);
  } catch {
    return false;
  }
};
const inOrder = nodes => nodes.sort((a, b) => (a.compareDocumentPosition(b) & 4) !== 0 ? -1 : 1);
/** @internal */
export const isRadio = node => node.localName === "input" && node.type === "radio";
/** @internal */
export const radioGroup = radio => {
  if (radio.name === "") return [radio];
  const root = radio.getRootNode();
  return Array.from(root.querySelectorAll(`input[type="radio"]`)).filter(other => other.name === radio.name && other.form === radio.form);
};
const canonicalAttrs = attrs => {
  const out = Object.create(null);
  for (const name in attrs) {
    const normalized = attributeName(name, false);
    if (normalized !== undefined) out[normalized] = attrs[name];
  }
  return out;
};
const ignore = () => {};
/** @internal */
export const written = /*#__PURE__*/new WeakMap();
const plain = /*#__PURE__*/new WeakMap();
/** @internal */
export const makeHost = (container, options) => {
  const document = container.ownerDocument;
  const view = document.defaultView;
  // Each host keys its own records, so its listeners skip a nested root's nodes.
  const record = Symbol();
  const listening = new Set();
  const composing = new WeakSet();
  const forms = new WeakSet();
  const edits = new WeakMap();
  let pending;
  let scratch;
  const step = options.step ?? (f => f());
  const remember = (node, state) => {
    if (state === undefined) return;
    let states = edits.get(node);
    if (states === undefined) edits.set(node, states = new Map());
    states.set(state.value, state);
  };
  let lastPointer;
  // Each `details`' `open` as the host last wrote, checked or saw it toggle.
  const opens = new WeakMap();
  let restore;
  let transition;
  const later = typeof view?.requestAnimationFrame === "function" ? f => view.requestAnimationFrame(f) : f => setTimeout(f, 0);
  const focusedState = element => element.getRootNode().activeElement === element ? fieldStateOf(element) : undefined;
  const writeControlled = (element, name, value) => {
    if (name === "value" && (composing.has(element) || value !== "" && element.type === "file")) return;
    if (name === "open") {
      // The browser changed it and its `toggle` is still queued: a write now
      // would coalesce the two away, so the `toggle` restores instead.
      if (opens.get(element) === value) return;
      opens.set(element, value);
    }
    const state = name === "value" ? focusedState(element) : undefined;
    if (state === undefined) {
      element[name] = value;
      return;
    }
    const {
      scrollLeft,
      scrollTop
    } = element;
    element.value = value;
    const shown = element.value;
    const before = edits.get(element)?.get(shown);
    if (before !== undefined) {
      element.setSelectionRange(before.start, before.end, before.direction);
    } else if (state.start !== state.end || state.end !== state.value.length) {
      const start = offsetIn(state.value, shown, state.start);
      element.setSelectionRange(start, state.end === state.start ? start : offsetIn(state.value, shown, state.end), state.direction);
    } else return;
    element.scrollLeft = scrollLeft;
    element.scrollTop = scrollTop;
  };
  const keepingScroll = show => {
    const focused = document.activeElement;
    const left = view?.scrollX ?? 0;
    const top = view?.scrollY ?? 0;
    show();
    if (document.activeElement !== focused) {
      view?.scrollTo?.({
        left,
        top,
        behavior: "instant"
      });
    }
  };
  const modals = new WeakMap();
  const unmodal = dialog => {
    modals.get(dialog)?.();
    modals.delete(dialog);
  };
  const showings = new WeakMap();
  const modalWanted = new Set();
  const shown = new Set();
  let modalPseudo;
  const showingsOf = dialog => {
    let list = showings.get(dialog);
    if (list === undefined) showings.set(dialog, list = []);
    return list;
  };
  const adoptShowing = dialog => {
    if (!dialog.open) return;
    const list = showingsOf(dialog);
    if (list.at(-1)?.closed !== false) {
      list.push({
        byHost: false,
        closed: false
      });
    }
    shown.add(dialog);
  };
  const closeDialog = (dialog, byHost) => {
    if (!dialog.open) return;
    unmodal(dialog);
    adoptShowing(dialog);
    shown.delete(dialog);
    const current = showingsOf(dialog).at(-1);
    current.closed = true;
    current.byHost = byHost;
    dialog.close();
  };
  const closeShownIn = (node, self) => {
    for (const dialog of [...shown].reverse()) {
      if ((self || dialog !== node) && node.contains(dialog)) {
        closeDialog(dialog, true);
      }
    }
  };
  const showDialog = (dialog, want) => {
    adoptShowing(dialog);
    const current = !dialog.open ? false : modals.has(dialog) && (modalPseudo !== true || matches(dialog, ":modal")) ? "modal" : true;
    if (current === want) return;
    if (want === false) return closeDialog(dialog, false);
    if (current !== false) closeDialog(dialog, true);
    if (want === "modal") {
      keepingScroll(() => dialog.showModal());
      // A reopen before the browser's `close` arrived keeps its hold.
      if (!modals.has(dialog)) modals.set(dialog, modalHolds.hold(dialog));
      modalPseudo ??= matches(dialog, ":modal");
    } else dialog.show();
    showingsOf(dialog).push({
      byHost: false,
      closed: false
    });
    shown.add(dialog);
  };
  const popoversToShow = new Set();
  let held = false;
  const heldNodes = new Set();
  const reported = new WeakMap();
  const holdNode = node => {
    heldNodes.add(node);
    if (listening.has("toggle") && !reported.has(node)) {
      reported.set(node, {
        state: undefined
      });
    }
  };
  const releaseNode = node => {
    if (!heldNodes.delete(node)) return;
    const entry = reported.get(node);
    if (entry !== undefined) entry.state = "closed";
  };
  const manualPopovers = new Set();
  const popoverModes = new WeakMap();
  // Without both popover methods, a popover is drawn in place: `popoverOpen`
  // drives a `<dialog>`'s `open` or another element's `hidden`. The view's own
  // value of that attribute is kept here and restored when it stops being one.
  const inPlace = new WeakMap();
  const shownBy = node => isDialog(node) ? "open" : "hidden";
  const placePopover = (element, want) => {
    const name = shownBy(element);
    if (want === undefined) {
      const own = inPlace.get(element);
      if (own === undefined) return;
      inPlace.delete(element);
      if (own === null) element.removeAttribute(name);else element.setAttribute(name, own);
      return;
    }
    if (!inPlace.has(element)) {
      inPlace.set(element, element.getAttribute(name));
      written.get(element)?.delete("open");
    }
    element.removeAttribute("popover");
    element.toggleAttribute(name, want === true === (name === "open"));
  };
  const applyPopover = (element, want, now) => {
    if (want !== true) {
      popoversToShow.delete(element);
      if (matches(element, ":popover-open")) element.hidePopover();
    } else if (!now) popoversToShow.add(element);else if (element.isConnected && element.hasAttribute("popover") && !matches(element, ":popover-open")) keepingScroll(() => element.showPopover());
  };
  const restoreNode = node => {
    const values = written.get(node);
    if (values === undefined) return;
    for (const [name, value] of values) {
      if (name === "open" && isDialog(node)) {
        if (node.isConnected && !(held && value === "modal")) {
          showDialog(node, value);
        }
      } else if (name === "popoverOpen") {
        if (node.getAttribute("popover") === "manual") {
          applyPopover(node, value, true);
        }
      } else if (node[name] !== value) {
        writeControlled(node, name, value);
      }
    }
  };
  const restoreAffected = node => {
    restoreNode(node);
    const element = node;
    if (isRadio(element)) {
      for (const other of radioGroup(element)) restoreNode(other);
    } else if (element.localName === "select") {
      for (const option of node.options) {
        restoreNode(option);
      }
    } else if (element.localName === "form") {
      for (const control of node.elements) {
        restoreAffected(control);
      }
    }
  };
  const restoreSoon = target => {
    if (restore === undefined) {
      const nodes = restore = new Set();
      later(() => {
        restore = undefined;
        for (const node of nodes) {
          const typed = composing.has(node) ? undefined : focusedState(node);
          restoreAffected(node);
          if (composing.has(node)) continue;
          edits.delete(node);
          // The Model can take the edit after this, as when its update is
          // still waiting; writing the text back then puts the caret back.
          if (typed !== undefined && typed.value !== node.value) {
            remember(node, typed);
          }
        }
      });
    }
    restore.add(target);
  };
  const elementOf = node => node[record]?.v;
  /** Applies a sending handler's options to its event. */
  const sent = (node, event, options) => {
    if (options?.preventDefault === true) event?.preventDefault();
    if (options?.capturePointer === true && event?.type === "pointerdown") {
      // Throws for a pointer that isn't active, such as a synthetic event's.
      try {
        ;
        node.setPointerCapture(event.pointerId);
      } catch {}
    }
  };
  const dispatch = (node, name, payload, event) => {
    const rec = node[record];
    const element = rec?.v;
    const handler = element?.handlers[name];
    if (handler === undefined) return false;
    const options = element.eventOptions[name];
    if (options?.preventDefault === "always") event?.preventDefault();
    const inst = rec.inst;
    step(() => {
      if (inst.closed) return false;
      if (handler?.["~fire"] !== undefined) {
        return handler["~fire"](payload(), name, own => sent(node, event, own));
      }
      const message = inst.message(handler, payload);
      if (message === undefined) return false;
      sent(node, event, options);
      Kernel.send(inst, message, name);
      return true;
    });
    return true;
  };
  let active;
  let entered = null;
  let exitCheck;
  let droppedHere = false;
  let overFrame = false;
  let over;
  let overSent;
  /** The latest move of each pointer, by id, while a frame is pending. */
  let moves;
  /** The frame's moves not sent yet, so a reentrant release or cancel finds them. */
  let flushing;
  const sendMove = ([element, event]) => element.isConnected && dispatch(element, "pointermove", () => payloadOf("pointermove", event, null, element, undefined));
  const queueMove = (event, path) => {
    for (const node of path) {
      if (node === container) return;
      if (elementOf(node)?.handlers.pointermove === undefined) continue;
      if (moves === undefined) {
        const queued = moves = new Map();
        later(() => {
          // Teardown took the queue.
          if (moves !== queued) return;
          moves = undefined;
          flushing = queued;
          for (const [id, move] of queued) {
            queued.delete(id);
            sendMove(move);
          }
          flushing = undefined;
        });
      }
      moves.set(event.pointerId, [node, event]);
      return;
    }
  };
  const endMove = (name, event) => {
    const id = event.pointerId;
    const queued = moves?.get(id) ?? flushing?.get(id);
    if (queued === undefined) return;
    moves?.delete(id);
    flushing?.delete(id);
    if (name !== "pointercancel") sendMove(queued);
  };
  const accepts = (node, types) => {
    const element = elementOf(node);
    return element?.handlers.drop !== undefined && element.eventOptions.drop?.accepts?.some(type => types.includes(type.toLowerCase())) === true;
  };
  const dropTargetOf = (event, path) => {
    const types = typesOf(event);
    for (const node of path) {
      if (node === container) return;
      if (accepts(node, types)) return node;
    }
  };
  const activate = next => {
    if (next === active) return;
    const previous = active;
    active = next;
    over = overSent = undefined;
    if (previous !== undefined) dispatch(previous, "dragleave", () => ({}));
    if (next !== undefined) dispatch(next, "dragenter", () => ({}));
  };
  const endTargets = () => {
    clearTimeout(exitCheck);
    entered = null;
    activate(undefined);
  };
  const queueOver = (element, event) => {
    if (elementOf(element)?.handlers.dragover === undefined) return;
    over = [element, boxOf(event, element), typesOf(event)];
    if (overFrame) return;
    overFrame = true;
    later(() => {
      overFrame = false;
      const queued = over;
      over = undefined;
      if (queued === undefined) return;
      const [element, next, types] = queued;
      if (active !== element || !element.isConnected || !accepts(element, types) || overSent !== undefined && overSent.x === next.x && overSent.y === next.y && overSent.width === next.width && overSent.height === next.height) return;
      overSent = next;
      dispatch(element, "dragover", () => next);
    });
  };
  const onDropTarget = (name, event, path) => {
    if (name === "dragleave") {
      if (event.target !== entered) return;
      clearTimeout(exitCheck);
      exitCheck = setTimeout(endTargets, 0);
      return;
    }
    const target = dropTargetOf(event, path);
    if (name === "drop") {
      if (target !== undefined) {
        event.preventDefault();
        droppedHere = true;
        const transfer = event.dataTransfer;
        const data = Object.create(null);
        for (const type of transfer?.types ?? []) {
          if (type !== "Files") data[type] = transfer.getData(type);
        }
        const payload = {
          data,
          files: Array.from(transfer?.files ?? []),
          ...boxOf(event, target)
        };
        dispatch(target, "drop", () => payload);
      }
      return endTargets();
    }
    clearTimeout(exitCheck);
    if (name === "dragenter") entered = event.target;
    if (target !== undefined) {
      event.preventDefault();
      const dropEffect = elementOf(target).eventOptions.drop.dropEffect;
      if (dropEffect !== undefined && event.dataTransfer !== null) {
        event.dataTransfer.dropEffect = dropEffect;
      }
    }
    activate(target);
    if (name === "dragover" && target !== undefined) queueOver(target, event);
  };
  const startDrag = (event, path) => {
    droppedHere = false;
    const transfer = event.dataTransfer;
    if (transfer === null) return;
    for (const node of path) {
      if (node === container) return;
      const source = elementOf(node)?.eventOptions.dragstart;
      if (source?.data !== undefined) {
        for (const type in source.data) {
          transfer.setData(type, source.data[type]);
        }
        if (source.effectAllowed !== undefined) {
          transfer.effectAllowed = source.effectAllowed;
        }
        return;
      }
    }
  };
  const deliver = (event, path, own, payloadFor) => {
    let node;
    const payload = () => payloadFor(node);
    const from = own ? Math.max(path.indexOf(event.target), 0) : 0;
    for (let index = from; index < path.length; index++) {
      node = path[index];
      if (node === container) break;
      if (dispatch(node, event.type, payload, event)) return true;
      if (own) break;
    }
    return false;
  };
  const listener = event => {
    const name = event.type;
    const path = event.composedPath();
    const custom = view !== null && event instanceof view.CustomEvent;
    if (name === "pointermove" && !custom) {
      return queueMove(event, path);
    }
    const detailFor = node => custom && isCustomTag(node.localName ?? "");
    if (detailFor(event.target)) {
      deliver(event, path, !event.bubbles || ownEvents.has(name), () => ({
        detail: event.detail
      }));
      return;
    }
    if (dropTargetEvents.has(name)) {
      return onDropTarget(name, event, path);
    }
    if ((moves !== undefined || flushing !== undefined) && (name === "pointerdown" || name === "pointerup" || name === "pointercancel")) endMove(name, event);
    const target = path[0] ?? event.target;
    if (name === "toggle" && opens.has(target)) {
      opens.set(target, target.open);
    }
    const entry = name === "toggle" ? reported.get(target) : undefined;
    if (entry !== undefined) {
      entry.state ??= event.oldState;
      if (heldNodes.has(target)) return;
      reported.delete(target);
      if (event.newState === entry.state) return;
    }
    const composed = event.isComposing === true;
    if (isDialog(target)) {
      if (name === "cancel") {
        if (written.get(target)?.get("open") === "modal") event.preventDefault();
      } else if (name === "close") {
        const list = showings.get(target);
        const ended = list?.shift();
        if (ended !== undefined && (ended.byHost || list.length > 0)) return;
        if (!target.open) unmodal(target);
      }
    }
    if (name === "pointerdown") lastPointer = pointerTypeOf(event) || undefined;else if (name === "keyup" || name === "keydown" && listening.has("keyup")) noteKey(event);else if (name === "beforeinput") {
      const state = composed || composing.has(target) ? undefined : fieldStateOf(target);
      const edit = pending = state === undefined ? undefined : {
        node: target,
        state,
        event
      };
      if (edit !== undefined) {
        setTimeout(() => pending === edit && (pending = undefined), 0);
      }
    } else if (name === "compositionstart" || name === "compositionend" || name === "input") {
      if (name === "compositionstart") remember(target, fieldStateOf(target));else if (name === "input") {
        const edit = pending;
        pending = undefined;
        if (edit?.node === target && !edit.event.defaultPrevented && edit.event.inputType === event.inputType) remember(target, edit.state);
      }
      if (name === "compositionstart" || composed) composing.add(target);else composing.delete(target);
    }
    if (name === "dragstart") startDrag(event, path);
    const handled = deliver(event, path, ownEvents.has(name) || !event.bubbles && (custom || !bubblingEvents.has(name)), node => detailFor(node) ? {
      detail: event.detail
    } : name === "dragend" ? {
      dropped: droppedHere || (event.dataTransfer?.dropEffect ?? "none") !== "none"
    } : payloadOf(name, event, target, node, lastPointer));
    if (name === "submit" && event.target !== null && forms.has(event.target) && (handled || submit.methodOf(event.target, event.submitter ?? null) === "dialog")) event.preventDefault();
    if (name === "dragend") endTargets();
    if (restoring.has(name) && target !== undefined && target !== null) {
      restoreSoon(target);
    }
  };
  const listen = name => {
    if (listening.has(name)) return;
    listening.add(name);
    container.addEventListener(name, listener, true);
    if (name === "click") listen("pointerdown");else if (name === "pointermove") {
      listen("pointerdown");
      listen("pointerup");
      listen("pointercancel");
    } else if (name === "keyup") listen("keydown");else if (name === "dragend") listen("dragstart");else if (name === "drop") {
      for (const targetEvent of dropTargetEvents) listen(targetEvent);
      listen("dragend");
    }
  };
  const form = node => {
    forms.add(node);
    listen("submit");
  };
  const sync = options.head ? documentHead.make(document, options.warn) : undefined;
  const start = (update, types) => {
    if (typeof document.startViewTransition !== "function" || view?.matchMedia?.("(prefers-reduced-motion: reduce)").matches === true) return update();
    let ran = false;
    const run = () => {
      ran = true;
      update();
    };
    try {
      transition = document.startViewTransition(types.length > 0 && "types" in (view?.ViewTransition?.prototype ?? {}) ? {
        update: run,
        types: [...types]
      } : run);
    } catch (error) {
      if (ran) throw error;
      return update();
    }
    transition.ready.catch(ignore);
    transition.finished.catch(ignore);
  };
  return {
    createElement(tag) {
      if (svgTagSet.has(tag)) return document.createElementNS(SVG, tag);
      const element = document.createElement(tag);
      if (tag.length === 4 && tag.toLowerCase() === "form") form(element);
      return element;
    },
    form,
    createText: text => document.createTextNode(text),
    setText(node, text) {
      ;
      node.data = text;
    },
    normalizeAttrs(node, attrs) {
      for (const name in attrs) {
        if (attributeName(name, false) !== name) {
          return node.namespaceURI === SVG ? attrs : canonicalAttrs(attrs);
        }
      }
      return attrs;
    },
    setAttr(node, name, value, previous) {
      const element = node;
      const normalized = attributeOf(element, name);
      if (normalized === undefined) return;
      if (inPlace.has(node) && (normalized === "popover" || normalized === shownBy(node))) {
        if (normalized !== "popover") inPlace.set(node, value ?? null);
        return;
      }
      if (value !== undefined && url.blockedAttribute(element.localName, normalized, value)) {
        value = undefined;
      }
      if (normalized !== "style" || element.style === undefined || element.getAttribute("style") === (previous ?? null)) {
        if (value === undefined) element.removeAttribute(normalized);else element.setAttribute(normalized, value);
        return;
      }
      const style = element.style;
      const before = scratch ??= document.createElement("div").style;
      before.cssText = previous ?? "";
      const kept = [];
      for (let index = 0; index < style.length; index++) {
        const property = style[index];
        const own = style.getPropertyValue(property);
        const priority = style.getPropertyPriority(property);
        if (own !== before.getPropertyValue(property) || priority !== before.getPropertyPriority(property)) {
          kept.push(property, own, priority);
        }
      }
      if (value === undefined) element.removeAttribute("style");else element.setAttribute("style", value);
      for (let index = 0; index < kept.length; index += 3) {
        style.setProperty(kept[index], kept[index + 1], kept[index + 2]);
      }
    },
    setProp(node, name, value) {
      const element = node;
      if (name === "popoverOpen" && (inPlace.has(node) || !element.showPopover || !element.hidePopover)) return placePopover(element, value);
      if (name === "open" && inPlace.has(node) && isDialog(node)) return;
      const control = controlled.has(name);
      if (control && name !== "popoverOpen" && isCustomTag(element.localName)) {
        let values = plain.get(node);
        if (values === undefined) plain.set(node, values = new Map());
        if (values.has(name) && values.get(name) === value) return;
        values.set(name, value);
      } else if (control) {
        let values = written.get(node);
        const dialog = name === "open" && isDialog(node);
        const popover = name === "popoverOpen";
        if (value === undefined && !dialog && !popover) {
          values?.delete(name);
          // Skips the guard and stays untracked, so retaking `open` writes it.
          if (name === "open") {
            opens.delete(node);
            element.open = false;
            return;
          }
          value = name === "value" ? "" : false;
        } else {
          if (values === undefined) {
            written.set(node, values = new Map());
          }
          for (const event of restoring) listen(event);
          listen("compositionstart");
          listen("beforeinput");
          if (popover) {
            value = value === true;
            const mode = element.getAttribute("popover");
            const same = values.get(name) === value && popoverModes.get(node) === mode;
            values.set(name, value);
            popoverModes.set(node, mode);
            manualPopovers[mode === "manual" ? "add" : "delete"](element);
            if (mode !== "auto" || !same) {
              releaseNode(node);
              applyPopover(element, value);
            }
            return;
          }
          if (dialog) {
            value = value === "modal" ? value : value === true;
            if (values.get(name) !== value) releaseNode(node);
            values.set(name, value);
            if (value === "modal") {
              modalWanted.add(node);
              listen("cancel");
            } else {
              modalWanted.delete(node);
              showDialog(node, value);
            }
            return;
          }
          values.set(name, value);
        }
        if (element[name] !== value) writeControlled(element, name, value);else if (name === "open") opens.set(node, value);
        if (name === "value" && !composing.has(node)) edits.delete(node);
        return;
      }
      // Writing `""` would still navigate, so the reflected attribute goes.
      if (url.blockedProperty(element.localName, name, value)) {
        element.removeAttribute(name.toLowerCase());
        return;
      }
      element[name] = value === undefined ? typeof element[name] === "string" ? "" : typeof element[name] === "boolean" ? false : null : value;
    },
    setEvents(node, rec, first) {
      if (first) node[record] = rec;
      const {
        eventOptions,
        handlers
      } = rec.v;
      for (const name in handlers) listen(name);
      // `dragend` brings `dragstart` with it.
      if (eventOptions.dragstart !== undefined) listen("dragend");
    },
    insert(parent, node, before) {
      if (node.parentNode !== parent) parent.insertBefore(node, before);
      // A form control named `moveBefore` shadows the method.
      else if (typeof parent.moveBefore === "function") {
        parent.moveBefore(node, before);
      } else {
        const focused = node.getRootNode().activeElement;
        parent.insertBefore(node, before);
        // Do not override focus set by a blur handler.
        if (document.activeElement === document.body && node.contains(focused)) {
          focused.focus({
            preventScroll: true
          });
        }
      }
    },
    remove(parent, node) {
      if (shown.size > 0) closeShownIn(node, true);
      parent.removeChild(node);
    },
    clear(parent) {
      if (shown.size > 0) closeShownIn(parent, false);
      parent.textContent = "";
    },
    parentOf: node => node.parentNode,
    nextOf: node => node.nextSibling,
    createContainer: () => document.createDocumentFragment(),
    controlled,
    runsMounts: true,
    commit() {
      for (const dialog of shown) {
        if (dialog.open && dialog.isConnected) continue;
        unmodal(dialog);
        shown.delete(dialog);
      }
      if (modalWanted.size > 0) {
        for (const dialog of inOrder([...modalWanted])) {
          if (!dialog.isConnected) modalWanted.delete(dialog);else if (!held) showDialog(dialog, "modal");
        }
      }
      for (const element of manualPopovers) {
        if (!element.isConnected) manualPopovers.delete(element);else if (written.get(element)?.get("popoverOpen") === true) {
          popoversToShow.add(element);
        } else applyPopover(element, false);
      }
      if (popoversToShow.size > 0) {
        const popovers = inOrder([...popoversToShow]);
        popoversToShow.clear();
        for (const element of popovers) {
          if (held && !manualPopovers.has(element)) popoversToShow.add(element);else applyPopover(element, true, true);
        }
      }
    },
    pause(on) {
      held = on;
      if (!on) {
        this.commit();
        heldNodes.clear();
        return;
      }
      const popovers = Array.from(container.querySelectorAll("[popover]")).filter(element => !manualPopovers.has(element) && written.get(element)?.get("popoverOpen") === true && matches(element, ":popover-open"));
      for (const dialog of [...shown].reverse()) {
        if (!modals.has(dialog)) continue;
        closeDialog(dialog, true);
        holdNode(dialog);
      }
      for (const element of popovers.reverse()) {
        if (matches(element, ":popover-open")) element.hidePopover();
        popoversToShow.add(element);
        holdNode(element);
      }
    },
    head: sync === undefined ? undefined : head => sync.sync(head),
    transitions: transitionRun.make(start),
    dispose() {
      transition?.skipTransition();
      transition = undefined;
      sync?.release();
      for (const node of container.querySelectorAll("*")) {
        delete node[record];
      }
      for (const name of listening) {
        container.removeEventListener(name, listener, true);
      }
      listening.clear();
      moves = undefined;
      flushing?.clear();
      endTargets();
      restore?.clear();
      // Keep `shown` so node removal still closes dialogs. After disposal,
      // release each remaining hold on close, ignoring stale close events
      // from an earlier showing of the same dialog.
      for (const dialog of shown) {
        if (!modals.has(dialog)) continue;
        if (!dialog.open) {
          unmodal(dialog);
          continue;
        }
        const closed = () => {
          if (dialog.open) return;
          dialog.removeEventListener("close", closed);
          unmodal(dialog);
        };
        dialog.addEventListener("close", closed);
      }
    }
  };
};
//# sourceMappingURL=dom.js.map