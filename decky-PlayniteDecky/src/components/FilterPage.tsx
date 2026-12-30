import { ConfirmModal, DialogButton, Focusable, GamepadButton, GamepadEvent, TextField } from "@decky/ui";
import { ReactNode, useEffect, useMemo, useRef, useState } from "react";
import { Criteria, FilterField } from "../backend/api";
import {
  boolLabel, choicesFor, directionLabel, fieldLabel, hasBool, MatchMode, matchModes, MODE_LABELS, NUMBER_PRESETS, numberSummary,
  range, selection, selectionSummary, sortLabel, withBool, withRange, withSelection,
} from "../format";
import { openModal } from "../overlays";
import * as store from "../state/library";
import ActiveFilters from "./ActiveFilters";
import { errorMessage } from "./errorMessage";

/** Lists longer than this get a search box, and start with the most common values. */
const LONG_LIST = 40;
/** Hundreds of rows make the Deck's focus handling slow, and nobody scrolls through them. */
const MOST_ROWS = 120;

interface PaneProps {
  criteria: Criteria;
  change: (patch: Partial<Criteria>) => void;
}

function Choice({ checked, single, count, children, onChange }: {
  checked: boolean; single?: boolean; count?: number; children: ReactNode; onChange: () => void;
}) {
  return (
    <Focusable noFocusRing role={single ? "radio" : "checkbox"} aria-checked={checked} onActivate={onChange}
      onOKActionDescription={checked && !single ? "Remove" : "Choose"} className={`pnd-choice${checked ? " pnd-choice-on" : ""}`}>
      <span className={`pnd-mark${single ? " pnd-mark-round" : ""}`} aria-hidden="true">{checked && !single ? "✓" : ""}</span>
      <span className="pnd-choice-label">{children}</span>
      {count !== undefined && <span className="pnd-choice-count">{count}</span>}
    </Focusable>
  );
}

function Pills<T extends string | boolean>({ label, options, value, onChange }: {
  label: string; options: { value: T; label: string }[]; value: T; onChange: (value: T) => void;
}) {
  return (
    <Focusable className="pnd-pills" flow-children="row" role="radiogroup" aria-label={label}>
      {options.map(option => (
        <Focusable key={String(option.value)} noFocusRing role="radio" aria-checked={option.value === value}
          className={`pnd-pill${option.value === value ? " pnd-pill-on" : ""}`} onActivate={() => onChange(option.value)}>
          {option.label}
        </Focusable>
      ))}
    </Focusable>
  );
}

function SortPane({ criteria, change, hasPreset }: PaneProps & { hasPreset: boolean }) {
  const { sorts } = store.library.use();
  const choose = (sort: string) => change({ sort, sortAscending: ["", "Name", "CompletionStatus"].includes(sort) });
  return (
    <>
      {criteria.sort && (
        <Pills label="Order" value={criteria.sortAscending} onChange={sortAscending => change({ sortAscending })}
          options={[true, false].map(value => ({ value, label: directionLabel(criteria.sort, value) }))} />
      )}
      <Focusable className="pnd-choices" flow-children="grid">
        <Choice single checked={!criteria.sort} onChange={() => choose("")}>{hasPreset ? "The preset's order" : "Default (name)"}</Choice>
        {sorts.map(sort => (
          <Choice key={sort.id} single checked={criteria.sort === sort.id} onChange={() => choose(sort.id)}>{sort.label}</Choice>
        ))}
      </Focusable>
    </>
  );
}

function ShowPane({ criteria, change, fields }: PaneProps & { fields: FilterField[] }) {
  return (
    <Focusable className="pnd-choices" flow-children="grid">
      <Choice checked={criteria.installed} onChange={() => change({ installed: !criteria.installed })}>Installed only</Choice>
      {fields.map(field => {
        const on = hasBool(criteria.conditions, field.field);
        return (
          <Choice key={field.field} checked={on}
            onChange={() => change({ conditions: withBool(criteria.conditions, field.field, !on) })}>
            {boolLabel(field)}
          </Choice>
        );
      })}
    </Focusable>
  );
}

