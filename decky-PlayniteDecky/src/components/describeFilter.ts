import { FilterConditionDto, FilterFieldDto } from "../backend/filters";

export function describeFilter(filter: FilterConditionDto, fields: FilterFieldDto[]): string {
  const label = fields.find(f => f.field === filter.field)?.label ?? filter.field;
  const upper = filter.value2 != null ? ` - ${filter.value2}` : "";
  return `${label} ${filter.operator} ${filter.value}${upper}`;
}
