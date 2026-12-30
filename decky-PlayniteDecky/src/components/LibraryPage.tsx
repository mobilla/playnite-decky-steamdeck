import { DialogButton, Focusable, GamepadButton, GamepadEvent, Navigation, Spinner } from "@decky/ui";
import { memo, useEffect, useLayoutEffect, useRef, useState } from "react";
import { GameDto } from "../backend/api";
import { openModal } from "../overlays";
import { filterCount, isInstalled, sortLabel } from "../format";
import * as store from "../state/library";
import ActiveFilters from "./ActiveFilters";
import Cover, { createWatcher, Watch } from "./Cover";
import SearchModal from "./SearchModal";

const openSearch = () => { openModal(<SearchModal />); };
const back = () => Navigation.NavigateBack();

function onButton(event: GamepadEvent) {
  if (event.detail.button === GamepadButton.BUMPER_LEFT) store.cycleTab(-1);
  if (event.detail.button === GamepadButton.BUMPER_RIGHT) store.cycleTab(1);
}

const GameCard = memo(function GameCard({ game, index, watch }: { game: GameDto; index: number; watch: Watch | null }) {
  const focused = () => {
    store.place.gameId = game.id;
    // Three rows before the end.
    if (index >= store.library.get().results.items.length - 21) store.loadMore();
  };
  return (
    <Focusable noFocusRing className={`pnd-card${isInstalled(game) ? "" : " pnd-missing"}`} data-game={game.id}
      aria-label={isInstalled(game) ? game.name : `${game.name}, not installed`}
      onActivate={() => { store.place.gameId = game.id; store.library.set({ openGameId: game.id }); }}
      onOKActionDescription="Open" onFocus={focused} onGamepadFocus={focused}>
      <Cover game={game} watch={watch} />
      <div className="pnd-card-name">{game.name}</div>
    </Focusable>
  );
});

function TabStrip({ state }: { state: ReturnType<typeof store.library.get> }) {
  const strip = useRef<HTMLDivElement>(null);
  const tabs = store.tabs(state);
  if (!tabs.some(tab => tab.id === state.tabId)) {
    tabs.push({ id: state.tabId, title: "Missing", kind: state.tabId.startsWith("saved:") ? "saved" : "preset" });
  }

  useEffect(() => {
    const element = strip.current;
    const active = element?.querySelector<HTMLElement>(".pnd-tab-active");
    if (!element || !active) return;
    element.scrollTo({ left: active.offsetLeft - (element.clientWidth - active.offsetWidth) / 2, behavior: "smooth" });
  }, [state.tabId, tabs.length]);

  return (
    <div className="pnd-tabs" ref={strip}>
      <Focusable className="pnd-tab-row" flow-children="row">
        {tabs.map((tab, index) => (
          <Focusable key={tab.id} noFocusRing role="tab" aria-selected={tab.id === state.tabId} onOKActionDescription="Show"
            className={`pnd-tab pnd-tab-${tab.kind}${tab.id === state.tabId ? " pnd-tab-active" : ""}${
              tab.kind === "saved" && tabs[index - 1]?.kind !== "saved" ? " pnd-tab-first-saved" : ""}`}
            onActivate={() => store.selectTab(tab.id)}>
            {tab.kind === "saved" && <span className="pnd-tab-mark" aria-label="Saved on this Deck">★</span>}
            {tab.title}
            {tab.count !== undefined && <span className="pnd-tab-count">{tab.count}</span>}
          </Focusable>
        ))}
      </Focusable>
    </div>
  );
}

function statusLine(state: ReturnType<typeof store.library.get>): string {
  const { results, query, sorts } = state;
  const saved = store.savedFor(state);
  return [
    results.loading && !results.items.length ? "Loading games" : `${results.total} ${results.total === 1 ? "game" : "games"}`,
    results.sort && `Sorted by ${sortLabel(sorts, results.sort, results.sortAscending)}`,
    query && `Search “${query}”`,
    saved && state.overrides[state.tabId] && "Unsaved changes",
  ].filter(Boolean).join("  ·  ");
}

