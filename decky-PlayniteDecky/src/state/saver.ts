// Shared by all savers: some settings belong to every PC, and an edit from before a switch must not land after a newer one.
let queue: Promise<unknown> = Promise.resolve();

/** Done once everything chosen so far has been stored. */
export const saved = () => queue;

/**
 * Saves a value that can be changed again before the last change has been stored. Saves are sent in order, and a failed one
 * only takes the value back if nothing newer was chosen meanwhile. `save` also gets what was stored before.
 */
export function createSaver<T>(initial: T, save: (value: T, stored: T) => Promise<unknown>, show: (value: T) => void) {
  let latest = initial;
  let stored = initial;
  return (change: (current: T) => T): Promise<void> => {
    const next = change(latest);
    latest = next;
    show(next);
    const done = queue.then(() => save(next, stored)).then(
      () => { stored = next; },
      error => {
        if (latest === next) {
          latest = stored;
          show(stored);
        }
        throw error;
      },
    );
    queue = done.catch(() => {});
    return done;
  };
}
