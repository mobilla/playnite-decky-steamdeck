import { toaster } from "@decky/api";
import {
  cancelPlay, getLaunchOptions, getMoonlight, getPlay, quitGame, Session, startPlay, streamNow as requestStreamNow,
} from "../backend/api";
import { errorMessage } from "../components/errorMessage";
import { newRequestId } from "../requestId";
import { moonlightMissing } from "../streamOptions";
import { isRunning, runningStream, startMoonlight, stopMoonlight, watchApp } from "../steam/moonlight";
import { createStore } from "./store";

/**
 * preparing: the PC is getting the game ready. launching/streaming: Moonlight is starting or on screen.
 * detached: the game is (still) running on the PC without a stream. failed: nothing is running.
 */
export type Phase = "idle" | "preparing" | "launching" | "streaming" | "detached" | "failed";

export const launch = createStore({
  phase: "idle" as Phase,
  session: null as Session | null,
  /** Made here before the PC answers, so a start can be cancelled while it is still on its way. */
  requestId: "",
  gameId: "",
  gameName: "",
  actionIndex: null as number | null,
  /** The PC that the game was chosen on. */
  profileId: null as string | null,
  error: "",
  unreachable: false,
  /** The run of a game that was asked to quit and may still be open. */
  quitAsked: "",
  /** Whether the library page is showing the progress view. */
  visible: false,
});

const ENDED = ["none", "stopped", "failed"];
/** The PC states in which Moonlight may be opened. In the others the PC is still getting ready. */
// With a virtual display, the PC waits for the stream before it starts the game.
const STREAMABLE = ["ready", "choosingOnPc", "waitingForStream"];

// Bumped whenever the current session is abandoned, so late replies are ignored.
let generation = 0;
// Bumped whenever a pending or running stream is no longer wanted.
let stream = 0;
let timer: number | undefined;
let unwatch: (() => void) | undefined;
let toasted = "";
let failures = 0;
let awaitingStart = false;
/** "Stream now" was pressed before the PC had answered the start. */
let earlyStreamNow = false;
let recovering = false;
/** Set when a stream was found running after a reload but the PC could not be asked about its session. */
let orphan = "";

const toast = (body: string) => toaster.toast({ title: "Playnite", body });

function stopPolling() {
  window.clearTimeout(timer);
  timer = undefined;
}

function abandonStream() {
  stream += 1;
  unwatch?.();
  unwatch = undefined;
}

function forget(patch: Partial<ReturnType<typeof launch.get>> = {}) {
  generation += 1;
  awaitingStart = false;
  earlyStreamNow = false;
  orphan = "";
  stopPolling();
  abandonStream();
  launch.set({
    phase: "idle", session: null, requestId: "", gameId: "", gameName: "", actionIndex: null, profileId: null, error: "",
    unreachable: false, quitAsked: "", visible: false, ...patch,
  });
}

async function closeStream() {
  try {
    await stopMoonlight();
  } catch (error) {
    toast(errorMessage(error));
  }
}

function schedule() {
  stopPolling();
  const started = generation;
  timer = window.setTimeout(async () => {
    try {
      const session = await getPlay();
      if (started !== generation) return;
      failures = 0;
      if (launch.get().unreachable) launch.set({ unreachable: false });
      if (orphan) await settle(session, orphan);
      else await apply(session);
    } catch (error) {
      if (started !== generation) return;
      // Losing the PC for a moment never ends a stream; just keep asking.
      failures += 1;
      if (failures >= 3) launch.set({ unreachable: true });
    }
    if (started === generation && (launch.get().session || orphan)) schedule();
  }, launch.get().phase === "detached" ? 3000 : 1000);
}

