import { Router } from "@decky/ui";
import { getShortcut, Launch, quitStream, setShortcut, setStreamSession } from "../backend/api";
import { ROUTE } from "../route";

const NAME = "Playnite Stream";
// Every shortcut is made with this, and given another program afterwards if the user chose one.
const FLATPAK = "/usr/bin/flatpak";

// Steam client internals that have no public type.
interface Overview { appid: number; gameid: string; display_name: string }
const stores = () => window as unknown as {
  appStore: { m_mapApps: Map<number, Overview> };
  collectionStore?: { BIsHidden(appId: number): boolean; SetAppsAsHidden(appIds: number[], hidden: boolean): void };
};
const sleep = (milliseconds: number) => new Promise<void>(resolve => setTimeout(resolve, milliseconds));

async function waitFor<T>(read: () => T | null | undefined | false, timeout = 3000): Promise<T | null> {
  for (let waited = 0; ; waited += 100) {
    const value = read();
    if (value) return value;
    if (waited >= timeout) return null;
    await sleep(100);
  }
}

const overview = (appId: number) => stores().appStore.m_mapApps.get(appId) ?? null;

interface Details { strShortcutExe?: string; strDisplayName?: string; strLaunchOptions?: string }

function readDetails(appId: number, accept: (details: Details) => boolean): Promise<Details | null> {
  return new Promise(resolve => {
    let done = false;
    let registration: { unregister(): void } | undefined;
    const finish = (value: Details | null) => {
      if (done) return;
      done = true;
      clearTimeout(timer);
      registration?.unregister();
      resolve(value);
    };
    const timer = setTimeout(() => finish(null), 2000);
    registration = SteamClient.Apps.RegisterForAppDetails(appId, details => {
      if (details && Object.keys(details).length && accept(details)) finish(details);
    });
    if (done) registration.unregister();
  });
}

/** Details that satisfy `accept`, asked for a few times. Null means Steam never gave such an answer. */
async function appDetails(appId: number, accept: (details: Details) => boolean = () => true): Promise<Details | null> {
  for (let attempt = 0; attempt < 3; attempt += 1) {
    const details = await readDetails(appId, accept);
    if (details) return details;
  }
  return null;
}

const NO_ANSWER = "Steam did not answer about the Moonlight shortcut. Try again, or restart Steam.";

