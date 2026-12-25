import { FilterFieldDto, FilterConditionDto, fetchFilters } from "./api";

export type { FilterFieldDto, FilterConditionDto };

const SUPPORTED_FIELDS = new Set([
  "platforms", "genres", "installStatus", "favorite", "name", "source",
  "playtime", "releaseYear", "rating"
]);

export function isSupportedField(field: string): boolean {
  return SUPPORTED_FIELDS.has(field);
}

export function formatFilterValue(field: string, operator: string, value: any, value2?: any): FilterConditionDto {
  const cond: FilterConditionDto = { field, operator, value, value2 };

  if (field === "playtime" || field === "releaseYear" || field === "rating") {
    if (operator === "between" && value2 != null) {
      cond.value = Number(value);
      cond.value2 = Number(value2);
    } else {
      cond.value = Number(value);
    }
  }

  return cond;
}

export async function loadFilters(): Promise<FilterFieldDto[]> {
  const fields = await fetchFilters();
  return fields.filter(f => isSupportedField(f.field));
}