async function apply(session: Session) {
  const state = launch.get();
  const onScreen = state.phase === "launching" || state.phase === "streaming";
  const another = session.state === "none"
    || Boolean(state.requestId && session.requestId?.toLowerCase() !== state.requestId.toLowerCase())
    || Boolean(state.session && session.sessionId !== state.session.sessionId);

  if (another) {
    // Before the start has been answered this only means the PC has not seen it yet.
    if (awaitingStart && !state.session) return;
    // The PC forgot it (restart, or another launch). Leave a running stream alone.
    if (onScreen) launch.set({ session: null, requestId: "" });
    else forget();
    return;
  }

  launch.set({ session, gameId: session.gameId, gameName: session.gameName });
  if (session.message && session.message !== toasted) {
    toasted = session.message;
    toast(session.message);
  }

  if (session.state === "failed") {
    forget({ phase: "failed", gameId: session.gameId, gameName: session.gameName, actionIndex: state.actionIndex,
      profileId: state.profileId, error: session.message ?? "The game could not be started.", visible: state.visible });
    if (onScreen) await closeStream();
  } else if (session.state === "stopped") {
    forget();
    toast(`${session.gameName} closed on your PC.`);
    if (onScreen) await closeStream();
  } else if (state.phase === "preparing" && STREAMABLE.includes(session.state)) {
    void openStream();
  }
}

function watch(appId: number, token: number) {
  unwatch?.();
  unwatch = watchApp(appId, running => {
    if (token !== stream) return;
    const { phase, session } = launch.get();
    if (running) {
      // Moonlight can turn up after we have given up waiting for it.
      if (phase === "detached" || phase === "failed") launch.set({ phase: "streaming", error: "" });
    } else if (phase === "streaming") {
      if (session) launch.set({ phase: "detached", visible: true });
      else forget();
    }
  });
}

export async function openStream(): Promise<void> {
  abandonStream();
  const token = stream;
  const current = () => token === stream;
  const { session } = launch.get();
  launch.set({ phase: "launching", error: "" });
  try {
    const moonlight = await getMoonlight();
    if (!moonlight.installed) throw new Error(moonlightMissing(moonlight.path));
    const wanted = await getLaunchOptions(session?.streamApp ?? "Desktop", session?.gameId ?? null, session?.display ?? null,
      session?.screenMode ?? null);
    const appId = await startMoonlight(wanted, {
      sessionId: session?.sessionId ?? "", current, watch: id => watch(id, token),
    });
    // Moonlight can quit before we get here.
    if (appId && current()) launch.set({ phase: isRunning(appId) ? "streaming" : "detached" });
  } catch (error) {
    if (!current()) return;
    const message = errorMessage(error);
    launch.set({ phase: launch.get().session ? "detached" : "failed", error: message });
    toast(message);
  }
}

export async function play(gameId: string, gameName: string, actionIndex: number | null, profileId: string | null = null) {
  if (awaitingStart) return;
  const requestId = newRequestId();
  forget({ phase: "preparing", gameId, gameName, actionIndex, profileId, requestId, visible: true });
  awaitingStart = true;
  toasted = "";
  failures = 0;
  const started = generation;
  try {
    const session = await startPlay(gameId, actionIndex, requestId, profileId);
    if (started !== generation) return;
    awaitingStart = false;
    await apply(session);
    if (started !== generation) return;
    schedule();
    // The first one may have reached the PC before the start did.
    if (earlyStreamNow && launch.get().phase === "preparing") await streamNow();
  } catch (error) {
    if (started !== generation) return;
    awaitingStart = false;
    launch.set({ phase: "failed", session: null, error: errorMessage(error) });
    // The answer may have been lost after the PC accepted the start.
    cancelPlay(requestId).catch(() => {});
  }
}

export const retry = () => {
  const { gameId, gameName, actionIndex, profileId } = launch.get();
  return play(gameId, gameName, actionIndex, profileId);
};

/** Moonlight is on its way or open, and the PC holds the game back until its virtual display is there. */
export const waitsForDisplay = ({ phase, session }: ReturnType<typeof launch.get>) =>
  (phase === "launching" || phase === "streaming") && session?.state === "waitingForStream";

