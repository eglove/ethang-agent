import { marker } from "./headAttributes.js";
let full;
/** @internal */
export const load = make => {
  full = make;
};
const titleOnly = (document, warn) => {
  const first = document.querySelector("title");
  const original = first !== null && first.hasAttribute(marker) ? "" : document.title;
  let synced = false;
  let owned = false;
  const sync = head => {
    const title = head.title;
    if (!synced) {
      synced = true;
      const at = document.querySelector("title");
      if (title !== undefined && at !== null && !at.hasAttribute(marker) && document.querySelector(`title[${marker}]`) !== null) {
        warn("Head: an unmarked <title> comes before the marked one, so the browser shows the shell's");
      }
    }
    if (title !== undefined) {
      owned = true;
      if (document.title !== title) document.title = title;
    } else if (owned) {
      owned = false;
      if (document.title !== original) document.title = original;
    }
  };
  return {
    sync: sync,
    restore: () => {
      if (synced) sync({
        title: undefined
      });
    }
  };
};
const shared = /*#__PURE__*/new WeakMap();
/**
 * Makes the `head` member of the browser host, and `release` for its `dispose`.
 *
 * **Details**
 *
 * Hosts on one document share one sync, made with the first host's `warn`,
 * so the shell's values are captured once, before any host writes. When
 * the last host on the document is released, the shell's values go back if
 * any host wrote, and the next host captures the shell again. A server's
 * head that no host synced stays as it is.
 *
 * @internal
 */
export const make = (document, warn) => {
  let entry = shared.get(document);
  if (entry === undefined) {
    entry = {
      ...(full ?? titleOnly)(document, warn),
      hosts: 0
    };
    shared.set(document, entry);
  }
  const current = entry;
  current.hosts++;
  let released = false;
  return {
    sync: current.sync,
    release: () => {
      if (released) return;
      released = true;
      if (--current.hosts > 0) return;
      shared.delete(document);
      current.restore();
    }
  };
};
//# sourceMappingURL=documentHead.js.map