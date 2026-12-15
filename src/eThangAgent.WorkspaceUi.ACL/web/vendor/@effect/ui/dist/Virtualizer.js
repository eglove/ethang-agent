/**
 * The arithmetic behind a virtual list: which items to render as the list
 * scrolls, how much room to leave for the others, and where a scroll request
 * puts the viewport.
 *
 * A virtual list component keeps a {@link Model}, sends it the
 * {@link Message}s its host reports, such as the scroll offset and the
 * measured size of each rendered item, and draws what {@link plan} returns:
 * the ranges of items to render and the space to leave before, between and
 * after them. Nothing here reads a host. `VirtualList` in `@effect/ui-kit`
 * draws a plan with the DOM, and `VirtualList` in `@effect/ui-native/kit`
 * with native views, so apps use one of those rather than this module.
 *
 * Offsets and sizes are along the scroll axis, in the host's units, and are
 * measured from the start of the first item. `height` is the viewport's size
 * along that axis and `width` its size across it, whichever way the list
 * scrolls.
 *
 * @stability experimental
 * @since 0.1.0
 */
import * as Schema from "effect/Schema";
import * as UiSchema from "./UiSchema.js";
import * as UiStruct from "./UiStruct.js";
const defaultOverscan = 3;
/**
 * How close to an edge counts as at it when `followEnd` doesn't say.
 *
 * @stability experimental
 * @category constants
 * @since 0.1.0
 */
export const edgeThreshold = 1;
/**
 * Where a scroll request goes: an item by index or by key, a distance from the
 * start of the list, or the end of the list.
 *
 * @stability experimental
 * @category models
 * @since 0.1.0
 */
export const ScrollTarget = /*#__PURE__*/UiSchema.TaggedEnum({
  Index: {
    index: Schema.Number
  },
  Key: {
    key: Schema.String
  },
  Offset: {
    offset: Schema.Number
  },
  End: {}
});
/**
 * The alignment of a requested item within the viewport.
 * `"nearest"` leaves an item that is in full view where it is, and otherwise
 * brings in its nearest edge.
 *
 * @stability experimental
 * @category models
 * @since 0.1.0
 */
export const Align = /*#__PURE__*/Schema.Literals(["start", "center", "end", "nearest"]);
/**
 * A scroll request. A list scrolls once for each request that differs from
 * the last one it received, so change `id` to go to the same target again.
 *
 * @stability experimental
 * @category models
 * @since 0.1.0
 */
export const ScrollTo = /*#__PURE__*/Schema.Struct({
  target: ScrollTarget,
  /** Where an item ends up. `"start"` when omitted, and unused for an offset or the end. */
  align: /*#__PURE__*/Schema.optional(Align),
  /** Tells apart two requests for the same target. */
  id: /*#__PURE__*/Schema.optional(/*#__PURE__*/Schema.Union([Schema.String, Schema.Number])),
  /**
   * On the web, `"smooth"` glides to the end and follows content growth until
   * another scroll or request interrupts it. Initial placement, dataset changes
   * and reduced motion still jump. New requests jump unless `behavior` is `"smooth"`.
   * Item and offset requests and native lists ignore this option.
   */
  behavior: /*#__PURE__*/Schema.optional(/*#__PURE__*/Schema.Literals(["instant", "smooth"]))
});
/**
 * The props every virtual list takes. A kit adds the props of its host.
 *
 * @stability experimental
 * @category models
 * @since 0.1.0
 */
