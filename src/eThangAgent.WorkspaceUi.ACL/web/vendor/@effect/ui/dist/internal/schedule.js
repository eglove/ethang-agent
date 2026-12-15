const sameGroup = (entry, name, key) => entry.name === name && entry.key === key;
/** Whether a run holds its group: its fiber hasn't exited. */
const holds = entry => entry.status === "running" || entry.status === "stopping";
/**
 * Decides how an issued Command relates to the in-flight runs of its instance.
 *
 * Concurrency is grouped by Command name plus the group key of its `group`
 * fields. `concurrent` always starts. `switch` interrupts the group's
 * running, queued and awaiting runs, and waits until every fiber it cut has
 * exited. `queue` waits while the group has a running or stopping run: an
 * awaiting one doesn't hold it. An `Interrupt` starts nothing and interrupts
 * every run with its name, or only those with its group key when it has one.
 * A stopping run is never interrupted again.
 *
 * A run that waits is queued. The caller stops the interrupted runs and
 * starts the queued run with `next` once nothing holds the group, at once
 * when no run it cut had a fiber.
 *
 * @internal
 */
export const schedule = (inFlight, command) => {
  const live = inFlight.filter(entry => entry.status !== "stopping");
  if (command._tag === "Interrupt") {
    return {
      action: "none",
      interrupt: live.filter(entry => entry.name === command.name && (command.groupKey === undefined || entry.key === command.groupKey))
    };
  }
  const group = inFlight.filter(entry => sameGroup(entry, command.name, command.groupKey));
  switch (command.mode) {
    case "concurrent":
      return {
        action: "start",
        interrupt: []
      };
    case "switch":
      return {
        action: group.some(holds) ? "queue" : "start",
        interrupt: group.filter(entry => entry.status !== "stopping")
      };
    case "queue":
      return {
        action: group.some(holds) ? "queue" : "start",
        interrupt: []
      };
  }
};
/**
 * The run that starts now in `run`'s group: the oldest queued one, once
 * `inFlight` has no running or stopping run in the group. An awaiting run
 * doesn't hold the queue.
 *
 * @internal
 */
export const next = (inFlight, run) => {
  const group = inFlight.filter(entry => sameGroup(entry, run.name, run.key));
  if (group.some(holds)) return undefined;
  return group.find(entry => entry.status === "queued");
};
/**
 * Returns the next awaiting run whose result is ready to deliver. Under
 * `queue`, selects the group's oldest awaiting run to preserve issue order;
 * otherwise selects `entry`. Returns nothing until the selected run's own
 * wait has ended (`ready`).
 *
 * @internal
 */
export const deliverable = (inFlight, entry, ready) => {
  const next = entry.mode === "queue" ? inFlight.find(other => sameGroup(other, entry.name, entry.key) && other.status === "awaiting") : inFlight.find(other => other.value === entry.value && other.status === "awaiting");
  return next !== undefined && ready(next.value) ? next : undefined;
};
//# sourceMappingURL=schedule.js.map