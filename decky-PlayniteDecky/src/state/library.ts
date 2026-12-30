import {
  Criteria, deleteFilter, fetchFilters, fetchLibrary, fetchPresets, fetchSorts, FilterField, GameDto, getSavedFilters,
  LibraryQuery, Preset, SavedFilter, saveFilter, SortOption,
} from "../backend/api";
import { errorMessage } from "../components/errorMessage";
import { clearImages } from "../covers";
import { activeFilters } from "../format";
import { createStore } from "./store";

export const PAGE_SIZE = 60;
const STALE_AFTER = 10 * 60 * 1000;
export const ALL_TAB = "all";
export const EMPTY_CRITERIA: Criteria = { installed: false, conditions: [], sort: "", sortAscending: true };

interface Results {
  key: string;
  items: GameDto[];
  total: number;
  page: number;
  sort: string;
  sortAscending: boolean;
  loading: boolean;
  error: string;
  loadedAt: number;
}

const noResults: Results = {
  key: "", items: [], total: 0, page: 0, sort: "", sortAscending: true, loading: false, error: "", loadedAt: 0,
};

const initial = {
  openGameId: null as string | null,
  /** Whether the filter page is open. */
  filtering: false,
  tabId: ALL_TAB,
  query: "",
  /** Unsaved filter and sort choices, one set per tab. */
  overrides: {} as Record<string, Criteria>,
  presets: null as Preset[] | null,
  saved: [] as SavedFilter[],
  fields: [] as FilterField[],
  sorts: [] as SortOption[],
  metaLoaded: false,
  metaError: "",
  results: noResults,
};

export const library = createStore(initial);
type State = typeof initial;

/** Restored when the page mounts again. Not state: changing it must not re-render 3000 cards. */
export const place = { scrollTop: 0, gameId: "" };

// Bumped on every change of PC, so late answers from the previous one are dropped.
let generation = 0;
// Bumped for every new first page. The same query can be asked twice (All, a preset, All again).
let revision = 0;
// Bumped by every save and delete, so a list of saved filters read before it is not put back.
let savedRevision = 0;

export function resetLibrary() {
  generation += 1;
  place.scrollTop = 0;
  place.gameId = "";
  clearImages();
  window.clearTimeout(changing);
  recent.set({ games: null });
  library.set(initial);
}

export interface TabInfo {
  id: string;
  title: string;
  kind: "all" | "preset" | "saved";
  count?: number;
}

export function tabs(state: State): TabInfo[] {
  return [
    { id: ALL_TAB, title: "All games", kind: "all" },
    ...(state.presets ?? []).map((preset): TabInfo => ({ id: `preset:${preset.id}`, title: preset.name, kind: "preset", count: preset.count })),
    ...state.saved.map((filter): TabInfo => ({ id: `saved:${filter.id}`, title: filter.name, kind: "saved" })),
  ];
}

export function savedFor(state: State, tabId = state.tabId): SavedFilter | undefined {
  return tabId.startsWith("saved:") ? state.saved.find(filter => `saved:${filter.id}` === tabId) : undefined;
}

export function presetIdFor(state: State, tabId = state.tabId): string {
  return tabId.startsWith("preset:") ? tabId.slice("preset:".length) : savedFor(state, tabId)?.presetId ?? "";
}

export function criteriaFor(state: State, tabId = state.tabId): Criteria {
  const override = state.overrides[tabId];
  if (override) return override;
  const saved = savedFor(state, tabId);
  if (!saved) return EMPTY_CRITERIA;
  const { installed, conditions, sort, sortAscending } = saved;
  return { installed, conditions, sort, sortAscending };
}

/** Says why the current tab cannot be listed. It must never fall back to showing every game. */
export function tabProblem(state: State): string {
  const presetId = presetIdFor(state);
  if (presetId && state.presets && !state.presets.some(preset => preset.id === presetId)) {
    return state.tabId.startsWith("saved:")
      ? "The Playnite preset this filter is based on no longer exists."
      : "This Playnite preset no longer exists.";
  }
  if (state.tabId.startsWith("saved:") && !savedFor(state)) return "This filter no longer exists.";
  return "";
}