export const Props = /*#__PURE__*/Schema.Struct({
  /** How many items the list has. Ignored when `keys` is passed, which has one key per item. 0 when omitted. */
  count: /*#__PURE__*/Schema.optional(Schema.Number),
  /** The size of an item along the scroll axis until it's measured, or always with `measure: false`. */
  itemSize: Schema.Number,
  /** The size of each item by index, in place of `itemSize`. */
  sizes: /*#__PURE__*/Schema.optional(/*#__PURE__*/Schema.Array(Schema.Number)),
  /** Whether to measure the rendered items. `true` when omitted. */
  measure: /*#__PURE__*/Schema.optional(Schema.Boolean),
  /**
   * A stable key for each item by index, which also sets how many items the
   * list has. Sizes are kept by key, a scroll request can name an item by
   * key, and items added or removed before the visible ones leave them in
   * place.
   */
  keys: /*#__PURE__*/Schema.optional(/*#__PURE__*/Schema.Array(Schema.String)),
  /**
   * How many rows to render on each side of the visible ones. After a
   * scroll, the list also renders as far ahead as that scroll moved, up to
   * the viewport's size.
   */
  overscan: /*#__PURE__*/Schema.optional(Schema.Number),
  /** How many items to render before the viewport is known. One row and the overscan when omitted. */
  initialCount: /*#__PURE__*/Schema.optional(Schema.Number),
  /** A name for the items, such as the search they answer. The list drops what it measured when it changes. */
  dataset: /*#__PURE__*/Schema.optional(Schema.String),
  /**
   * Scrolls to a target once it's rendered, and again for each request that
   * differs from the last. A request waits for its target until a newer one
   * replaces it or the user scrolls.
   */
  scrollTo: /*#__PURE__*/Schema.optional(ScrollTo),
  /**
   * Keeps the end of the list in view as it grows or resizes while the user
   * is within `threshold` of it, 1 when omitted. On the web,
   * `behavior: "smooth"` glides there rather than jumping, and the list
   * counts as at the end meanwhile. Native lists always jump.
   */
  followEnd: /*#__PURE__*/Schema.optional(/*#__PURE__*/Schema.Union([Schema.Boolean, /*#__PURE__*/Schema.Struct({
    threshold: /*#__PURE__*/Schema.optional(Schema.Number),
    behavior: /*#__PURE__*/Schema.optional(/*#__PURE__*/Schema.Literals(["instant", "smooth"]))
  })])),
  /**
   * Space held before the first item for items still to load before it, such
   * as older messages, so scrolling back doesn't stop at the start while they
   * load. 0 when omitted.
   */
  reserveStart: /*#__PURE__*/Schema.optional(Schema.Number),
  /**
   * Indices of items to keep mounted, such as section headers. The last one
   * at or before the viewport's start stays rendered at its own offset.
   * This does not pin the item to the viewport.
   */
  sticky: /*#__PURE__*/Schema.optional(/*#__PURE__*/Schema.Array(Schema.Number)),
  /**
   * How the items are placed. `"flow"` leaves them in the list's own layout,
   * in rows of one or more lanes with a gap between rows. `"absolute"` places
   * each at its offset in a single lane, with no gap. `"flow"` when omitted.
   */
  layout: /*#__PURE__*/Schema.optional(/*#__PURE__*/Schema.Literals(["flow", "absolute"])),
  /**
   * Whether the list scrolls along the inline axis, such as a row of cards,
   * rather than the block axis. Sizes are then widths, and lanes are rows.
   * `false` when omitted.
   */
  horizontal: /*#__PURE__*/Schema.optional(Schema.Boolean),
  /**
   * Emits `Scrolled` each time the scroll offset, the viewport's size or the
   * list's length changes, and not only when the visible items, an edge or
   * `scrolling` does. `false` when omitted.
   */
  trackScroll: /*#__PURE__*/Schema.optional(Schema.Boolean)
});
const Visible = /*#__PURE__*/Schema.Struct({
  first: Schema.Number,
  last: Schema.Number,
  atStart: Schema.Boolean,
  atEnd: Schema.Boolean
});
const Tracked = /*#__PURE__*/Schema.Struct({
  offset: Schema.Number,
  height: Schema.Number,
  length: Schema.Number
});
const Scrolled = /*#__PURE__*/Schema.Struct({
  ...Visible.fields,
  ...Tracked.fields,
  scrolling: Schema.Boolean
});
/**
 * The events of a virtual list.
 *
 * **Details**
 *
 * `Scrolled` reports `first` and `last`, the first and last visible items,
 * `atStart` and `atEnd`, whether the list is scrolled to its start and to
 * its end, and `scrolling`, whether it's scrolling. It also reports
 * `offset`, how far the viewport's start is past the start of the first
 * item, in the units of an `Offset` scroll target, `height`, the viewport's
 * size, and `length`, the list's size from the start of its first item.
 *
 * It's emitted when `first`, `last`, `atStart`, `atEnd` or `scrolling`
 * changes, and with `trackScroll` also when `offset`, `height` or `length`
 * does.
 *
 * @stability experimental
 * @category models
 * @since 0.1.0
 */
