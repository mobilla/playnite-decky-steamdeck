import { callable } from "@decky/api";

export interface Profile {
  id: string;
  name: string;
  host: string;
  port: number;
  use_ssl: boolean;
  active: boolean;
  /** Encrypted, and only this PC's certificate is accepted. */
  secure: boolean;
}

export interface GameDto {
  id: string;
  name: string;
  platforms: string[];
  genres: string[];
  installStatus: string;
  /** Tells this run of the game from others. Only with fetchGame, while the game is running. */
  runId?: string | null;
  description?: string | null;
  developers: string[];
  publishers: string[];
  favorite: boolean;
  hidden: boolean;
  playtime: number;
  rating?: number | null;
  source: string;
  releaseDate?: string | null;
  lastPlayed?: string | null;
  completionStatus?: string | null;
  coverId: string | null;
  backgroundId: string | null;
}

export interface FilterField {
  field: string;
  label: string;
  type: string;
  operators: string[];
  values?: string[] | null;
  /** How many games in the library have each value. */
  counts?: number[] | null;
}

export interface Condition {
  field: string;
  operator: string;
  value: string | number | boolean | string[];
  value2?: number;
}

export interface Preset {
  id: string;
  name: string;
  sortOrder: string;
  sortAscending: boolean;
  count: number;
}

export interface SortOption {
  id: string;
  label: string;
}

/** What the Deck adds on top of a tab. An empty sort leaves the order to the preset, or to name. */
export interface Criteria {
  installed: boolean;
  conditions: Condition[];
  sort: string;
  sortAscending: boolean;
}

export interface SavedFilter extends Criteria {
  id: string;
  name: string;
  presetId: string | null;
}

export interface LibraryQuery extends Partial<Criteria> {
  page?: number;
  pageSize?: number;
  q?: string;
  presetId?: string;
}

export interface LibraryPage {
  items: GameDto[];
  total: number;
  page: number;
  pageSize: number;
  sort: string;
  sortAscending: boolean;
}

export type SessionState =
  | "none" | "starting" | "waitingForWindow" | "choosingOnPc" | "waitingForStream" | "preparingStream" | "ready" | "stopped" | "failed";

export interface Session {
  sessionId: string;
  requestId?: string | null;
  gameId: string;
  gameName: string;
  state: SessionState;
  runId?: string | null;
  monitor: { name: string; displayName: string; width: number; height: number; isPrimary: boolean } | null;
  monitorMatch: "matched" | "notConfigured" | "notFound" | "busy" | "failed" | null;
  message: string | null;
  streamApp: string;
  /** What the Deck asked for when the game started. Older versions of the extension do not say. */
  display?: StreamSettings | null;
  screenMode?: ScreenMode;
}

export interface GameActions {
  actions: { index: number; name: string }[];
  choiceOnPc: boolean;
}

export interface HostStatus {
  status: string;
  playniteVersion: string;
  apiVersion: number;
  hostName: string;
  sunshine?: { configured: boolean; reachable: boolean; message: string | null };
}

export interface MoonlightStatus {
  installed: boolean;
  paired: boolean | null;
  /** Empty for the Flatpak. */
  path: string;
}

export const connectProfile = callable<
  [name: string, host: string, port: number, token: string, useSsl: boolean],
  Profile
>("connect_profile");
export interface Pairing {
  state: "none" | "pending" | "approved" | "denied" | "expired";
  code?: string;
  host?: string;
  profile?: Profile;
}

export interface FoundHost {
  name: string;
  host: string;
  port: number;
  use_ssl: boolean;
}

export const findHosts = callable<[], FoundHost[]>("find_hosts");
export const startPairing = callable<[host: string, port: number, useSsl: boolean], Pairing>("start_pairing");
export const getPairing = callable<[], Pairing>("get_pairing");
export const checkPairing = callable<[], Pairing>("check_pairing");
export const cancelPairing = callable<[], Pairing>("cancel_pairing");
export const connectSavedProfile = callable<[profileId: string], Profile>("connect_saved_profile");
export const getProfiles = callable<[], Profile[]>("get_profiles");
/** Returns the PCs that are left. */
export const deleteProfile = callable<[profileId: string], Profile[]>("delete_profile");
export const fetchStatus = callable<[], HostStatus>("fetch_status");
export const fetchLibrary = callable<[query: LibraryQuery], LibraryPage>("fetch_library");
export const fetchGame = callable<[gameId: string], GameDto>("fetch_game");
export const fetchActions = callable<[gameId: string], GameActions>("fetch_actions");
export const fetchFilters = callable<[], FilterField[]>("fetch_filters");
export const fetchPresets = callable<[], Preset[]>("fetch_presets");
export const fetchSorts = callable<[], SortOption[]>("fetch_sorts");
export const fetchImage = callable<[gameId: string, kind: "cover" | "background", imageId: string, width: number], string>("fetch_image");