export function requestFor(state: State): LibraryQuery {
  const presetId = presetIdFor(state);
  return {
    ...criteriaFor(state),
    ...(state.query ? { q: state.query } : {}),
    ...(presetId ? { presetId } : {}),
  };
}

function keyFor(state: State): string {
  const presetId = presetIdFor(state);
  // The preset itself is part of the key, so editing it on the PC reloads the tab.
  return JSON.stringify([state.tabId, requestFor(state), state.presets?.find(preset => preset.id === presetId)]);
}

async function fetchPage(key: string, page: number) {
  const started = generation;
  const asked = revision;
  const current = () => started === generation && asked === revision;
  try {
    const reply = await fetchLibrary({ ...requestFor(library.get()), page, pageSize: PAGE_SIZE });
    if (!current()) return;
    const results = library.get().results;
    const known = new Set(results.items.map(game => game.id));
    const items = page === 1 ? reply.items : [...results.items, ...reply.items.filter(game => !known.has(game.id))];
    library.set({
      results: {
        key, items, page, sort: reply.sort, sortAscending: reply.sortAscending, loading: false, error: "",
        total: reply.items.length ? reply.total : items.length,
        loadedAt: page === 1 ? Date.now() : results.loadedAt,
      },
    });
  } catch (error) {
    if (current()) library.set({ results: { ...library.get().results, loading: false, error: errorMessage(error) } });
  }
}

/** Loads the first page if what should be on screen has changed. */
export function syncResults(force = false) {
  const state = library.get();
  if (!state.metaLoaded) return;
  if (tabProblem(state)) {
    revision += 1;
    if (state.results !== noResults) library.set({ results: noResults });
    return;
  }
  const key = keyFor(state);
  if (!force && state.results.key === key) return;
  place.scrollTop = 0;
  place.gameId = "";
  // Old games are cleared at once so a new tab never shows the previous one's.
  revision += 1;
  library.set({ results: { ...noResults, key, loading: true } });
  void fetchPage(key, 1);
}

export function loadMore() {
  const { results } = library.get();
  if (!results.key || results.loading || results.items.length >= results.total) return;
  library.set({ results: { ...results, loading: true, error: "" } });
  void fetchPage(results.key, results.page + 1);
}

export function retry() {
  const { results } = library.get();
  if (library.get().metaError) {
    void loadMeta().then(() => syncResults());
  }
  if (results.items.length) {
    library.set({ results: { ...results, error: "" } });
    loadMore();
  } else if (results.error) {
    syncResults(true);
  }
}

export async function loadMeta(): Promise<void> {
  const started = generation;
  const savedBefore = savedRevision;
  const [presets, fields, sorts, saved] = await Promise.allSettled([fetchPresets(), fetchFilters(), fetchSorts(), getSavedFilters()]);
  if (started !== generation) return;
  const failed = [presets, fields, sorts, saved].find((result): result is PromiseRejectedResult => result.status === "rejected");
  const previous = library.get();
  library.set({
    presets: presets.status === "fulfilled" ? presets.value : previous.presets,
    fields: fields.status === "fulfilled" ? fields.value : previous.fields,
    sorts: sorts.status === "fulfilled" ? sorts.value : previous.sorts,
    saved: saved.status === "fulfilled" && savedBefore === savedRevision ? saved.value : previous.saved,
    metaError: failed ? errorMessage(failed.reason) : "",
    metaLoaded: true,
  });
}

/** Called whenever the library page appears. Keeps what was on screen unless it is out of date. */
export async function openLibrary() {
  const age = Date.now() - library.get().results.loadedAt;
  if (library.get().metaLoaded) syncResults();
  await loadMeta();
  const { results } = library.get();
  syncResults(Boolean(results.loadedAt) && age > STALE_AFTER);
}

export function selectTab(tabId: string) {
  if (tabId === library.get().tabId) return;
  library.set({ tabId });
  syncResults();
}

export function cycleTab(step: number) {
  const all = tabs(library.get());
  const index = all.findIndex(tab => tab.id === library.get().tabId);
  selectTab(all[(Math.max(index, 0) + step + all.length) % all.length].id);
}

export function setQuery(query: string) {
  library.set({ query: query.trim() });
  syncResults();
}