function ValuesPane({ criteria, change, field, counted }: PaneProps & { field: FilterField; counted: boolean }) {
  const { mode: savedMode, values } = selection(criteria.conditions, field);
  // Without a value there is no condition that could hold the mode.
  const [emptyMode, setEmptyMode] = useState(savedMode);
  const mode = values.length ? savedMode : emptyMode;
  const [search, setSearch] = useState("");
  // Fixed while the list is open, so that rows do not move away from under the focus.
  const [first] = useState(values);
  const choices = useMemo(() => choicesFor(field, first, LONG_LIST), [field, first]);
  const set = (nextMode: MatchMode, next: string[]) => {
    setEmptyMode(nextMode);
    change({ conditions: withSelection(criteria.conditions, field, nextMode, next) });
  };
  const found = choices.filter(choice => choice.value.toLowerCase().includes(search.trim().toLowerCase()));
  const modes = matchModes(field);

  return (
    <>
      {modes.length > 1 && (
        <Pills label="Show games with" value={mode} onChange={next => set(next, values)}
          options={modes.map(value => ({ value, label: MODE_LABELS[value] }))} />
      )}
      {choices.length > LONG_LIST && (
        <TextField label={`Find in ${choices.length} choices`} value={search} onChange={event => setSearch(event.target.value)} />
      )}
      <Focusable className="pnd-choices" flow-children="grid">
        {found.slice(0, MOST_ROWS).map(({ value, count }) => (
          <Choice key={value} checked={values.includes(value)} count={counted ? count : undefined}
            onChange={() => set(mode, values.includes(value) ? values.filter(other => other !== value) : [...values, value])}>
            {value}
          </Choice>
        ))}
      </Focusable>
      {!found.length && <p className="pnd-note">Nothing here matches “{search.trim()}”.</p>}
      {found.length > MOST_ROWS && (
        <p className="pnd-note">Showing the {MOST_ROWS} most common of {found.length}. Use the search box for the others.</p>
      )}
    </>
  );
}

function NumberPane({ criteria, change, field }: PaneProps & { field: FilterField }) {
  const current = range(criteria.conditions, field.field);
  // What is typed is kept as it is: "1." must not turn into "1" halfway.
  const [typed, setTyped] = useState(current);
  const set = (next: [string, string]) => {
    setTyped(next);
    change({ conditions: withRange(criteria.conditions, field.field, ...next) });
  };
  const presets = [{ label: "Any", range: ["", ""] as [string, string] }, ...(NUMBER_PRESETS[field.field] ?? [])];
  return (
    <>
      <Focusable className="pnd-choices" flow-children="grid">
        {presets.map(preset => (
          <Choice key={preset.label} single checked={preset.range.join() === current.join()} onChange={() => set(preset.range)}>
            {preset.label}
          </Choice>
        ))}
      </Focusable>
      <p className="pnd-note">Or set your own limits</p>
      <Focusable className="pnd-range" flow-children="row">
        {(["From", "To"] as const).map((label, end) => (
          <TextField key={label} label={label} mustBeNumeric value={typed[end]}
            onChange={event => set(end ? [typed[0], event.target.value] : [event.target.value, typed[1]])} />
        ))}
      </Focusable>
    </>
  );
}

function SavePane({ criteria }: { criteria: Criteria }) {
  const state = store.library.use();
  const saved = store.savedFor(state);
  const presetId = store.presetIdFor(state);
  const presetIsGone = Boolean(presetId && state.presets && !state.presets.some(preset => preset.id === presetId));
  const [name, setName] = useState(saved?.name ?? "");
  const [error, setError] = useState("");
  const [busy, setBusy] = useState(false);
  const shown = useRef(true);
  useEffect(() => {
    shown.current = true;
    return () => { shown.current = false; };
  }, []);

  const save = async (id?: string, basedOn: string | null = presetId || null) => {
    if (!name.trim()) return setError("Give the filter a name first.");
    setBusy(true);
    setError("");
    try {
      await store.storeFilter({ ...criteria, id, name: name.trim(), presetId: basedOn });
      if (shown.current) store.closeFilters();
    } catch (error) {
      setError(errorMessage(error));
      setBusy(false);
    }
  };

  const remove = () => {
    openModal(
      <ConfirmModal strTitle={`Delete “${saved!.name}”?`} strDescription="This removes the filter from this Deck. No games change."
        strOKButtonText="Delete" bDestructiveWarning
        onOK={() => { store.removeFilter(saved!.id).then(store.closeFilters, error => setError(errorMessage(error))); }} />,
    );
  };

  return (
    <>
      <p className="pnd-note">A saved filter becomes a tab in the library on this Deck. Playnite does not change.</p>
      <TextField label="Filter name" value={name} onChange={event => { setName(event.target.value); setError(""); }} />
      <Focusable className="pnd-actions" flow-children="row">
        {saved && presetIsGone && (
          <DialogButton disabled={busy} onClick={() => void save(saved.id, null)}>Remove the missing preset</DialogButton>
        )}
        {saved && !presetIsGone && <DialogButton disabled={busy} onClick={() => void save(saved.id)}>Save changes</DialogButton>}
        {!presetIsGone && <DialogButton disabled={busy} onClick={() => void save()}>{saved ? "Save as new" : "Save as tab"}</DialogButton>}
        {saved && <DialogButton disabled={busy} onClick={remove}>Delete filter</DialogButton>}
      </Focusable>
      {error && <p role="alert" className="error">{error}</p>}
    </>
  );
}

