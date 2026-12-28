import { useState } from "react";
import { ButtonItem, DropdownItem, Focusable, PanelSection, PanelSectionRow, TextField } from "@decky/ui";
import { FilterFieldDto, FilterConditionDto, formatFilterValue } from "../backend/filters";
import { describeFilter } from "./describeFilter";

interface FilterPanelProps {
  fields: FilterFieldDto[];
  initialFilters: FilterConditionDto[];
  onApply: (filters: FilterConditionDto[]) => void;
  onClose: () => void;
}

export default function FilterPanel({ fields, initialFilters, onApply, onClose }: FilterPanelProps) {
  const [selectedField, setSelectedField] = useState(fields[0]?.field ?? "");
  const [operator, setOperator] = useState(fields[0]?.operators[0] ?? "");
  const [value, setValue] = useState("");
  const [value2, setValue2] = useState("");
  const [filters, setFilters] = useState(initialFilters);

  const currentField = fields.find(f => f.field === selectedField);
  const choices = currentField?.type === "bool" ? ["true", "false"]
    : currentField?.type === "enum" ? currentField.values ?? [] : null;
  const isNumber = currentField?.type === "number";
  const canAdd = Boolean(currentField && operator && value.trim()) &&
    (operator !== "between" || (value2.trim() !== "" && Number(value2) >= Number(value)));

  const handleAdd = () => {
    setFilters([...filters, formatFilterValue(selectedField, operator, value.trim(), operator === "between" ? value2 : undefined)]);
    setValue("");
    setValue2("");
  };

  return (
    <Focusable onCancelButton={onClose}>
      <PanelSection title="Filters">
        <PanelSectionRow>
          <DropdownItem label="Field" layout="below" selectedOption={selectedField}
            rgOptions={fields.map(f => ({ data: f.field, label: f.label }))}
            onChange={option => {
              setSelectedField(option.data);
              setOperator(fields.find(f => f.field === option.data)?.operators[0] ?? "");
              setValue("");
              setValue2("");
            }} />
        </PanelSectionRow>
        <PanelSectionRow>
          <DropdownItem label="Condition" layout="below" selectedOption={operator}
            rgOptions={(currentField?.operators ?? []).map(op => ({ data: op, label: op }))}
            onChange={option => setOperator(option.data)} />
        </PanelSectionRow>
        <PanelSectionRow>
          {choices ? (
            <DropdownItem label="Value" layout="below" strDefaultLabel="Select…" selectedOption={value}
              rgOptions={choices.map(choice => ({ data: choice, label: choice }))}
              onChange={option => setValue(option.data)} />
          ) : (
            <TextField label="Value" mustBeNumeric={isNumber} value={value} onChange={event => setValue(event.target.value)} />
          )}
        </PanelSectionRow>
        {operator === "between" && (
          <PanelSectionRow>
            <TextField label="To" mustBeNumeric value={value2} onChange={event => setValue2(event.target.value)} />
          </PanelSectionRow>
        )}
        <PanelSectionRow>
          <ButtonItem layout="below" disabled={!canAdd} onClick={handleAdd}>Add filter</ButtonItem>
        </PanelSectionRow>
        {filters.map((filter, i) => (
          <PanelSectionRow key={i}>
            <ButtonItem layout="below" description={describeFilter(filter, fields)}
              onClick={() => setFilters(filters.filter((_, index) => index !== i))}>
              Remove
            </ButtonItem>
          </PanelSectionRow>
        ))}
        <PanelSectionRow>
          <ButtonItem layout="below" onClick={() => { onApply(filters); onClose(); }}>Apply</ButtonItem>
        </PanelSectionRow>
        <PanelSectionRow>
          <ButtonItem layout="below" onClick={onClose}>Cancel</ButtonItem>
        </PanelSectionRow>
      </PanelSection>
    </Focusable>
  );
}