export const Events = /*#__PURE__*/UiSchema.TaggedEnum({
  Scrolled: Scrolled.fields
});
/**
 * An item by index, and by key when the list has `keys`.
 *
 * @stability experimental
 * @category models
 * @since 0.1.0
 */
export const ItemRef = /*#__PURE__*/Schema.Struct({
  index: Schema.Number,
  key: /*#__PURE__*/Schema.NullOr(Schema.String)
});
/**
 * A scroll position as the item at the viewport's start and how far into it
 * the viewport starts, so it holds when the items before it change size.
 *
 * @stability experimental
 * @category models
 * @since 0.1.0
 */
export const Position = /*#__PURE__*/Schema.Struct({
  ...ItemRef.fields,
  offset: Schema.Number
});
/**
 * The state of a virtual list: its scroll position and viewport, the sizes
 * measured so far, the focused item and the latest scroll request.
 *
 * @stability experimental
 * @category models
 * @since 0.1.0
 */
export const Model = /*#__PURE__*/Schema.Struct({
  position: /*#__PURE__*/Schema.NullOr(Position),
  height: Schema.Number,
  atStart: Schema.Boolean,
  atEnd: Schema.Boolean,
  overflowing: Schema.Boolean,
  lanes: Schema.Number,
  gap: Schema.Number,
  width: Schema.Number,
  sizes: /*#__PURE__*/Schema.Record(Schema.String, Schema.Number),
  dataset: /*#__PURE__*/Schema.NullOr(Schema.String),
  epoch: Schema.Number,
  focused: /*#__PURE__*/Schema.NullOr(ItemRef),
  scroll: /*#__PURE__*/Schema.NullOr(/*#__PURE__*/Schema.Struct({
    scrollTo: ScrollTo,
    done: Schema.Boolean
  })),
  offset: Schema.Number,
  length: Schema.Number,
  scrolling: Schema.Boolean,
  announced: /*#__PURE__*/Schema.NullOr(Scrolled),
  lead: Schema.Number
});
/**
 * A rendered item as its host measured it: `top` and `size` along the scroll
 * axis from the start of the first item, and `left` across it.
 *
 * @stability experimental
 * @category models
 * @since 0.1.0
 */
export const MeasuredItem = /*#__PURE__*/Schema.Struct({
  ...ItemRef.fields,
  top: Schema.Number,
  left: Schema.Number,
  size: Schema.Number
});
/**
 * What a host reports to a virtual list.
 *
 * **Details**
 *
 * - `MovedViewport`: the viewport's start, size and edges, the item at its
 *   start when the host knows it, and the request the host has just scrolled
 *   to, if any.
 * - `RequestedScroll`: a request taken from `scrollTo`, so it's kept after
 *   the prop is dropped.
 * - `ScrolledByUser`: the user scrolled, which drops a waiting request.
 * - `MeasuredItems`: the sizes of rendered items, for the `epoch` they were
 *   rendered in, and the width they were laid out at. A new width drops the
 *   sizes measured before.
 * - `FocusedItem` and `BlurredItems`: the item that holds the focus, which
 *   stays rendered.
 * - `ScrolledViewport`: the scroll offset, viewport size and length, and
 *   whether a scroll is going on.
 *
 * @stability experimental
 * @category models
 * @since 0.1.0
 */
