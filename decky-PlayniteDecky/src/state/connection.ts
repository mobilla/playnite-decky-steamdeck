import {
  canWake, connectSavedProfile, deleteProfile, fetchStatus, getMoonlight, getProfiles, getStreamSettings, HostStatus,
  MoonlightStatus, Profile, setMoonlightPath, setStreamSettings, StreamSettings, wakePc,
} from "../backend/api";
import { errorMessage } from "../components/errorMessage";
import { setImageScope } from "../covers";
import { closeOverlays } from "../overlays";
import { createSaver, saved as settingsSaved } from "./saver";
import { createStore } from "./store";
import { resetLibrary } from "./library";
import * as launch from "./launch";

export const connection = createStore({
  restored: false,
  profile: null as Profile | null,
  profiles: [] as Profile[],
  status: null as HostStatus | null,
  moonlight: null as MoonlightStatus | null,
  stream: null as StreamSettings | null,
  error: "",
  /** The PC gives no answer, and the Deck knows how to wake it. */
  wakeable: false,
  waking: false,
});

const WAKE_TIME = 90 * 1000;

let restoring: Promise<void> | null = null;
// Bumped when another PC is selected or the one in use is deleted, so that a connection still being set up is dropped.
let switches = 0;
// Bumped when the list of PCs changes, so that one that was read before does not bring a deleted PC back.
let lists = 0;

export function restoreConnection(): Promise<void> {
  restoring ??= (async () => {
    const started = switches;
    const listed = lists;
    try {
      const profiles = await getProfiles();
      if (started !== switches || listed !== lists) return;
      connection.set({ profiles });
      const active = profiles.find(profile => profile.active);
      if (!active) return;
      // Kept even if the PC is off right now, so the panel can say which PC it means.
      connection.set({ profile: active });
      setImageScope(active.id);
      await connectSavedProfile(active.id);
      if (started !== switches) return;
      await refreshStatus();
    } catch (error) {
      if (started !== switches) return;
      const wakeable = await canWake().catch(() => false);
      if (started !== switches) return;
      connection.set({ error: errorMessage(error), wakeable });
      restoring = null;
      // A stream may have survived a reload while the PC is out of reach.
      if (connection.get().profile) void launch.recover();
    } finally {
      connection.set({ restored: true });
    }
  })();
  return restoring;
}

// So that a slow answer does not replace a newer one.
let refreshes = 0;
let shownRefresh = 0;

export async function refreshStatus(): Promise<void> {
  const profile = connection.get().profile;
  if (!profile) return;
  const refresh = ++refreshes;
  const [status, moonlight] = await Promise.allSettled([fetchStatus(), getMoonlight()]);
  const wakeable = status.status === "rejected" && await canWake().catch(() => false);
  // The PC may have been found at a new address meanwhile.
  const listed = lists;
  const profiles = await getProfiles().catch(() => null);
  const saved = profiles?.find(other => other.id === profile.id);
  // Whether Moonlight is paired depends on the address.
  const paired = saved && saved.host !== profile.host ? await getMoonlight().catch(() => null) : null;
  if (connection.get().profile?.id !== profile.id || refresh < shownRefresh) return;
  shownRefresh = refresh;
  connection.set({
    ...(profiles && saved ? { profile: saved, ...(listed === lists ? { profiles } : {}) } : {}),
    wakeable,
    status: status.status === "fulfilled" ? status.value : null,
    moonlight: paired ?? (moonlight.status === "fulfilled" ? moonlight.value : null),
    error: status.status === "rejected" ? errorMessage(status.reason) : "",
  });
  // A game may still be running from before the plugin was reloaded. Does nothing while a session is tracked.
  void launch.recover();
}

export async function wake(): Promise<void> {
  const { profile, waking } = connection.get();
  if (!profile || waking) return;
  const isCurrent = () => connection.get().profile?.id === profile.id;
  connection.set({ waking: true });
  try {
    const end = Date.now() + WAKE_TIME;
    for (let round = 0; Date.now() < end && isCurrent() && !connection.get().status; round++) {
      // Again now and then, as nothing tells whether a packet has arrived.
      if (round % 4 === 0) await wakePc();
      await new Promise(resolve => window.setTimeout(resolve, 3000));
      await refreshStatus();
    }
    if (isCurrent() && !connection.get().status && connection.get().wakeable) {
      connection.set({ error: `${profile.name} did not wake up. Wake on LAN must be on in its BIOS and in Windows, and Playnite must be running.` });
    }
  } catch (error) {
    if (isCurrent()) connection.set({ error: errorMessage(error) });
  } finally {
    connection.set({ waking: false });
  }
}

let saveStream: ((change: (current: StreamSettings) => StreamSettings) => Promise<void>) | null = null;
// Bumped for every load, so that settings of an earlier PC are never shown or saved again.
let loads = 0;

export async function loadStreamSettings(): Promise<void> {
  const load = ++loads;
  saveStream = null;
  const profileId = connection.get().profile?.id ?? null;
  await settingsSaved();
  if (load !== loads) return;
  const stream = await getStreamSettings();
  if (load !== loads) return;
  connection.set({ stream });
  saveStream = createSaver(stream, (value, stored) => {
    const keys = Object.keys(value) as (keyof StreamSettings)[];
    return setStreamSettings(Object.fromEntries(keys.filter(key => value[key] !== stored[key]).map(key => [key, value[key]])), profileId);
  }, value => { if (load === loads) connection.set({ stream: value }); });
}

/** Used from the next stream on. */
export async function changeStreamSettings(patch: Partial<StreamSettings>): Promise<void> {
  await saveStream?.(current => ({ ...current, ...patch }));
}

/** An empty path goes back to the Flatpak. */
export async function changeMoonlightPath(path: string): Promise<void> {
  connection.set({ moonlight: await setMoonlightPath(path) });
}

/** Takes what belongs to the PC in use off the screen. */
function leavePc() {
  // A filter that is being edited belongs to it.
  closeOverlays();
  resetLibrary();
  launch.reset();
  // The screen mode is kept per PC.
  loads += 1;
  saveStream = null;
  connection.set({ stream: null });
}

export async function removeProfile(profileId: string): Promise<void> {
  const inUse = () => connection.get().profile?.id === profileId;
  const { phase } = launch.launch.get();
  // Refused rather than stopped: the user can see what is going on and end it.
  if (inUse() && (phase === "preparing" || phase === "launching" || phase === "streaming")) {
    throw new Error("Stop the stream or cancel the start first, then delete this PC.");
  }
  await deleteProfile(profileId);
  // Not the list from the answer, which can be older than one that has already arrived.
  const profiles = connection.get().profiles.filter(profile => profile.id !== profileId);
  lists += 1;
  if (!inUse()) {
    connection.set({ profiles });
    return;
  }
  switches += 1;
  restoring = null;
  leavePc();
  setImageScope("");
  connection.set({ profiles, profile: null, status: null, moonlight: null, error: "", wakeable: false, restored: true });
}

export function setProfile(profile: Profile) {
  const previous = connection.get();
  switches += 1;
  lists += 1;
  if (previous.profile?.id !== profile.id) leavePc();
  setImageScope(profile.id);
  connection.set({
    profile,
    profiles: [profile, ...previous.profiles.filter(other => other.id !== profile.id).map(other => ({ ...other, active: false }))],
    status: null,
    error: "",
    wakeable: false,
  });
  void refreshStatus();
}