export async function streamNow() {
  const { phase, session, requestId } = launch.get();
  const started = generation;
  if (phase === "detached" && session && STREAMABLE.includes(session.state)) {
    await openStream();
  } else if ((phase === "preparing" && (session || requestId)) || (phase === "detached" && session) || waitsForDisplay(launch.get())) {
    // Not ready yet: ask the PC to stop waiting, and open Moonlight when it says so.
    earlyStreamNow = awaitingStart;
    if (phase === "detached") launch.set({ phase: "preparing", error: "" });
    try {
      const next = await requestStreamNow(requestId || null);
      // This can be about an earlier session, or from before the PC had seen this one. Polling tells what became of it.
      const now = launch.get();
      const isOurs = requestId
        ? now.requestId === requestId && next.requestId?.toLowerCase() === requestId.toLowerCase()
        : Boolean(now.session) && next.sessionId === now.session?.sessionId;
      if (started === generation && isOurs) await apply(next);
    } catch (error) {
      toast(errorMessage(error));
    }
  }
}

export async function stopStreaming() {
  abandonStream();
  if (launch.get().session) launch.set({ phase: "detached" });
  else forget();
  await closeStream();
}

/** Forgets the session. The game is never closed. */
export async function cancel() {
  const { phase, session, requestId } = launch.get();
  forget();
  const stopped = phase === "launching" || phase === "streaming" ? closeStream() : undefined;
  try {
    if (session || requestId) await cancelPlay(requestId || null);
  } catch (error) {
    toast(errorMessage(error));
  }
  await stopped;
}

/** Closes the game on the PC. Polling then sees it end, which also ends the stream. */
export async function quit(gameId: string, runId: string, force: boolean) {
  const started = generation;
  // Also after an error: a game without a window can only be forced.
  const asked = () => { if (started === generation) launch.set({ quitAsked: runId }); };
  try {
    await quitGame(gameId, runId, force);
    asked();
  } catch (error) {
    asked();
    toast(errorMessage(error));
  }
}

/** After sleep Moonlight can be left showing a dead connection. */
export async function resumed() {
  const { phase } = launch.get();
  if (phase !== "launching" && phase !== "streaming") return;
  launch.set({ visible: true });
  await stopStreaming();
}

export const hide = () => launch.set({ visible: false });
export const show = () => launch.set({ visible: true });
export const dismiss = () => forget();
export const reset = () => forget();

/** Takes up a session the PC reports, given the session a still-running stream was started for, if any. */
async function settle(session: Session, streamed: string) {
  const going = !ENDED.includes(session.state);
  const keep = Boolean(streamed) && going && session.sessionId === streamed;
  if (streamed && !keep) {
    // The stream outlived its session.
    forget();
    await closeStream();
  }
  if (!going || (launch.get().phase !== "idle" && !orphan)) return;
  orphan = "";
  launch.set({
    phase: keep ? "streaming" : STREAMABLE.includes(session.state) ? "detached" : "preparing", session, requestId: session.requestId ?? "",
    gameId: session.gameId, gameName: session.gameName, unreachable: false,
  });
  schedule();
}

/** Picks up what is still going after the plugin was reloaded. */
export async function recover() {
  if (launch.get().phase !== "idle" || recovering) return;
  recovering = true;
  const started = generation;
  try {
    const running = await runningStream().catch(() => null);
    const session = await getPlay().catch(() => null);
    if (started !== generation || launch.get().phase !== "idle") return;
    if (running) watch(running.appId, stream);
    if (session) {
      await settle(session, running?.sessionId ?? "");
    } else if (running) {
      // The PC cannot be asked, so the stream is left alone until it can.
      orphan = running.sessionId;
      launch.set({ phase: "streaming", gameName: "your game", unreachable: true });
      schedule();
    }
  } finally {
    recovering = false;
  }
}

export function dispose() {
  forget();
}

/** Moonlight on its own, for pairing it or changing its settings. */
export async function openMoonlight() {
  const { phase } = launch.get();
  if (phase === "launching" || phase === "streaming") return;
  abandonStream();
  const token = stream;
  try {
    const wanted = await getLaunchOptions(null, null, null, null);
    await startMoonlight(wanted, { sessionId: "", current: () => token === stream, watch: () => {} });
  } catch (error) {
    toast(errorMessage(error));
  }
}