export const Message = /*#__PURE__*/UiSchema.TaggedEnum({
  MovedViewport: {
    start: Schema.Number,
    height: Schema.Number,
    anchor: /*#__PURE__*/Schema.NullOr(Position),
    atStart: Schema.Boolean,
    atEnd: Schema.Boolean,
    overflowing: Schema.Boolean,
    length: Schema.Number,
    scrolled: /*#__PURE__*/Schema.NullOr(ScrollTo)
  },
  RequestedScroll: {
    scrollTo: ScrollTo
  },
  ScrolledByUser: {},
  MeasuredItems: {
    epoch: Schema.Number,
    width: Schema.Number,
    items: /*#__PURE__*/Schema.Array(MeasuredItem)
  },
  FocusedItem: ItemRef.fields,
  BlurredItems: {},
  ScrolledViewport: {
    ...Tracked.fields,
    scrolling: Schema.Boolean
  }
});
/**
 * A scroll request with its target resolved: the item's index, or the
 * offset. Both are `null` for the end.
 *
 * @stability experimental
 * @category models
 * @since 0.1.0
 */
export const ScrollRequest = /*#__PURE__*/Schema.Struct({
  scrollTo: ScrollTo,
  index: /*#__PURE__*/Schema.NullOr(Schema.Number),
  offset: /*#__PURE__*/Schema.NullOr(Schema.Number)
});
/**
 * The span of offsets a row covers. `start` is `null` for the first row and
 * `end` for the last, since they reach past the list's edges.
 *
 * @stability experimental
 * @category models
 * @since 0.1.0
 */
export const Bounds = /*#__PURE__*/Schema.NullOr(/*#__PURE__*/Schema.Struct({
  start: /*#__PURE__*/Schema.NullOr(Schema.Number),
  end: /*#__PURE__*/Schema.NullOr(Schema.Number)
}));
/**
 * Whether `offset` falls within `bounds`, give or take half a unit.
 *
 * @stability experimental
 * @category predicates
 * @since 0.1.0
 */
export const within = (bounds, offset) => bounds !== null && (bounds.start === null || offset >= bounds.start - 0.5) && (bounds.end === null || offset < bounds.end + 0.5);
/**
 * Whether two scroll requests are the same.
 *
 * @stability experimental
 * @category predicates
 * @since 0.1.0
 */
export const sameScrollTo = /*#__PURE__*/Schema.toEquivalence(ScrollTo);
const sameVisible = /*#__PURE__*/Schema.toEquivalence(Visible);
/**
 * Whether two offsets or sizes are the same, give or take half a unit.
 *
 * @stability experimental
 * @category predicates
 * @since 0.1.0
 */
export const same = (a, b) => Math.abs(a - b) < 0.5;
/**
 * Whether two reports of the scroll offset, viewport size and length are the
 * same.
 *
 * @stability experimental
 * @category predicates
 * @since 0.1.0
 */
export const sameTracked = (a, b) => same(a.offset, b.offset) && same(a.height, b.height) && same(a.length, b.length);
const clamp = (value, min, max) => Math.min(Math.max(value, min), max);
const countOf = props => props.keys === undefined ? Math.max(0, Math.floor(props.count ?? 0)) : props.keys.length;
/**
 * The key of the item at `index`, or `null` when the list has no `keys`.
 *
 * @stability experimental
 * @category getters
 * @since 0.1.0
 */
export const keyOf = (props, index) => props.keys?.[index] ?? null;
/**
 * The key the Model keeps the size of the item at `index` under.
 *
 * @stability experimental
 * @category getters
 * @since 0.1.0
 */
export const sizeKey = (props, index) => keyOf(props, index) ?? String(index);
/**
 * How close to the end counts as at the end while `followEnd` is on, or
 * `null` when it's off.
 *
 * @stability experimental
 * @category getters
 * @since 0.1.0
 */
