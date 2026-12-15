import * as Context from "effect/Context";
import * as queryCore from "../../internal/queryCore.js";
import * as Html from "../Html.js";
import * as files from "./files.js";
import * as frames from "./frames.js";
import * as globalEvents from "./globalEvents.js";
import * as images from "./images.js";
import * as mediaQueries from "./mediaQueries.js";
import * as modals from "./modals.js";
import { noteKey, payloadOf } from "./payload.js";
const signals = /*#__PURE__*/new WeakMap();
const signalsOf = document => {
  let pair = signals.get(document);
  if (pair === undefined) {
    const view = document.defaultView;
    pair = [queryCore.makeSourceSignal(document, ["visibilitychange"], () => document.visibilityState !== "hidden"), queryCore.makeSourceSignal(view, ["online", "offline"], event => event === undefined ? view?.navigator?.onLine !== false : event.type === "online")];
    signals.set(document, pair);
  }
  return pair;
};
const isInput = (event, view) => event.isTrusted && (event instanceof view.MouseEvent || event instanceof view.KeyboardEvent || typeof view.TouchEvent === "function" && event instanceof view.TouchEvent);
const globalEventsOf = (document, held) => ({
  listen: (target, name, {
    capture,
    custom
  }, listener) => {
    const on = target === "document" ? document : document.defaultView;
    if (on === null) return () => {};
    const view = document.defaultView;
    const f = event => view !== null && held() && isInput(event, view) ? undefined : listener({
      ...(custom === true ? {
        detail: event.detail ?? null
      } : payloadOf(name, event, event.target, document.documentElement, undefined)),
      defaultPrevented: event.defaultPrevented,
      timeStamp: event.timeStamp,
      modal: modals.open(document)
    }, () => event.preventDefault());
    // Each subscription needs its own listener; browsers deduplicate shared callbacks.
    const note = !custom && name === "keyup" ? event => noteKey(event) : undefined;
    if (note !== undefined) {
      on.addEventListener("keydown", note, true);
      on.addEventListener("keyup", note, true);
    }
    on.addEventListener(name, f, {
      capture
    });
    return () => {
      on.removeEventListener(name, f, {
        capture
      });
      if (note !== undefined) {
        on.removeEventListener("keydown", note, true);
        on.removeEventListener("keyup", note, true);
      }
    };
  }
});
const framesOf = document => {
  const view = document.defaultView;
  return {
    now: () => view?.performance.now() ?? 0,
    listen: listener => {
      if (view === null || typeof view.requestAnimationFrame !== "function") {
        return () => {};
      }
      const frame = time => {
        id = view.requestAnimationFrame(frame);
        listener(time);
      };
      let id = view.requestAnimationFrame(frame);
      return () => view.cancelAnimationFrame(id);
    }
  };
};
const mediaQueriesOf = document => {
  const view = document.defaultView;
  if (view === null || typeof view.matchMedia !== "function") {
    return mediaQueries.silent;
  }
  return {
    matches: query => view.matchMedia(query).matches,
    listen: (query, listener) => {
      const list = view.matchMedia(query);
      const onChange = event => listener(event.matches);
      list.addEventListener("change", onChange);
      return () => list.removeEventListener("change", onChange);
    }
  };
};
/** @internal */
export const make = (document, htmlHost, held) => {
  const [visibility, connectivity] = signalsOf(document);
  return Context.make(Html.Host, htmlHost).pipe(Context.add(queryCore.Visibility, visibility), Context.add(queryCore.Connectivity, connectivity), Context.add(globalEvents.GlobalEvents, globalEventsOf(document, held)), Context.add(frames.AnimationFrames, framesOf(document)), Context.add(mediaQueries.MediaQueries, mediaQueriesOf(document)), Context.add(images.Images, {
    load: source => images.loader(document, source)
  }), Context.add(files.Files, {
    pick: options => files.browser.pick(document, htmlHost, options),
    download: file => files.browser.download(document, file)
  }));
};
//# sourceMappingURL=documentServices.js.map