export const startPlay = callable<[gameId: string, actionIndex: number | null, requestId: string, profileId: string | null], Session>("start_play");
export const getPlay = callable<[], Session>("get_play");
export const streamNow = callable<[requestId: string | null], Session>("stream_now");
export const cancelPlay = callable<[requestId: string | null], Session>("cancel_play");

/** Asks the game to close. With force, the PC ends it without asking. */
export const quitGame = callable<[gameId: string, runId: string, force: boolean], void>("quit_game");
export const installGame = callable<[gameId: string], void>("install_game");

export interface GameWindows {
  /** The program the user picked, or null if the PC finds the window itself. */
  chosen: string | null;
  isRunning: boolean;
  windows: { program: string; title: string }[];
}

export const fetchWindows = callable<[gameId: string], GameWindows>("fetch_windows");
export const chooseWindow = callable<[gameId: string, program: string | null], GameWindows>("choose_window");

/** True if the PC gave no answer and the Deck knows how to wake it. */
export const canWake = callable<[], boolean>("can_wake");
export const wakePc = callable<[], void>("wake_pc");
/** Returns the path of the report on the Deck. */
export const saveDiagnostics = callable<[], string>("save_diagnostics");

export const getSavedFilters = callable<[], SavedFilter[]>("get_saved_filters");
export const saveFilter = callable<[filter: Omit<SavedFilter, "id"> & { id?: string }], SavedFilter>("save_filter");
export const deleteFilter = callable<[filterId: string], SavedFilter[]>("delete_filter");

export const getMoonlight = callable<[], MoonlightStatus>("get_moonlight");
export const setMoonlightPath = callable<[path: string], MoonlightStatus>("set_moonlight_path");
/** The program the Steam shortcut has to run, and its launch options. */
export interface Launch {
  executable: string;
  options: string;
}
export const getLaunchOptions = callable<[streamApp: string | null, gameId: string | null, display: StreamSettings | null, screenMode: ScreenMode | null], Launch>("get_launch_options");
/** Whether the PC's monitor changes to fit the stream, stays as it is, or Apollo adds a virtual one. */
export type ScreenMode = "resize" | "leave" | "virtual";
/** How the stream runs. Null and empty leave it to Moonlight's own setting. */
export interface StreamSettings {
  width: number;
  height: number;
  fps: number;
  hdr: boolean | null;
  /** Kbps, 0 for automatic. */
  bitrate: number;
  audio: string;
  audioOnPc: boolean | null;
  screenMode: ScreenMode;
}

export const getStreamSettings = callable<[], StreamSettings>("get_stream_settings");
/** Takes only what changed. The screen mode is kept for the given PC, or for the active one. */
export const setStreamSettings = callable<[settings: Partial<StreamSettings>, profileId: string | null], StreamSettings>("set_stream_settings");
/** Only what the game has of its own; empty if it uses the settings for all games. */
export const getGameSettings = callable<[gameId: string], Partial<StreamSettings>>("get_game_settings");
export const setGameSettings = callable<[gameId: string, settings: Partial<StreamSettings> | null, profileId: string | null], Partial<StreamSettings>>("set_game_settings");
/** Asks Moonlight to finish properly. False if it is not running. */
export const quitStream = callable<[], boolean>("quit_stream");
/** pending: added by us but not yet finished. sessionId: what the last stream was started for. */
export interface Shortcut {
  appId: number;
  pending: boolean;
  sessionId: string;
  /** The program the shortcut was last given. */
  executable: string;
}

export const getShortcut = callable<[], Shortcut>("get_shortcut");
export const setShortcut = callable<[appId: number, pending: boolean, executable: string], void>("set_shortcut");
export const setStreamSession = callable<[sessionId: string], void>("set_stream_session");
