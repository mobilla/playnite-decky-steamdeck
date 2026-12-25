import { useState } from "react";
import { FilterFieldDto, FilterConditionDto, formatFilterValue } from "../backend/filters";

interface FilterPanelProps {
  fields: FilterFieldDto[];
  initialFilters: FilterConditionDto[];
  onApply: (filters: FilterConditionDto[]) => void;
  onClose: () => void;
}

export default function FilterPanel({ fields, initialFilters, onApply, onClose }: FilterPanelProps) {
  const [selectedField, setSelectedField] = useState(fields[0]?.field ?? "");
  const [operator, setOperator] = useState(fields[0]?.operators[0] ?? "");
  const [value, setValue] = useState<string>("");
  const [value2, setValue2] = useState<string>("");
  const [filters, setFilters] = useState(initialFilters);

  const currentField = fields.find(f => f.field === selectedField);
  const operators = currentField?.operators ?? [];
  const canAdd = Boolean(currentField && operator && value.trim()) &&
    (operator !== "between" || (value2.trim() !== "" && Number(value2) >= Number(value)));

  const handleAdd = () => {
    if (!canAdd) return;
    const cond = formatFilterValue(selectedField, operator, value.trim(), operator === "between" ? value2 : undefined);
    setFilters([...filters, cond]);
    setValue("");
    setValue2("");
  };

  const handleRemove = (index: number) => {
    setFilters(filters.filter((_, i) => i !== index));
  };

  const handleApply = () => {
    onApply(filters);
    onClose();
  };

  return (
    <div className="filter-panel" style={{ marginBottom: 12 }}>
      <h3 style={{ fontSize: 14, marginBottom: 12 }}>Filters</h3>

      <div className="filter-row" style={{ marginBottom: 8 }}>
        <select
          className="preset-select"
          value={selectedField}
          aria-label="Filter field"
          onChange={event => {
            setSelectedField(event.target.value);
            const field = fields.find(field => field.field === event.target.value);
            setOperator(field?.operators[0] ?? "");
            setValue("");
            setValue2("");
          }}
          style={{ flex: 1 }}
        >
          {fields.map(f => (
            <option key={f.field} value={f.field}>{f.label}</option>
          ))}
        </select>

        <select
          className="preset-select"
          value={operator}
          onChange={event => setOperator(event.target.value)}
          aria-label="Filter operator"
          style={{ flex: 1 }}
        >
          {operators.map(op => (
            <option key={op} value={op}>{op}</option>
          ))}
        </select>
      </div>

      {currentField?.type === "enum" ? (
        <select
          className="input"
          value={value}
          onChange={event => setValue(event.target.value)}
          aria-label="Filter value"
          style={{ marginBottom: 8 }}
        >
          <option value="">Select...</option>
          {currentField.values?.map(v => (
            <option key={v} value={v}>{v}</option>
          ))}
        </select>
      ) : currentField?.type === "bool" ? (
        <select
          className="input"
          value={value}
          onChange={event => setValue(event.target.value)}
          aria-label="Filter value"
          style={{ marginBottom: 8 }}
        >
          <option value="">Select…</option>
          <option value="true">True</option>
          <option value="false">False</option>
        </select>
      ) : (
        <>
          <input
            className="input"
            type={currentField?.type === "number" ? "number" : "text"}
            value={value}
            onChange={event => setValue(event.target.value)}
            aria-label="Filter value"
            placeholder="Value"
            style={{ marginBottom: 8 }}
          />
          {operator === "between" && (
            <input
              className="input"
              type="number"
              value={value2}
              onChange={event => setValue2(event.target.value)}
              aria-label="Filter upper bound"
              placeholder="To"
              style={{ marginBottom: 8 }}
            />
          )}
        </>
      )}

      <button className="btn btn-secondary" onClick={handleAdd} disabled={!canAdd} style={{ marginBottom: 12 }}>
        Add Filter
      </button>

      {filters.length > 0 && (
        <div style={{ marginBottom: 12 }}>
          {filters.map((f, i) => (
            <div key={i} className="chip">
              <span>{fields.find(field => field.field === f.field)?.label ?? f.field} {f.operator} {f.value}{f.value2 != null ? ` - ${f.value2}` : ""}</span>
              <button aria-label="Remove filter" onClick={() => handleRemove(i)}>&times;</button>
            </div>
          ))}
        </div>
      )}

      <div style={{ display: "flex", gap: 8 }}>
        <button className="btn" onClick={handleApply}>Apply</button>
        <button className="btn btn-secondary" onClick={onClose}>Close</button>
      </div>
    </div>
  );
}