export const endThreshold = props => props.followEnd === undefined || props.followEnd === false ? null : props.followEnd === true ? edgeThreshold : props.followEnd.threshold ?? edgeThreshold;
const current = (model, props) => {
  const dataset = props.dataset ?? null;
  return dataset === model.dataset ? model : {
    ...model,
    dataset,
    sizes: {},
    focused: null,
    epoch: model.epoch + 1
  };
};
const resolve = (props, ref, fallback) => {
  const count = countOf(props);
  if (ref.key !== null) {
    if (props.keys?.[ref.index] === ref.key) return ref.index;
    const at = props.keys?.indexOf(ref.key) ?? -1;
    if (at >= 0) return at;
    if (!fallback) return null;
  }
  return count === 0 ? null : clamp(Math.floor(ref.index), 0, count - 1);
};
// The offsets only change with the sizes, so they're kept for the sizes
// object they were computed from.
const layouts = /*#__PURE__*/new WeakMap();
const layoutOf = (model, props) => {
  const count = countOf(props);
  const flow = props.layout !== "absolute";
  const lanes = flow ? Math.max(1, model.lanes) : 1;
  const gap = flow ? model.gap : 0;
  const measured = props.measure !== false;
  const cached = layouts.get(model.sizes);
  if (cached !== undefined && cached.layout.count === count && cached.layout.lanes === lanes && cached.layout.gap === gap && cached.props.itemSize === props.itemSize && cached.props.sizes === props.sizes && cached.props.keys === props.keys && cached.props.measure !== false === measured) return cached.layout;
  const rows = Math.ceil(count / lanes);
  const known = measured ? Object.values(model.sizes) : [];
  const estimate = known.length === 0 ? props.itemSize : known.reduce((sum, size) => sum + size, 0) / known.length;
  const offsets = [0];
  for (let row = 0; row < rows; row++) {
    let size = 0;
    for (let index = row * lanes; index < Math.min(count, (row + 1) * lanes); index++) {
      const given = props.sizes?.[index];
      const item = measured ? model.sizes[sizeKey(props, index)] ?? given ?? estimate : given ?? props.itemSize;
      size = Math.max(size, item);
    }
    offsets.push(offsets[row] + size + gap);
  }
  const layout = {
    count,
    lanes,
    gap,
    rows,
    offsets,
    total: rows === 0 ? 0 : offsets[rows] - gap
  };
  layouts.set(model.sizes, {
    layout,
    props
  });
  return layout;
};
const rowAt = (layout, y) => {
  let low = 0;
  let high = Math.max(0, layout.rows - 1);
  while (low < high) {
    const middle = Math.ceil((low + high) / 2);
    if (layout.offsets[middle] <= y) low = middle;else high = middle - 1;
  }
  return low;
};
const rowOf = (layout, index) => Math.floor(index / layout.lanes);
const restingBand = (model, props, layout) => {
  if (model.position === null || layout.rows === 0) return null;
  if (endThreshold(props) !== null && model.atEnd) {
    return {
      start: layout.total - model.height,
      end: layout.total
    };
  }
  const index = resolve(props, model.position, true) ?? 0;
  const start = layout.offsets[rowOf(layout, index)] + model.position.offset;
  return {
    start,
    end: start + model.height
  };
};
const sameRequest = (a, b) => a !== undefined && b !== null && sameScrollTo(a, b);
const latestOf = model => model.scroll?.scrollTo ?? null;
const heldOf = model => model.scroll === null || model.scroll.done ? null : model.scroll.scrollTo;
/**
 * A `scrollTo` prop the Model hasn't recorded yet, to send back as
 * `RequestedScroll`.
 *
 * @stability experimental
 * @category getters
 * @since 0.1.0
 */
export const freshOf = (model, props) => props.scrollTo === undefined || sameRequest(props.scrollTo, latestOf(model)) ? null : props.scrollTo;
/**
 * The request that is waiting to be scrolled to, if any.
 *
 * @stability experimental
 * @category getters
 * @since 0.1.0
 */
export const waitingOf = (model, props) => freshOf(model, props) ?? heldOf(model);
const pendingOf = (scrollTo, props, layout) => {
  if (scrollTo === null || layout.count === 0) return null;
  const target = scrollTo.target;
  switch (target._tag) {
    case "Index":
      return {
        scrollTo,
        index: clamp(Math.floor(target.index), 0, layout.count - 1),
        offset: null
      };
    case "Key":
      {
        const index = resolve(props, {
          index: -1,
          key: target.key
        }, false);
        return index === null ? null : {
          scrollTo,
          index,
          offset: null
        };
      }
    case "Offset":
      return {
        scrollTo,
        index: null,
        offset: Math.max(0, target.offset)
      };
    case "End":
      return {
        scrollTo,
        index: null,
        offset: null
      };
  }
};
/**
 * Where the viewport starts to show the span from `top` to `bottom` as
 * `align` says, given that it starts at `view` and is `height` long.
 *
 * @stability experimental
 * @category utils
 * @since 0.1.0
 */