export default function LibraryPage() {
  const state = store.library.use();
  const { results, metaLoaded, metaError, tabId } = state;
  const problem = metaLoaded ? store.tabProblem(state) : "";
  const [scroller, setScroller] = useState<HTMLDivElement | null>(null);
  const [watch, setWatch] = useState<Watch | null>(null);
  const root = useRef<HTMLDivElement>(null);
  const placed = useRef("");

  useEffect(() => { void store.openLibrary(); }, []);

  useEffect(() => {
    if (!scroller) return;
    const watcher = createWatcher(scroller);
    setWatch(() => watcher.watch);
    return watcher.disconnect;
  }, [scroller]);

  const hasItems = results.items.length > 0;

  // Put the user back where they were; after a tab change or search that is the first game.
  useLayoutEffect(() => {
    if (!scroller) return;
    const wanted = hasItems ? results.key : `empty ${tabId} ${results.key}`;
    if (placed.current === wanted) return;
    placed.current = wanted;
    scroller.scrollTop = store.place.scrollTop;
    const timer = window.setTimeout(() => {
      // Someone turning off filters may want to turn off the next one too.
      const chips = root.current?.querySelector(".pnd-actives");
      if (chips && (chips.contains(chips.ownerDocument.activeElement) || chips.querySelector(".gpfocus"))) return;
      const card = store.place.gameId && scroller.querySelector<HTMLElement>(`[data-game="${store.place.gameId}"]`);
      const target = card || scroller.querySelector<HTMLElement>(".pnd-card")
        || root.current?.querySelector<HTMLElement>(".pnd-tab-active");
      target?.focus({ preventScroll: true });
      target?.scrollIntoView({ block: "nearest", inline: "nearest" });
    }, 50);
    return () => window.clearTimeout(timer);
  }, [scroller, results.key, hasItems, tabId]);

  // A short first page may leave nothing to scroll, so keep filling.
  useEffect(() => {
    if (scroller && hasItems && !results.error && scroller.scrollHeight <= scroller.clientHeight + 400) store.loadMore();
  }, [scroller, results.items.length]);

  const onScroll = () => {
    if (!scroller) return;
    store.place.scrollTop = scroller.scrollTop;
    if (scroller.scrollHeight - scroller.scrollTop - scroller.clientHeight < 900 && !results.error) store.loadMore();
  };

  const focusTab = () => root.current?.querySelector<HTMLElement>(".pnd-tab-active")?.focus({ preventScroll: true });
  const saved = store.savedFor(state);
  const filtered = state.query || filterCount(store.criteriaFor(state)) > 0;

  return (
    <Focusable ref={root} className="pnd-library" onButtonDown={onButton} onCancelButton={back}
      onSecondaryButton={openSearch} onOptionsButton={store.openFilters}
      onCancelActionDescription="Back" onSecondaryActionDescription="Search" onOptionsActionDescription="Filter and sort"
      actionDescriptionMap={{ [GamepadButton.BUMPER_LEFT]: "Previous tab", [GamepadButton.BUMPER_RIGHT]: "Next tab" }}>
      <TabStrip state={state} />
      <div className="pnd-status" aria-live="polite">{metaLoaded && !problem ? statusLine(state) : ""}</div>
      {metaLoaded && !problem && <ActiveFilters onEmpty={focusTab} />}
      <div className="pnd-scroll" ref={setScroller} onScroll={onScroll}>
        {metaError && (
          <Focusable className="pnd-message">
            <p className="error">{metaError}</p>
            <DialogButton onClick={store.retry}>Try again</DialogButton>
          </Focusable>
        )}
        {problem ? (
          <Focusable className="pnd-message">
            <p>{problem}</p>
            <Focusable className="pnd-actions" flow-children="row">
              {saved && <DialogButton onClick={store.openFilters}>Edit filter</DialogButton>}
              <DialogButton onClick={() => store.selectTab(store.ALL_TAB)}>Go to all games</DialogButton>
            </Focusable>
          </Focusable>
        ) : (
          <>
            <Focusable className="pnd-grid" flow-children="grid">
              {results.items.map((game, index) => <GameCard key={game.id} game={game} index={index} watch={watch} />)}
            </Focusable>
            {(results.loading || !metaLoaded) && <div className="pnd-message"><Spinner className="pnd-spinner" /></div>}
            {results.error && (
              <Focusable className="pnd-message">
                <p className="error">{results.error}</p>
                <DialogButton onClick={store.retry}>Try again</DialogButton>
              </Focusable>
            )}
            {results.key && !results.loading && !results.error && !hasItems && (
              <Focusable className="pnd-message">
                <p>{filtered ? "No games match your search and filters." : "No games here."}</p>
                <Focusable className="pnd-actions" flow-children="row">
                  {state.query && <DialogButton onClick={() => store.setQuery("")}>Clear search</DialogButton>}
                  <DialogButton onClick={store.openFilters}>Filter and sort</DialogButton>
                </Focusable>
              </Focusable>
            )}
          </>
        )}
      </div>
    </Focusable>
  );
}
