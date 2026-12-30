import { useSyncExternalStore } from "react";

/** State that lives outside React, because pages unmount whenever Moonlight takes the screen. */
export function createStore<T extends object>(initial: T) {
  let state = initial;
  const listeners = new Set<() => void>();
  const get = () => state;
  const subscribe = (listener: () => void) => {
    listeners.add(listener);
    return () => { listeners.delete(listener); };
  };
  return {
    get,
    set(patch: Partial<T>) {
      state = { ...state, ...patch };
      listeners.forEach(listener => listener());
    },
    use: () => useSyncExternalStore(subscribe, get),
  };
}