export const alignedStart = (top, bottom, view, height, align) => align === "start" ? top : align === "end" ? bottom - height : align === "center" ? (top + bottom - height) / 2 : top < view ? top : bottom > view + height ? Math.min(bottom - height, top) : view;
const pendingBand = (model, layout, pending, resting) => {
  const height = model.height;
  let start;
  if (pending.index !== null) {
    const row = rowOf(layout, pending.index);
    const top = layout.offsets[row];
    const bottom = layout.offsets[row + 1] - layout.gap;
    start = alignedStart(top, bottom, resting?.start ?? 0, height, pending.scrollTo.align ?? "start");
  } else {
    start = pending.offset ?? layout.total - height;
  }
  return {
    start,
    end: start + height
  };
};
const visibleRows = (layout, band) => band === null || layout.rows === 0 ? null : [rowAt(layout, band.start), rowAt(layout, Math.max(band.start, band.end - 1))];
const visibleItems = (layout, band) => {
  const rows = visibleRows(layout, band);
  return rows === null ? null : [rows[0] * layout.lanes, Math.min(layout.count, (rows[1] + 1) * layout.lanes) - 1];
};
// The last sticky item at or before the viewport's start.
const stickyOf = (props, layout, band) => {
  let found = null;
  for (const index of props.sticky ?? []) {
    if (index >= 0 && index < layout.count && (found === null || index > found) && layout.offsets[rowOf(layout, index)] <= (band?.start ?? 0)) found = index;
  }
  return found;
};
// Adds a range of rows to keep rendered, merged with any it touches.
const keep = (rows, kept) => {
  let at = 0;
  while (at < rows.length && rows[at][1] < kept[0]) at++;
  while (at < rows.length && rows[at][0] <= kept[1]) {
    const [start, end] = rows.splice(at, 1)[0];
    kept = [Math.min(start, kept[0]), Math.max(end, kept[1])];
  }
  rows.splice(at, 0, kept);
};
const windowOf = (model, props, layout, band, lead) => {
  const overscan = Math.max(0, Math.floor(props.overscan ?? defaultOverscan));
  const visible = visibleRows(layout, band);
  const ahead = band === null ? null : visibleRows(layout, {
    start: band.start + Math.min(0, lead),
    end: band.end + Math.max(0, lead)
  });
  let startRow = 0;
  let endRow = ahead === null ? props.initialCount === undefined ? overscan + 1 : Math.ceil(props.initialCount / layout.lanes) : ahead[1] + overscan + 1;
  if (ahead !== null) startRow = Math.max(0, ahead[0] - overscan);
  endRow = Math.min(layout.rows, endRow);
  startRow = Math.min(startRow, endRow);
  const rows = [[startRow, endRow]];
  // Keep the focused item rendered, with the rows around it, so focus can
  // move to its neighbours.
  const focused = model.focused === null ? null : resolve(props, model.focused, true);
  if (focused !== null) {
    const row = rowOf(layout, focused);
    keep(rows, [Math.max(0, row - 1), Math.min(layout.rows, row + 2)]);
  }
  const sticky = stickyOf(props, layout, band);
  if (sticky !== null) {
    const row = rowOf(layout, sticky);
    keep(rows, [row, row + 1]);
  }
  const last = rows[rows.length - 1][1];
  const ranges = rows.map(([start, end]) => [start * layout.lanes, Math.min(layout.count, end * layout.lanes)]);
  return {
    ranges,
    window: ranges[rows.findIndex(([start, end]) => start <= startRow && endRow <= end)],
    before: layout.offsets[rows[0][0]],
    after: last >= layout.rows ? 0 : layout.offsets[layout.rows] - layout.offsets[last],
    gaps: new Map(rows.slice(1).map(([start], i) => [start * layout.lanes, layout.offsets[start] - layout.offsets[rows[i][1]]])),
    visible
  };
};
const boundsOf = (layout, row) => ({
  start: row === 0 ? null : layout.offsets[row],
  end: row >= layout.rows - 1 ? null : layout.offsets[row + 1]
});
const lanesOf = items => {
  const lefts = items.map(item => item.left).sort((a, b) => a - b);
  return lefts.filter((left, i) => i === 0 || !same(left, lefts[i - 1])).length;
};
const measured = (model, props, {
  epoch,
  items,
  width
}) => {
  if (epoch !== model.epoch || width === 0) return model;
  let {
    gap,
    lanes
  } = model;
  let reset = model.width !== 0 && !same(width, model.width);
  let changed = reset || model.width === 0;
  const count = countOf(props);
  const flow = props.layout !== "absolute";
  const found = lanesOf(items);
  const lanesChanged = flow && items.length > 0 && found !== lanes && (found < items.length || found > lanes);
  if (lanesChanged) {
    lanes = found;
    reset = changed = true;
  }
  const fresh = props.measure === false ? [] : items.filter(item => {
    const known = reset ? undefined : model.sizes[item.key ?? String(item.index)];
    return known === undefined || !same(known, item.size);
  });
  let sizes = reset ? {} : model.sizes;
  if (fresh.length > 0) {
    sizes = {
      ...sizes,
      ...Object.fromEntries(fresh.map(item => [item.key ?? String(item.index), item.size]))
    };
    changed = true;
  }
  if (flow && !lanesChanged) {
    const rows = new Map();
    for (const item of items) {
      const index = Math.floor(item.index / lanes);
      const row = rows.get(index);
      if (row === undefined) {
        rows.set(index, {
          top: item.top,
          bottom: item.top + item.size
        });
      } else {
        row.top = Math.min(row.top, item.top);
        row.bottom = Math.max(row.bottom, item.top + item.size);
      }
    }
    for (const [index, row] of rows) {
      const above = rows.get(index - 1);
      if (above === undefined) continue;
      const measuredGap = Math.max(0, row.top - above.bottom);
      if (!same(measuredGap, gap)) {
        gap = measuredGap;
        changed = true;
      }
      break;
    }
  }
  if (!changed) return model;
  if (props.keys !== undefined && Object.keys(sizes).length > 2 * count + 64) {
    const live = new Set(props.keys);
    sizes = Object.fromEntries(Object.entries(sizes).filter(([key]) => live.has(key)));
  }
  return {
    ...model,
    gap,
    lanes,
    width,
    sizes,
    epoch: reset ? model.epoch + 1 : model.epoch
  };
};
const none = [];
const announce = (next, props, layout = layoutOf(next, props)) => {
  const visible = visibleItems(layout, restingBand(next, props, layout));
  if (visible === null) return {
    model: next,
    events: none
  };
  const announced = {
    first: visible[0],
    last: visible[1],
    atStart: next.atStart,
    atEnd: next.atEnd,
    offset: next.offset,
    height: next.height,
    length: next.length,
    scrolling: next.scrolling
  };
  return next.announced !== null && sameVisible(next.announced, announced) && next.announced.scrolling === announced.scrolling && (props.trackScroll !== true || sameTracked(next.announced, announced)) ? {
    model: next,
    events: none
  } : {
    model: {
      ...next,
      announced
    },
    events: [Events.Scrolled(announced)]
  };
};
/**
 * The Model of a list that hasn't been laid out yet.
 *
 * @stability experimental
 * @category constructors
 * @since 0.1.0
 */
