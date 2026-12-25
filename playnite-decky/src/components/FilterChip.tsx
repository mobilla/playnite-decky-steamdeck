import { FilterConditionDto, FilterFieldDto } from "../backend/filters";

interface FilterChipProps {
  condition: FilterConditionDto;
  field?: FilterFieldDto;
  onRemove: () => void;
}

export default function FilterChip({ condition, field, onRemove }: FilterChipProps) {
  return (
    <div className="chip">
      <span>
        <strong>{field?.label || condition.field}</strong> {condition.operator} {String(condition.value ?? "")}
        {condition.value2 != null ? ` - ${condition.value2}` : ""}
      </span>
      <button aria-label={`Remove ${field?.label ?? condition.field} filter`} onClick={onRemove}>&times;</button>
    </div>
  );
}
