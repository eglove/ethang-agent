import { follow } from "./fork.js";
import * as Kernel from "./kernel.js";
const queues = /*#__PURE__*/new WeakMap();
/** @internal */
export const routed = /*#__PURE__*/new WeakSet();
/** @internal */
export const defer = (tree, f) => {
  let due = queues.get(tree);
  if (due === undefined) {
    const queue = due = [];
    queues.set(tree, queue);
    const work = tree.work;
    tree.work = idle => {
      if (queue.length === 0) return work?.(idle) === true;
      queue.shift()();
      return true;
    };
  }
  const run = follow(tree);
  due.push(() => run(f));
  Kernel.wake(tree);
};
//# sourceMappingURL=due.js.map