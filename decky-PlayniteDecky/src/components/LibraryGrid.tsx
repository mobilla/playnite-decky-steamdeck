import { useState, useEffect } from "react";
import { GameDto, fetchLibrary } from "../backend/api";
import { FilterFieldDto, FilterConditionDto, loadFilters } from "../backend/filters";
import { FilterPresetDto, loadPresets } from "../backend/presets";
import { ButtonItem, DropdownItem, PanelSection, PanelSectionRow, TextField } from "@decky/ui";
import FilterPanel from "./FilterPanel";
import { describeFilter } from "./describeFilter";
import { errorMessage } from "./errorMessage";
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
        if (current) setError(errorMessage(error));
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

  if (showFilterPanel) {
    return (
      <FilterPanel
        fields={filterFields}
        initialFilters={activeFilters}
        onApply={handleApplyFilters}
        onClose={() => setShowFilterPanel(false)}
      />
    );
  }

  if (selectedGame) {
    return (
      <GameDetail
        game={selectedGame}
        onBack={() => setSelectedGame(null)}
      />
    );
  }

  return (
    <>
      <PanelSection title="Library">
        {metadataError && (
          <PanelSectionRow>
            <ButtonItem layout="below" description={metadataError} onClick={() => setAttempt(value => value + 1)}>Retry</ButtonItem>
          </PanelSectionRow>
        )}
        <PanelSectionRow>
          <TextField label="Search games" bShowClearAction value={query} onChange={event => handleSearch(event.target.value)} />
        </PanelSectionRow>
        {presets.length > 0 && (
          <PanelSectionRow>
            <DropdownItem label="Preset" layout="below" selectedOption={activePresetId}
              rgOptions={[{ data: "", label: "All Games" }, ...presets.map(p => ({ data: p.id, label: p.name }))]}
              onChange={option => handleApplyPreset(option.data)} />
          </PanelSectionRow>
        )}
        {filterFields.length > 0 && (
          <PanelSectionRow>
            <ButtonItem layout="below" onClick={() => setShowFilterPanel(true)}
              description={activeFilters.map(f => describeFilter(f, filterFields)).join(", ")}>
              Filters{activeFilters.length > 0 ? ` (${activeFilters.length})` : ""}
            </ButtonItem>
          </PanelSectionRow>
        )}
        {(activeFilters.length > 0 || activePresetId || query) && (
          <PanelSectionRow>
            <ButtonItem layout="below" onClick={() => { setQuery(""); handleClearFilters(); }}>Clear all</ButtonItem>
          </PanelSectionRow>
        )}
      </PanelSection>

      <PanelSection title={loading || error ? "Games" : `Games (${total})`} spinner={loading}>
        {loading ? null : error ? (
          <PanelSectionRow>
            <ButtonItem layout="below" description={error} onClick={() => setAttempt(value => value + 1)}>Retry</ButtonItem>
          </PanelSectionRow>
        ) : games.length === 0 && page === 1 ? (
          <PanelSectionRow>No games found</PanelSectionRow>
        ) : (
          <>
            {games.map(game => (
              <PanelSectionRow key={game.id}>
                <ButtonItem layout="below" onClick={() => setSelectedGame(game)}
                  description={[game.installStatus === "None" ? "Not installed" : game.installStatus, game.platforms[0]].filter(Boolean).join(" · ")}>
                  {game.name}
                </ButtonItem>
              </PanelSectionRow>
            ))}
            <PanelSectionRow>
              <ButtonItem layout="below" disabled={page <= 1} onClick={() => setPage(page - 1)}>Previous page</ButtonItem>
            </PanelSectionRow>
            <PanelSectionRow>
              <ButtonItem layout="below" disabled={page * pageSize >= total} onClick={() => setPage(page + 1)}
                description={`Page ${page} of ${Math.ceil(total / pageSize) || 1}`}>
                Next page
              </ButtonItem>
            </PanelSectionRow>
          </>
        )}
      </PanelSection>

      <PanelSection>
        <PanelSectionRow>
          <ButtonItem layout="below" onClick={onChangeHost}>Change PC</ButtonItem>
        </PanelSectionRow>
      </PanelSection>
    </>
  );
}