/** Two sets of choices that list the same games are the same, whatever order they were made in. */
function signature({ installed, conditions, sort, sortAscending }: Criteria): string {
  const sorted = conditions
    .map(condition => JSON.stringify({ ...condition, value: Array.isArray(condition.value) ? [...condition.value].sort() : condition.value }))
    .sort();
  return JSON.stringify([installed, sorted, sort, sort ? sortAscending : true]);
}

let changing: number | undefined;

/** Takes effect at once. The games follow a moment later, so that several quick changes are one request. */
export function changeCriteria(criteria: Criteria) {
  const state = library.get();
  const isUnchanged = signature(savedFor(state) ?? EMPTY_CRITERIA) === signature(criteria);
  library.set({ overrides: isUnchanged ? withoutOverride(state.tabId) : { ...state.overrides, [state.tabId]: criteria } });
  window.clearTimeout(changing);
  changing = window.setTimeout(() => syncResults(), 300);
}

/** Switches off one of the active filters, or the chosen order, and leaves the others alone. */
export function turnOff(key: string) {
  const state = library.get();
  const filter = activeFilters(criteriaFor(state), state.fields, state.sorts).find(other => other.key === key);
  if (filter) changeCriteria(filter.rest);
}

/** Whether the number of games is about to change. */
export const isPending = (state: State) => state.results.loading || state.results.key !== keyFor(state);

export const openFilters = () => library.set({ filtering: true });

export function closeFilters() {
  window.clearTimeout(changing);
  if (!library.get().filtering) return;
  library.set({ filtering: false });
  syncResults();
}

/** Shows what the PC says about a game now, for example after it was installed. */
export function updateGame(game: GameDto) {
  const { results } = library.get();
  const known = results.items.find(item => item.id === game.id);
  if (!known || known.installStatus === game.installStatus) return;
  library.set({ results: { ...results, items: results.items.map(item => item === known ? { ...item, installStatus: game.installStatus } : item) } });
}

/** The games to continue with, for the panel. Null until the PC has answered. */
export const recent = createStore({ games: null as GameDto[] | null });

export async function loadRecent() {
  const started = generation;
  const { items } = await fetchLibrary({ installed: true, sort: "RecentActivity", sortAscending: false, page: 1, pageSize: 5 });
  if (started === generation) recent.set({ games: items.filter(game => game.lastPlayed) });
}

function withoutOverride(tabId: string): Record<string, Criteria> {
  const overrides = { ...library.get().overrides };
  delete overrides[tabId];
  return overrides;
}

export async function storeFilter(filter: Omit<SavedFilter, "id"> & { id?: string }) {
  const started = generation;
  const { tabId, overrides: before } = library.get();
  const saved = await saveFilter(filter);
  // The PC was changed meanwhile, and its own filters are on screen now.
  if (started !== generation) return;
  savedRevision += 1;
  const state = library.get();
  const exists = state.saved.some(other => other.id === saved.id);
  // The tab the choices were made on goes back to how it was, unless the user has gone on with it or to another one.
  const isUntouched = state.overrides[tabId] === before[tabId];
  // Back at the old version of this filter there was nothing to override, but there is now.
  const wanted = criteriaFor(state, tabId);
  const isReplaced = tabId === `saved:${saved.id}` && signature(wanted) !== signature(saved);
  library.set({
    saved: exists ? state.saved.map(other => other.id === saved.id ? saved : other) : [...state.saved, saved],
    ...(isUntouched ? { overrides: withoutOverride(tabId) }
      : isReplaced ? { overrides: { ...state.overrides, [tabId]: wanted } } : {}),
    ...(isUntouched && state.tabId === tabId ? { tabId: `saved:${saved.id}` } : {}),
  });
  syncResults();
}

export async function removeFilter(filterId: string) {
  const started = generation;
  const saved = await deleteFilter(filterId);
  if (started !== generation) return;
  savedRevision += 1;
  const wasOpen = library.get().tabId === `saved:${filterId}`;
  library.set({
    saved,
    overrides: withoutOverride(`saved:${filterId}`),
    ...(wasOpen ? { tabId: ALL_TAB } : {}),
  });
  syncResults();
}