export const init = props => ({
  position: null,
  height: 0,
  atStart: false,
  atEnd: false,
  overflowing: false,
  lanes: 1,
  gap: 0,
  width: 0,
  sizes: {},
  dataset: props.dataset ?? null,
  epoch: 0,
  focused: null,
  scroll: props.scrollTo === undefined ? null : {
    scrollTo: props.scrollTo,
    done: false
  },
  offset: 0,
  length: 0,
  scrolling: false,
  announced: null,
  lead: 0
});
/**
 * A Model restored from history: what was measured and the position, without
 * the focus or a scroll in progress.
 *
 * @stability experimental
 * @category constructors
 * @since 0.1.0
 */
export const restore = model => ({
  ...model,
  focused: null,
  lead: 0,
  scrolling: false
});
/**
 * Applies a message to the Model, keeping any fields a kit adds to it.
 *
 * @stability experimental
 * @category updates
 * @since 0.1.0
 */
export const update = (stored, props, message) => {
  switch (message._tag) {
    case "MovedViewport":
      {
        const {
          anchor,
          atEnd,
          atStart,
          height,
          length,
          overflowing,
          scrolled,
          start
        } = message;
        const model = current(stored, props);
        const layout = layoutOf(model, props);
        const row = rowAt(layout, start);
        const position = anchor ?? {
          index: row * layout.lanes,
          key: keyOf(props, row * layout.lanes),
          offset: start - (layout.offsets[row] ?? 0)
        };
        const before = restingBand(model, props, layout);
        const moved = scrolled === null && before !== null ? start - before.start : 0;
        return announce({
          ...model,
          position,
          height,
          atStart,
          atEnd,
          overflowing,
          offset: start,
          length,
          lead: Math.abs(moved) <= height ? moved : 0,
          scroll: scrolled === null ? model.scroll : {
            scrollTo: scrolled,
            done: true
          }
        }, props, layout);
      }
    case "RequestedScroll":
      return {
        model: sameRequest(message.scrollTo, latestOf(stored)) ? stored : {
          ...stored,
          scroll: {
            scrollTo: message.scrollTo,
            done: false
          }
        },
        events: none
      };
    case "ScrolledByUser":
      return {
        model: stored.scroll === null || stored.scroll.done ? stored : {
          ...stored,
          scroll: UiStruct.evolve(stored.scroll, {
            done: true
          })
        },
        events: none
      };
    case "MeasuredItems":
      {
        const model = current(stored, props);
        const next = measured(model, props, message);
        return next === model ? {
          model: stored,
          events: none
        } : announce(next, props);
      }
    case "FocusedItem":
      return {
        model: {
          ...current(stored, props),
          focused: {
            index: message.index,
            key: message.key
          }
        },
        events: none
      };
    case "BlurredItems":
      return {
        model: {
          ...current(stored, props),
          focused: null
        },
        events: none
      };
    case "ScrolledViewport":
      {
        const {
          height,
          length,
          offset,
          scrolling
        } = message;
        return announce({
          ...current(stored, props),
          offset,
          height,
          length,
          scrolling
        }, props);
      }
  }
};
/**
 * Works out what to render for a Model and the props.
 *
 * @stability experimental
 * @category getters
 * @since 0.1.0
 */