interface Section {
  id: string;
  label: string;
  /** What is chosen, or empty. */
  summary: string;
  clear?: Partial<Criteria>;
  body: ReactNode;
}

const holdsFocus = (element: HTMLElement | null) =>
  Boolean(element && (element.contains(element.ownerDocument.activeElement) || element.querySelector(".gpfocus")));

export default function FilterPage() {
  const state = store.library.use();
  const { fields, presets, results, sorts, tabId } = state;
  const criteria = store.criteriaFor(state);
  const saved = store.savedFor(state);
  const presetId = store.presetIdFor(state);
  const preset = presets?.find(other => other.id === presetId);
  const problem = store.tabProblem(state);
  const [active, setActive] = useState("show");
  // Raised to build the panes anew, with the values that are in effect.
  const [cleared, setCleared] = useState(0);
  // What X clears: the row of the list that has the focus, or the open section from within it. Nothing elsewhere.
  const [targetId, setTargetId] = useState("");
  const pane = useRef<HTMLDivElement>(null);
  const list = useRef<HTMLDivElement>(null);
  const enterPane = useRef(false);

  const change = (patch: Partial<Criteria>) => store.changeCriteria({ ...store.criteriaFor(store.library.get()), ...patch });
  const props = { criteria, change };
  const without = (field: FilterField) => ({ conditions: criteria.conditions.filter(other => other.field !== field.field) });
  const bools = fields.filter(field => field.type === "bool");
  const shown = [criteria.installed && "Installed", ...bools.map(field => hasBool(criteria.conditions, field.field) && fieldLabel(field))];

  const sections: Section[] = [
    {
      id: "show", label: "Show", summary: shown.filter(Boolean).join(", "),
      clear: { installed: false, conditions: criteria.conditions.filter(other => !bools.some(field => field.field === other.field)) },
      body: <ShowPane {...props} fields={bools} />,
    },
    {
      id: "sort", label: "Sort by", summary: criteria.sort ? sortLabel(sorts, criteria.sort, criteria.sortAscending) : "",
      clear: { sort: "", sortAscending: true },
      body: <SortPane {...props} hasPreset={Boolean(presetId)} />,
    },
    ...fields.filter(field => field.type === "enum" && field.field !== "installStatus").map((field): Section => ({
      id: field.field, label: fieldLabel(field), summary: selectionSummary(criteria.conditions, field), clear: without(field),
      // The counts are for the whole library, so on top of a preset they would be wrong.
      body: <ValuesPane {...props} field={field} counted={!presetId} />,
    })).filter(section => section.summary || fields.find(field => field.field === section.id)?.values?.length),
    ...fields.filter(field => field.type === "number").map((field): Section => ({
      id: field.field, label: fieldLabel(field), summary: numberSummary(criteria.conditions, field.field), clear: without(field),
      body: <NumberPane {...props} field={field} />,
    })),
    { id: "save", label: saved ? "Edit this tab" : "Save as a tab", summary: "", body: <SavePane criteria={criteria} /> },
  ];
  const section = sections.find(other => other.id === active) ?? sections[0];
  const target = sections.find(other => other.id === targetId);

  const open = (id: string) => {
    enterPane.current = true;
    setActive(id);
    setTargetId(id);
    // Also when it was open already.
    window.setTimeout(focusPane, 50);
  };
  const focusPane = () => {
    if (!enterPane.current) return;
    enterPane.current = false;
    const first = pane.current?.querySelector<HTMLElement>(".pnd-choice-on")
      ?? pane.current?.querySelector<HTMLElement>(".pnd-choice, input, button");
    first?.focus();
  };
  const focusList = () => list.current?.querySelector<HTMLElement>(".pnd-section-on")?.focus();

  useEffect(() => {
    const timer = window.setTimeout(focusList, 50);
    return () => window.clearTimeout(timer);
  }, []);

  const clear = (patch: Partial<Criteria>) => {
    enterPane.current = holdsFocus(pane.current);
    change(patch);
    setCleared(cleared + 1);
    // The focused row is replaced by a new one.
    window.setTimeout(focusPane, 50);
  };
  const back = () => holdsFocus(pane.current) ? focusList() : store.closeFilters();
  const onButton = (event: GamepadEvent) => {
    const step = event.detail.button === GamepadButton.BUMPER_LEFT ? -1 : event.detail.button === GamepadButton.BUMPER_RIGHT ? 1 : 0;
    if (step) open(sections[(sections.indexOf(section) + step + sections.length) % sections.length].id);
  };
  const isEmpty = !criteria.installed && !criteria.conditions.length && !criteria.sort;
  const games = `${results.total} ${results.total === 1 ? "game" : "games"}`;
  const title = store.tabs(state).find(tab => tab.id === tabId)?.title;

  return (
    <Focusable className="pnd-filter" onButtonDown={onButton} onCancelButton={back} onCancelActionDescription="Back"
      onOptionsButton={store.closeFilters} onOptionsActionDescription="Show games"
      onSecondaryButton={() => { if (target?.summary && target.clear) clear(target.clear); }}
      onSecondaryActionDescription={target?.summary ? target.id === "sort" ? "Default order" : `Clear ${target.label.toLowerCase()}` : undefined}
      actionDescriptionMap={{ [GamepadButton.BUMPER_LEFT]: "Previous", [GamepadButton.BUMPER_RIGHT]: "Next" }}>
      <div className="pnd-filter-head" onFocus={() => setTargetId("")}>
        <div className="pnd-filter-title">
          <h1>{title ? `Filter “${title}”` : "Filter and sort"}</h1>
          <div className="pnd-note">
            {problem || (saved && preset ? `Adds to the Playnite preset “${preset.name}”`
              : preset ? "Adds to this Playnite preset, on this Deck only" : "Changes apply right away")}
          </div>
        </div>
        <Focusable className="pnd-actions" flow-children="row">
          <DialogButton disabled={isEmpty} onClick={() => clear(store.EMPTY_CRITERIA)}>Clear all</DialogButton>
          <DialogButton onClick={store.closeFilters}>
            <span aria-live="polite">{problem ? "Back" : results.error ? "Show games" : store.isPending(state) ? "Counting…" : `Show ${games}`}</span>
          </DialogButton>
        </Focusable>
      </div>
      <ActiveFilters onFocus={() => setTargetId("")} onRemoved={() => setCleared(count => count + 1)} onEmpty={focusList} />
      <Focusable className="pnd-filter-body" flow-children="row">
        <Focusable ref={list} className="pnd-sections" flow-children="column">
          {sections.map(other => (
            <Focusable key={other.id} noFocusRing onActivate={() => open(other.id)} onOKActionDescription="Open"
              onFocus={() => setTargetId(other.id)} onGamepadFocus={() => setTargetId(other.id)}
              aria-current={other.id === section.id} className={`pnd-section${other.id === section.id ? " pnd-section-on" : ""}`}>
              <span>{other.label}</span>
              <span className="pnd-section-value">{other.summary}</span>
            </Focusable>
          ))}
        </Focusable>
        <div ref={pane} className="pnd-pane" onFocus={() => setTargetId(section.id)}>
          <h2>{section.label}</h2>
          <Focusable key={`${section.id} ${cleared}`} className="pnd-pane-body" flow-children="column">{section.body}</Focusable>
        </div>
      </Focusable>
    </Focusable>
  );
}
