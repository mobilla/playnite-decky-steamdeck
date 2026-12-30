import { Condition, Criteria, FilterField, GameDto, SortOption } from "./backend/api";

export const isInstalled = (game: GameDto) => game.installStatus === "Installed" || game.installStatus === "Running";

export function playtime(seconds: number): string {
  if (seconds < 60) return "Not played";
  if (seconds < 3600) return `${Math.round(seconds / 60)} minutes played`;
  const hours = seconds / 3600;
  return `${hours < 10 ? Math.round(hours * 10) / 10 : Math.round(hours)} hours played`;
}

const DATE_SORTS = ["RecentActivity", "Added", "ReleaseDate"];
const TEXT_SORTS = ["Name", "CompletionStatus"];

export function directionLabel(sort: string, ascending: boolean): string {
  if (DATE_SORTS.includes(sort)) return ascending ? "Oldest first" : "Newest first";
  if (TEXT_SORTS.includes(sort)) return ascending ? "A to Z" : "Z to A";
  return ascending ? "Lowest first" : "Highest first";
}

export function sortLabel(sorts: SortOption[], sort: string, ascending: boolean): string {
  const label = sorts.find(option => option.id === sort)?.label ?? sort.replace(/([a-z])([A-Z])/g, "$1 $2");
  const direction = directionLabel(sort, ascending);
  return label ? `${label}, ${direction.startsWith("A ") || direction.startsWith("Z ") ? direction : direction.toLowerCase()}` : "";
}

export function fieldLabel(field: FilterField): string {
  if (field.field === "playtime") return "Playtime in hours";
  const label = field.label.replace(/\s*\(.*\)$/, "");
  return label.charAt(0) + label.slice(1).toLowerCase();
}

export const boolLabel = (field: FilterField) =>
  field.field === "favorite" ? "Favorites only" : `${fieldLabel(field)} games only`;

export type MatchMode = "any" | "all" | "none";

const MODE_OPERATORS: Record<MatchMode, string[]> = { any: ["any", "eq"], all: ["all"], none: ["not_any", "neq"] };
export const MODE_LABELS: Record<MatchMode, string> = { any: "Any of these", all: "All of these", none: "None of these" };

export function matchModes(field: FilterField): MatchMode[] {
  return (["any", "all", "none"] as MatchMode[]).filter(mode => MODE_OPERATORS[mode].some(op => field.operators.includes(op)));
}

export function selection(conditions: Condition[], field: FilterField): { mode: MatchMode; values: string[] } {
  const condition = conditions.find(other => other.field === field.field);
  if (!condition) return { mode: matchModes(field)[0] ?? "any", values: [] };
  const mode = (Object.keys(MODE_OPERATORS) as MatchMode[]).find(key => MODE_OPERATORS[key].includes(condition.operator)) ?? "any";
  return { mode, values: Array.isArray(condition.value) ? condition.value : [String(condition.value)] };
}

const plural = (values: string[]) => values.length > 2 ? `${values.slice(0, 2).join(", ")} +${values.length - 2}` : values.join(", ");

export function selectionSummary(conditions: Condition[], field: FilterField): string {
  const { mode, values } = selection(conditions, field);
  return values.length ? `${mode === "none" ? "Not " : mode === "all" && values.length > 1 ? "All of " : ""}${plural(values)}` : "";
}

export interface Choice {
  value: string;
  count?: number;
}

/** What can be chosen: `first` on top, then by name. Lists longer than `long` have the most common values first. */
export function choicesFor(field: FilterField, first: string[], long: number): Choice[] {
  const counts = new Map((field.values ?? []).map((value, index) => [value, field.counts?.[index]]));
  const others = [...counts.keys()].filter(value => !first.includes(value));
  if (others.length > long) others.sort((a, b) => (counts.get(b) ?? 0) - (counts.get(a) ?? 0));
  return [...first, ...others].map(value => ({ value, count: counts.get(value) }));
}

const without = (conditions: Condition[], field: string) => conditions.filter(condition => condition.field !== field);

export function withSelection(conditions: Condition[], field: FilterField, mode: MatchMode, values: string[]): Condition[] {
  const operator = MODE_OPERATORS[mode].find(op => field.operators.includes(op));
  const rest = without(conditions, field.field);
  return values.length && operator ? [...rest, { field: field.field, operator, value: values }] : rest;
}

export function withBool(conditions: Condition[], field: string, on: boolean): Condition[] {
  const rest = without(conditions, field);
  return on ? [...rest, { field, operator: "eq", value: true }] : rest;
}

export const hasBool = (conditions: Condition[], field: string) =>
  conditions.some(condition => condition.field === field && String(condition.value) === "true");

const unit = (field: string) => field === "playtime" ? 3600 : 1;