export const plan = (stored, props) => {
  const model = current(stored, props);
  const layout = layoutOf(model, props);
  const resting = restingBand(model, props, layout);
  const fresh = freshOf(model, props);
  const waiting = fresh ?? heldOf(model);
  const request = pendingOf(waiting, props, layout);
  const band = request === null ? resting : pendingBand(model, layout, request, resting);
  const {
    after,
    before,
    gaps,
    ranges,
    visible,
    window
  } = windowOf(model, props, layout, band, request === null ? model.lead : 0);
  return {
    epoch: model.epoch,
    count: layout.count,
    lanes: layout.lanes,
    gap: layout.gap,
    total: layout.total,
    items: ranges.flatMap(([start, end]) => Array.from({
      length: end - start
    }, (_, i) => start + i)),
    window,
    before,
    gaps,
    after,
    first: visible === null ? null : boundsOf(layout, visible[0]),
    last: visible === null ? null : boundsOf(layout, visible[1]),
    fresh,
    request,
    waiting: waiting !== null,
    offsetOf: index => layout.offsets[rowOf(layout, index)]
  };
};
/**
 * Where a request puts the viewport's start, or `null` when its item isn't
 * in the list.
 *
 * @stability experimental
 * @category getters
 * @since 0.1.0
 */
export const targetOf = (stored, props, scrollTo) => {
  const model = current(stored, props);
  const layout = layoutOf(model, props);
  const request = pendingOf(scrollTo, props, layout);
  return request === null ? null : pendingBand(model, layout, request, restingBand(model, props, layout)).start;
};
//# sourceMappingURL=Virtualizer.js.map