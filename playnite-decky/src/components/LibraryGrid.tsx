import { useState, useEffect } from "react";
import { GameDto, fetchLibrary } from "../backend/api";
import { FilterFieldDto, FilterConditionDto, loadFilters } from "../backend/filters";
import { FilterPresetDto, loadPresets } from "../backend/presets";
import FilterChip from "./FilterChip";
import FilterPanel from "./FilterPanel";
import PresetSelector from "./PresetSelector";
import GameDetail from "./GameDetail";

const pageSize = 50;

export default function LibraryGrid({ onChangeHost }: { onChangeHost: () => void }) {
  const [games, setGames] = useState<GameDto[]>([]);
  const [loading, setLoading] = useState(true);
  const [query, setQuery] = useState("");
  const [page, setPage] = useState(1);
  const [total, setTotal] = useState(0);
  const [selectedGame, setSelectedGame] = useState<GameDto | null>(null);
  const [filterFields, setFilterFields] = useState<FilterFieldDto[]>([]);
  const [presets, setPresets] = useState<FilterPresetDto[]>([]);
  const [activeFilters, setActiveFilters] = useState<FilterConditionDto[]>([]);
  const [showFilterPanel, setShowFilterPanel] = useState(false);
  const [activePresetId, setActivePresetId] = useState<string>("");
  const [error, setError] = useState("");
  const [metadataError, setMetadataError] = useState("");
  const [attempt, setAttempt] = useState(0);

  useEffect(() => {
    let current = true;
    setLoading(true);
    setError("");
    const timer = window.setTimeout(async () => {
      try {
        const result = await fetchLibrary({
          page,
          pageSize,
          query,
          filter: activeFilters.length ? JSON.stringify({ filters: activeFilters }) : "",
          presetId: activePresetId,
        });
        if (!current) return;
        setGames(result.items);
        setTotal(result.total);
      } catch (error) {
        if (current) setError(error instanceof Error ? error.message : String(error));
      } finally {
        if (current) setLoading(false);
      }
    }, 200);
    return () => {
      current = false;
      window.clearTimeout(timer);
    };
  }, [page, query, activeFilters, activePresetId, attempt]);

  useEffect(() => {
    let current = true;
    setMetadataError("");
    void Promise.allSettled([loadFilters(), loadPresets()]).then(([fields, savedPresets]) => {
      if (!current) return;
      if (fields.status === "fulfilled") setFilterFields(fields.value);
      if (savedPresets.status === "fulfilled") setPresets(savedPresets.value);
      if (fields.status === "rejected" || savedPresets.status === "rejected") {
        setMetadataError("Could not load filters or presets.");
      }
    });
    return () => { current = false; };
  }, [attempt]);

  const handleSearch = (q: string) => {
    setQuery(q);
    setPage(1);
  };

  const handleApplyFilters = (filters: FilterConditionDto[]) => {
    setActiveFilters(filters);
    setPage(1);
  };

  const handleApplyPreset = (presetId: string) => {
    setActivePresetId(presetId);
    setPage(1);
  };

  const handleClearFilters = () => {
    setActiveFilters([]);
    setActivePresetId("");
    setPage(1);
  };

  if (selectedGame) {
    return (
      <GameDetail
        game={selectedGame}
        onBack={() => setSelectedGame(null)}
      />
    );
  }

  return (
    <div className="app">
      <div className="header">
        <h1>Library</h1>
        <button className="btn btn-secondary" onClick={onChangeHost}>Change host</button>
      </div>

      {metadataError && <p role="alert">{metadataError} <button className="btn btn-secondary" onClick={() => setAttempt(value => value + 1)}>Retry</button></p>}

      <PresetSelector
        presets={presets}
        activePresetId={activePresetId}
        onSelect={handleApplyPreset}
      />

      <div style={{ display: "flex", gap: 8, marginBottom: 12 }}>
        <input
          className="input"
          value={query}
          onChange={event => handleSearch(event.target.value)}
          placeholder="Search games..."
          aria-label="Search games"
          style={{ flex: 1 }}
        />
        {filterFields.length > 0 && (
          <button className="btn btn-secondary" aria-expanded={showFilterPanel} onClick={() => setShowFilterPanel(!showFilterPanel)}>
            Filters
          </button>
        )}
        {(activeFilters.length > 0 || activePresetId) && (
          <button className="btn btn-secondary" onClick={handleClearFilters}>Clear</button>
        )}
      </div>

      {activeFilters.length > 0 && (
        <div style={{ marginBottom: 12 }}>
          {activeFilters.map((f, i) => (
            <FilterChip
              key={i}
              condition={f}
              field={filterFields.find(ff => ff.field === f.field)}
              onRemove={() => {
                const next = activeFilters.filter((_, idx) => idx !== i);
                handleApplyFilters(next);
              }}
            />
          ))}
        </div>
      )}

      {showFilterPanel && (
        <FilterPanel
          fields={filterFields}
          initialFilters={activeFilters}
          onApply={handleApplyFilters}
          onClose={() => setShowFilterPanel(false)}
        />
      )}

      {loading ? (
        <p role="status">Loading library…</p>
      ) : error ? (
        <div role="alert" className="card">
          <p>{error}</p>
          <button className="btn btn-secondary" onClick={() => setAttempt(value => value + 1)}>Retry</button>
        </div>
      ) : games.length === 0 && page === 1 ? (
        <div className="empty">No games found</div>
      ) : (
        <>
          <div className="library-grid">
            {games.map((game) => (
              <button key={game.id} className="game-card" onClick={() => setSelectedGame(game)}>
                <span className="info">
                  <span className="title">{game.name}</span>
                  <span className="meta">
                    <span className={`status-badge status-${game.installStatus.toLowerCase()}`}>
                      {game.installStatus === "None" ? "Not installed" : game.installStatus}
                    </span>
                    {game.platforms[0] && <span style={{ marginLeft: 6 }}>{game.platforms[0]}</span>}
                  </span>
                </span>
              </button>
            ))}
          </div>
          <div style={{ display: "flex", justifyContent: "space-between", marginTop: 16 }}>
            <button className="btn btn-secondary" disabled={page <= 1} onClick={() => setPage(page - 1)}>
              Previous
            </button>
            <span style={{ alignSelf: "center", fontSize: 13, color: "var(--text-secondary)" }}>
              Page {page} of {Math.ceil(total / pageSize) || 1}
            </span>
            <button className="btn btn-secondary" disabled={page * pageSize >= total} onClick={() => setPage(page + 1)}>
              Next
            </button>
          </div>
        </>
      )}
    </div>
  );
}