/** The two ends of a numeric range as the user sees them: playtime in hours, not seconds. */
export function range(conditions: Condition[], field: string): [string, string] {
  const condition = conditions.find(other => other.field === field);
  if (!condition) return ["", ""];
  const shown = (value: unknown) => String(Math.round(Number(value) / unit(field) * 100) / 100);
  if (condition.operator === "between") return [shown(condition.value), shown(condition.value2)];
  if (condition.operator === "lte" || condition.operator === "lt") return ["", shown(condition.value)];
  if (condition.operator === "eq") return [shown(condition.value), shown(condition.value)];
  return [shown(condition.value), ""];
}

export function withRange(conditions: Condition[], field: string, from: string, to: string): Condition[] {
  const rest = without(conditions, field);
  const read = (text: string) => text.trim() === "" || !Number.isFinite(Number(text)) ? null : Number(text) * unit(field);
  let low = read(from);
  let high = read(to);
  if (low !== null && high !== null && low > high) [low, high] = [high, low];
  if (low !== null && high !== null) return [...rest, { field, operator: "between", value: low, value2: high }];
  if (low !== null) return [...rest, { field, operator: "gte", value: low }];
  if (high !== null) return [...rest, { field, operator: "lte", value: high }];
  return rest;
}

const between = (label: string, from: string, to: string) => ({ label, range: [from, to] as [string, string] });
/** The usual ranges, so that nobody has to type. Playtime is in hours. */
export const NUMBER_PRESETS: Record<string, { label: string; range: [string, string] }[]> = {
  playtime: [
    between("Not played", "0", "0"), between("Up to 2 hours", "", "2"), between("2 to 10 hours", "2", "10"),
    between("10 to 50 hours", "10", "50"), between("50 hours or more", "50", ""),
  ],
  releaseYear: [
    between("2020 and later", "2020", ""), between("2010 to 2019", "2010", "2019"), between("2000 to 2009", "2000", "2009"),
    between("1990 to 1999", "1990", "1999"), between("Before 1990", "", "1989"),
  ],
  rating: [between("90 and up", "90", ""), between("75 and up", "75", ""), between("50 and up", "50", ""), between("Below 50", "", "49")],
};

export function numberSummary(conditions: Condition[], field: string): string {
  const [from, to] = range(conditions, field);
  if (!from && !to) return "";
  const preset = NUMBER_PRESETS[field]?.find(other => other.range[0] === from && other.range[1] === to);
  return preset?.label ?? (from && to ? `${from} to ${to}` : from ? `From ${from}` : `Up to ${to}`);
}

export interface ActiveFilter {
  key: string;
  label: string;
  /** The criteria without this one. */
  rest: Criteria;
}

/** Everything that differs from the default, one entry per chosen value, such as "Genres: RPG". */
export function activeFilters(criteria: Criteria, fields: FilterField[], sorts: SortOption[]): ActiveFilter[] {
  const active: ActiveFilter[] = [];
  // Not the position: that changes when another one is turned off. Only identical ones need telling apart.
  const add = (key: string, label: string, rest: Criteria) => {
    const same = active.filter(other => other.key.startsWith(key)).length;
    active.push({ key: same ? `${key} ${same}` : key, label, rest });
  };
  if (criteria.sort) {
    add("sort", `Sort: ${sortLabel(sorts, criteria.sort, criteria.sortAscending)}`, { ...criteria, sort: "", sortAscending: true });
  }
  if (criteria.installed) add("installed", "Installed", { ...criteria, installed: false });
  for (const condition of criteria.conditions) {
    const field = fields.find(other => other.field === condition.field);
    const name = field ? fieldLabel(field) : condition.field;
    const others = criteria.conditions.filter(other => other !== condition);
    const keyFor = (value?: unknown) => JSON.stringify([condition.field, condition.operator, value]);
    if (Array.isArray(condition.value) && condition.value.length) {
      const values = condition.value;
      const not = MODE_OPERATORS.none.includes(condition.operator) ? "not " : "";
      for (const value of values) {
        const left = values.filter(other => other !== value);
        add(keyFor(value), `${name}: ${not}${value}`, {
          ...criteria,
          conditions: left.length ? criteria.conditions.map(other => other === condition ? { ...condition, value: left } : other) : others,
        });
      }
    } else {
      const summary = !field || field.type === "bool" ? ""
        : field.type === "number" ? numberSummary([condition], field.field) : selectionSummary([condition], field);
      add(keyFor(), summary ? `${name}: ${summary}` : name, { ...criteria, conditions: others });
    }
  }
  return active;
}

export function filterCount(criteria: Criteria): number {
  return criteria.conditions.length + (criteria.installed ? 1 : 0);
}
