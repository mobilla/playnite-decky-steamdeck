import * as DeckyUI from "@decky/ui";

interface SleepManager {
  RegisterForNotifyResumeFromSuspend(callback: () => void): { unregister(): void };
  RegisterForNotifyRequestSuspend(callback: () => void): { unregister(): void };
}

const isSleepManager = (value: unknown): value is SleepManager => {
  const candidate = value as Partial<SleepManager> | null;
  return typeof candidate === "object" && candidate !== null
    && typeof candidate.RegisterForNotifyResumeFromSuspend === "function"
    && typeof candidate.RegisterForNotifyRequestSuspend === "function";
};

/** Calls back when the Deck wakes up. Does nothing on a Steam client where the sleep manager cannot be found. */
export function onResume(callback: () => void): () => void {
  try {
    // Older SteamOS exports it; newer builds only keep it in module scope, which needs findVar.
    const { findModuleExport, findVar } = DeckyUI as unknown as {
      findModuleExport?: (filter: (value: unknown) => boolean) => unknown;
      findVar?: (filter: (value: unknown) => boolean) => unknown;
    };
    let manager = findModuleExport?.(isSleepManager);
    if (!isSleepManager(manager)) manager = findVar?.(isSleepManager);
    if (!isSleepManager(manager)) return () => {};
    const registration = manager.RegisterForNotifyResumeFromSuspend(() => callback());
    return () => registration.unregister();
  } catch (error) {
    console.warn("Could not watch for the Deck waking up", error);
    return () => {};
  }
}
