import React from "react";
import { FilterPresetDto } from "../backend/presets";

interface PresetSelectorProps {
  presets: FilterPresetDto[];
  activePresetId: string;
  onSelect: (presetId: string) => void;
}

export default function PresetSelector({ presets, activePresetId, onSelect }: PresetSelectorProps) {
  if (presets.length === 0) return null;

  return (
    <div style={{ marginBottom: 12, display: "flex", alignItems: "center", gap: 8 }}>
      <label htmlFor="playnite-preset" style={{ fontSize: 13, color: "var(--text-secondary)", whiteSpace: "nowrap" }}>Preset</label>
      <select
        className="preset-select"
        id="playnite-preset"
        value={activePresetId}
        onChange={event => onSelect(event.target.value)}
        style={{ flex: 1 }}
      >
        <option value="">All Games</option>
        {presets.map(p => (
          <option key={p.id} value={p.id}>{p.name}</option>
        ))}
      </select>
    </div>
  );
}