// Steam keeps the program in quotes.
const programOf = (details: Details) => details.strShortcutExe?.replace(/"/g, "") ?? "";
/** `stored` is the program the backend says the shortcut was last given. */
const isOurs = (details: Details, stored = FLATPAK) =>
  details.strDisplayName === NAME && (programOf(details) === FLATPAK || Boolean(stored) && programOf(details) === stored);

/** A shortcut is only used, changed or closed once both its name and its program have been checked. */
async function verify(appId: number, stored: string): Promise<boolean> {
  if (!overview(appId)) return false;
  const details = await appDetails(appId);
  if (!details) throw new Error(NO_ANSWER);
  return isOurs(details, stored);
}

const forgetShortcut = () => setShortcut(0, false, FLATPAK);

// How long a new shortcut may stay unheard of before it counts as never having been made.
const ABSENT_AFTER = 20000;

/** Removes a shortcut we have seen that AddShortcut gave us, and keeps its id until it is really gone. */
async function discard(appId: number) {
  SteamClient.Apps.RemoveShortcut(appId);
  if (!(await waitFor(() => !overview(appId)))) throw new Error(NO_ANSWER);
  await forgetShortcut();
}

/** Completes a shortcut we added. False means it was not usable and has been removed. */
async function finishShortcut(appId: number): Promise<boolean> {
  // On a failure here the id stays stored as pending, and the next attempt carries on with it.
  if (!(await waitFor(() => overview(appId)))) throw new Error(NO_ANSWER);
  // AddShortcut ignores the name, so it is set afterwards.
  SteamClient.Apps.SetShortcutName(appId, NAME);
  const details = await appDetails(appId);
  if (!details) throw new Error(NO_ANSWER);
  if (programOf(details) !== FLATPAK) {
    await discard(appId);
    return false;
  }
  if (!(await appDetails(appId, details => isOurs(details)))) throw new Error(NO_ANSWER);
  await setShortcut(appId, false, FLATPAK);
  return true;
}

/** An earlier attempt did not get as far as finishing. Never add a second one without dealing with it. */
async function reconcile(appId: number): Promise<number> {
  if (!(await waitFor(() => overview(appId)))) {
    // Not being listed yet proves nothing: Steam can be slow. Wait properly, and ask about the id itself.
    let described = false;
    const registration = SteamClient.Apps.RegisterForAppDetails(appId, details => {
      described ||= Boolean(details && Object.keys(details).length);
    });
    try {
      await waitFor(() => overview(appId) || described, ABSENT_AFTER);
    } finally {
      registration.unregister();
    }
    if (!overview(appId)) {
      if (described) throw new Error(NO_ANSWER);
      SteamClient.Apps.RemoveShortcut(appId);
      await forgetShortcut();
      return 0;
    }
  }
  return (await finishShortcut(appId)) ? appId : 0;
}

async function createShortcut(): Promise<number> {
  const appId = await SteamClient.Apps.AddShortcut(NAME, FLATPAK, "", "");
  if (typeof appId !== "number") throw new Error("Steam could not add the Moonlight shortcut. Restart Steam and try again.");
  try {
    await setShortcut(appId, true, FLATPAK);
  } catch (error) {
    SteamClient.Apps.RemoveShortcut(appId);
    throw error;
  }
  if (!(await finishShortcut(appId))) {
    throw new Error("Steam could not set up the Moonlight shortcut. Restart Steam and try again.");
  }
  return appId;
}

async function findShortcut(): Promise<number> {
  const { appId: stored, pending, executable } = await getShortcut();
  if (stored && pending) return reconcile(stored);
  if (stored && (await verify(stored, executable))) return stored;
  // The stored id can be lost on reinstall; reuse the old shortcut rather than adding another. Not one with another program:
  // without the id, nothing tells it from a shortcut that the user made.
  for (const app of stores().appStore.m_mapApps.values()) {
    if (app.appid !== stored && app.display_name === NAME && (await verify(app.appid, FLATPAK))) return app.appid;
  }
  return 0;
}

async function ensureShortcut(): Promise<number> {
  const appId = (await findShortcut()) || (await createShortcut());
  try {
    const collections = stores().collectionStore;
    if (collections && !collections.BIsHidden(appId)) collections.SetAppsAsHidden([appId], true);
  } catch (error) {
    console.warn("Could not hide the Moonlight shortcut", error);
  }
  return appId;
}

async function changeProgram(appId: number, program: string) {
  SteamClient.Apps.SetShortcutExe(appId, `"${program}"`);
  if (!(await appDetails(appId, details => programOf(details) === program))) {
    throw new Error("Steam did not change the Moonlight shortcut. Restart Steam and try again.");
  }
}

/**
 * Gives our shortcut, which must not be running, the program to run and records it. At every step the shortcut has the
 * Flatpak or the recorded program, so it is still recognised if Steam or the plugin stops halfway.
 */
async function retarget(appId: number, program: string) {
  const details = await appDetails(appId);
  if (!details) throw new Error(NO_ANSWER);
  const current = programOf(details);
  if (current !== program && current !== FLATPAK) await changeProgram(appId, FLATPAK);
  await setShortcut(appId, false, program);
  if (current !== program && program !== FLATPAK) await changeProgram(appId, program);
}

// Everything that touches the shortcut waits its turn, so one attempt cannot change another's halfway.
let tail: Promise<unknown> = Promise.resolve();

function serial<T>(task: () => Promise<T>): Promise<T> {
  const result = tail.then(task, task);
  tail = result.catch(() => {});
  return result;
}

export function isRunning(appId: number): boolean {
  return Boolean(Router.RunningApps?.some(app => Number(app.appid) === appId));
}

export function watchApp(appId: number, changed: (running: boolean) => void): () => void {
  const registration = SteamClient.GameSessions.RegisterForAppLifetimeNotifications(data => {
    if (data.unAppID === appId) changed(data.bRunning);
  });
  return () => registration.unregister();
}

let closing: Promise<void> | undefined;

/** Everyone who wants Moonlight closed shares one request: a second one would kill it before it has finished. */
function terminate(appId: number, justStarted = false): Promise<void> {
  closing ??= close(appId, justStarted).finally(() => { closing = undefined; });
  return closing;
}

async function close(appId: number, justStarted: boolean): Promise<void> {
  const app = overview(appId);
  // Steam can report a start before it lists the app as running.
  if (!app || !(justStarted || isRunning(appId))) return;
  // Asked nicely, Moonlight also closes the app in Sunshine. Steam's way can kill it before it gets to that.
  if (await quitStream().catch(() => false)) {
    if (await waitFor(() => !isRunning(appId), 8000)) return;
  }
  SteamClient.Apps.TerminateApp(app.gameid, false);
  await waitFor(() => !isRunning(appId), 8000);
}

let stopExitWatch: (() => void) | undefined;

function endExitWatch() {
  stopExitWatch?.();
  stopExitWatch = undefined;
}

/** Once Moonlight has closed, Steam can be left on its own page for the running app, which then only shows a spinner. */
function leaveAppPageAfterExit(appId: number) {
  endExitWatch();
  let over = false;
  const off = watchApp(appId, async running => {
    if (running) return;
    off();
    const steam = () => Router.WindowStore?.GamepadUIMainWindowInstance;
    const isStuck = () => {
      const path = steam()?.m_locationPathname ?? "";
      // With another game running, that page is about the other game.
      const isEmpty = path.includes("/apprunning") && !Router.RunningApps?.length;
      return !over && !isRunning(appId) && (isEmpty || path.endsWith(`/app/${appId}`));
    };
    try {
      // Steam may still leave by itself.
      for (let waited = 0; waited < 5000 && !over; waited += 1000) {
        await sleep(1000);
        if (!isStuck()) continue;
        steam()?.NavigateBack();
        await sleep(500);
        if (isStuck()) steam()?.Navigate(ROUTE, true, false);
        return;
      }
    } catch (error) {
      console.warn("Could not leave Steam's page for Moonlight", error);
    }
  });
  stopExitWatch = () => {
    over = true;
    off();
  };
}

// How long after giving up on Moonlight we still act if it turns up.
const LATE_START_LIMIT = 5 * 60 * 1000;

let launches = 0;
let stopLateWatch: (() => void) | undefined;
let dismounted = false;

function endLateWatch() {
  stopLateWatch?.();
  stopLateWatch = undefined;
}

/** Keeps listening after a slow launch: close it if nobody wants it any more, unless a later one took over. */
function watchForLateStart(appId: number, launchNumber: number, wanted: () => boolean) {
  if (dismounted) return;
  const off = watchApp(appId, running => {
    if (!running) return;
    endLateWatch();
    // While still wanted, the caller's own watch takes it up as the stream.
    if (launchNumber === launches && !wanted()) void terminate(appId, true);
  });
  const limit = setTimeout(endLateWatch, LATE_START_LIMIT);
  stopLateWatch = () => {
    clearTimeout(limit);
    off();
  };
}

export function disposeMoonlight() {
  dismounted = true;
  endLateWatch();
  endExitWatch();
}

export function stopMoonlight(): Promise<void> {
  return serial(async () => {
    const { appId, executable } = await getShortcut();
    if (appId && isRunning(appId) && (await verify(appId, executable))) await terminate(appId);
  });
}

/** Our shortcut, if it is running a stream for a session that was recorded when it started. */
export function runningStream(): Promise<{ appId: number; sessionId: string } | null> {
  return serial(async () => {
    const { appId, sessionId, executable } = await getShortcut();
    if (!appId || !sessionId || !isRunning(appId) || !(await verify(appId, executable))) return null;
    // It was started before the plugin was reloaded, so nothing watches for its end yet.
    leaveAppPageAfterExit(appId);
    return { appId, sessionId };
  });
}

export interface StreamAttempt {
  /** The session the stream is for, or empty when Moonlight is opened on its own. */
  sessionId: string;
  /** False once the user has stopped, cancelled or started something else. */
  current: () => boolean;
  watch: (appId: number) => void;
}

/** Starts the shortcut and returns its app id once Steam reports it running, or 0 if no longer wanted. */
export function startMoonlight({ executable, options }: Launch, attempt: StreamAttempt): Promise<number> {
  return serial(async () => {
    if (!attempt.current()) return 0;
    const appId = await ensureShortcut();
    if (!attempt.current()) return 0;
    await terminate(appId);
    if (isRunning(appId)) throw new Error("Steam did not close the last stream. Close Moonlight and try again.");
    await retarget(appId, executable);
    SteamClient.Apps.SetAppLaunchOptions(appId, options);
    if (!(await appDetails(appId, details => details.strLaunchOptions === options))) {
      throw new Error("Steam did not accept the Moonlight launch options.");
    }
    await setStreamSession(attempt.sessionId);
    const app = await waitFor(() => overview(appId));
    if (!app) throw new Error("The Moonlight shortcut disappeared. Try again.");

    // An earlier launch can still turn up during all this. Its late watch stays until a new one takes its place.
    await terminate(appId);
    // The last chance to back out before anything appears on screen.
    if (!attempt.current()) return 0;
    if (isRunning(appId)) throw new Error("Steam did not close the last stream. Close Moonlight and try again.");
    const launchNumber = ++launches;
    endLateWatch();

    let started = false;
    const stopListening = watchApp(appId, running => { started ||= running; });
    try {
      attempt.watch(appId);
      leaveAppPageAfterExit(appId);
      SteamClient.Apps.RunGame(app.gameid, "", -1, 100);
      const appeared = await waitFor(() => started || isRunning(appId), 20000);
      if (!appeared) watchForLateStart(appId, launchNumber, attempt.current);
      if (!attempt.current()) {
        if (appeared) await terminate(appId);
        return 0;
      }
      if (!appeared) throw new Error("Moonlight did not start.");
      return appId;
    } finally {
      stopListening();
    }
  });
}
