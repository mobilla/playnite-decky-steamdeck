import { Focusable } from "@decky/ui";
import { useRef } from "react";
import { activeFilters } from "../format";
import * as store from "../state/library";

/** Everything that is switched on, each of which can be switched off by itself. */
export default function ActiveFilters({ onFocus, onRemoved, onEmpty }: {
  onFocus?: () => void;
  onRemoved?: () => void;
  /** The last one is gone, so the focus needs another place. */
  onEmpty: () => void;
}) {
  const state = store.library.use();
  const row = useRef<HTMLDivElement>(null);
  const active = activeFilters(store.criteriaFor(state), state.fields, state.sorts);
  if (!active.length) return null;

  const remove = (key: string, index: number) => {
    store.turnOff(key);
    onRemoved?.();
    // The focused one disappears, so its neighbour takes over.
    window.setTimeout(() => {
      const left = row.current?.querySelectorAll<HTMLElement>(".pnd-active");
      if (left?.length) left[Math.min(index, left.length - 1)].focus();
      else onEmpty();
    }, 50);
  };

  return (
    <div className="pnd-actives">
      <Focusable ref={row} className="pnd-active-row" flow-children="row" aria-label="Active filters">
        {active.map(({ key, label }, index) => (
          <Focusable key={key} noFocusRing role="button" aria-label={`Turn off ${label}`} className="pnd-active"
            onFocus={onFocus} onGamepadFocus={onFocus}
            onActivate={() => remove(key, index)} onOKActionDescription="Turn off">
            {label}<span className="pnd-active-x" aria-hidden="true">✕</span>
          </Focusable>
        ))}
      </Focusable>
    </div>
  );
}
