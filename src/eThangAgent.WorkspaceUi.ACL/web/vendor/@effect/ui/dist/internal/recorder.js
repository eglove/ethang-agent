import * as Kernel from "./kernel.js";
import { boundOf } from "./queryCore.js";
import { record as sharedRecord } from "./shared.js";
const dispatched = {
  _tag: "Dispatch"
};
/** @internal */
export const make = (log, clock, session, app) => {
  const numbers = new WeakMap();
  const seqs = new WeakMap();
  // Pending render cause: positive seq for model/props, negative for queries,
  // zero for distinct query origins. Model/props take precedence. Seqs start
  // at 1; rendering restores positive seqs and omits zero from the log.
  const causes = new WeakMap();
  const outer = [];
  let born = 0;
  let seq = 0;
  let origin;
  let depth = 0;
  let starting;
  const number = () => {
    const next = ++seq;
    const cause = origin;
    if (starting !== undefined) {
      origin = cause ?? next;
      starting.seq = origin;
      starting = undefined;
    }
    return next;
  };
  const under = (cause, f, start = false) => {
    const was = origin;
    const wasStarting = starting;
    origin = cause;
    starting = start && cause === undefined && log.enabled ? {
      seq: undefined
    } : undefined;
    depth++;
    try {
      return f();
    } finally {
      depth--;
      origin = was;
      starting = wasStarting;
    }
  };
  const step = f => depth > 0 ? f() : under(undefined, f, true);
  const stamp = (cause, next) => ({
    seq: next,
    ...(cause === undefined ? undefined : {
      causedBy: cause
    }),
    at: clock.currentTimeMillisUnsafe(),
    session
  });
  const sourceOf = source => typeof source === "string" ? {
    _tag: "DomEvent",
    name: source
  } : source instanceof Kernel.Instance ? {
    _tag: source.closed ? "Failure" : "Emit",
    path: source.path,
    seq: seqs.get(source) ?? -1
  } : source ?? dispatched;
  const boundaryOf = inst => {
    for (let at = inst; at !== undefined; at = at.parent) {
      if (at.component.layer !== undefined && at.env === inst.env) {
        return numbers.get(at);
      }
    }
    return undefined;
  };
  const record = (inst, draft) => {
    switch (draft._tag) {
      case "Render":
        {
          outer.push(origin, starting);
          const stored = causes.get(inst);
          origin = stored ? Math.abs(stored) : undefined;
          causes.delete(inst);
          starting = undefined;
          depth++;
          return;
        }
      case "Rendered":
        {
          depth--;
          starting = outer.pop();
          origin = outer.pop();
          return;
        }
    }
    if (!log.enabled) return;
    let instance = numbers.get(inst);
    if (instance === undefined) numbers.set(inst, instance = born++);
    const cause = origin;
    const next = number();
    const entry = {
      ...draft,
      ...stamp(cause, next),
      path: inst.path,
      instance,
      component: inst.component
    };
    if (draft._tag === "Update" || draft._tag === "Mounted") {
      const boundary = boundaryOf(inst);
      if (boundary !== undefined) entry.boundary = boundary;
      const bound = boundOf(inst.component);
      if (bound !== undefined) entry.queries = inst.results ?? bound.empty;
    }
    switch (draft._tag) {
      case "Update":
        {
          entry.source = sourceOf(draft.source);
          if (draft.viewTransition === undefined) delete entry.viewTransition;
          entry.lists = draft.lists ?? [];
          entry.sends = draft.sends ?? [];
          if (inst.look !== undefined) {
            entry.shared = sharedRecord(inst.component, inst.look);
          }
          if (inst.component.definition.collects !== undefined) {
            entry.collected = inst.owning.collected;
          }
          if (draft.model !== inst.model && origin !== undefined) {
            causes.set(inst, origin);
          }
          seqs.set(inst, next);
          break;
        }
      // A mounting instance's first render emits no `Render` to consume a cause.
      case "QueryChanged":
        {
          if (origin === undefined || inst.rendered === undefined) break;
          const was = causes.get(inst);
          if (was === undefined) causes.set(inst, -origin);else if (was < 0 && was !== -origin) causes.set(inst, 0);
          break;
        }
      case "PropsChanged":
        {
          if (origin !== undefined && inst.rendered !== undefined) {
            causes.set(inst, origin);
          }
          break;
        }
      case "Mounted":
        {
          seqs.set(inst, next);
          break;
        }
      case "Failed":
        {
          if (draft.issued === undefined) delete entry.issued;
          const update = draft.update;
          if (update === undefined) delete entry.update;else {
            entry.update = {
              message: update.message,
              source: sourceOf(update.source)
            };
          }
          seqs.set(inst, next);
          break;
        }
    }
    log.record(entry);
    return next;
  };
  return {
    record,
    step,
    session: f => {
      if (!log.enabled) return under(undefined, f);
      const next = ++seq;
      log.record({
        _tag: "SessionStarted",
        app,
        ...stamp(undefined, next)
      });
      return under(next, f);
    },
    follow: late => {
      const from = origin;
      const opening = late ? starting : undefined;
      return from === undefined && opening === undefined ? step : f => {
        const cause = from ?? opening.seq;
        return cause === undefined ? step(f) : under(cause, f);
      };
    },
    apart: f => {
      const was = depth;
      const wasOrigin = origin;
      const wasStarting = starting;
      depth = 0;
      origin = starting = undefined;
      try {
        return f();
      } finally {
        depth = was;
        origin = wasOrigin;
        starting = wasStarting;
      }
    },
    tree: draft => {
      if (!log.enabled) return;
      const cause = origin;
      log.record({
        ...draft,
        ...stamp(cause, number())
      });
    },
    numberOf: inst => numbers.get(inst)
  };
};
//# sourceMappingURL=recorder.js.map