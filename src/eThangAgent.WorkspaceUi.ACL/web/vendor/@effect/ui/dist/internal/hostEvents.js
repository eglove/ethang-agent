/** @internal */
export const make = () => {
  const lookups = [];
  // Weak, so a node the page keeps after the app is gone doesn't keep the app's dispatch alive.
  const bound = new WeakMap();
  let anyBound = false;
  return {
    along(path) {
      // One mount and nothing from `setEvents`, as in an app: its lookup's answer as it is.
      if (lookups.length === 1 && !anyBound) return lookups[0](path);
      const out = new Array(path.length);
      for (const lookup of lookups) {
        const found = lookup(path);
        for (let i = 0; i < path.length; i++) out[i] ??= found[i];
      }
      if (anyBound) {
        for (let i = 0; i < path.length; i++) out[i] ??= bound.get(path[i]);
      }
      return out;
    },
    connect(lookup) {
      lookups.push(lookup);
      return () => {
        const index = lookups.indexOf(lookup);
        if (index >= 0) lookups.splice(index, 1);
      };
    },
    set(node, events) {
      if (events === undefined) bound.delete(node);else {
        anyBound = true;
        bound.set(node, events);
      }
    }
  };
};
//# sourceMappingURL=hostEvents.js.map