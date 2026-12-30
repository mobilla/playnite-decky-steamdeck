import { DialogButton, DropdownItem, ModalRoot, Spinner, ToggleField } from "@decky/ui";
import { useEffect, useRef, useState } from "react";
import {
  chooseWindow, fetchWindows, GameWindows, getGameSettings, getStreamSettings, setGameSettings, StreamSettings,
} from "../backend/api";
import { connection } from "../state/connection";
import { createSaver } from "../state/saver";
import {
  HDR_NOTE, hasOwn, idOf, labelOf, optionsFor, SCREEN_MODE_NOTES, STREAM_FIELDS, StreamField, withChoice,
} from "../streamOptions";
import { errorMessage } from "./errorMessage";
import Styled from "./Styled";

type Own = Partial<StreamSettings>;

export default function GameOptionsModal({ gameId, name, closeModal }: { gameId: string; name: string; closeModal?: () => void }) {
  const [shared, setShared] = useState<StreamSettings | null>(null);
  const [own, setOwn] = useState<Own | null>(null);
  const [windows, setWindows] = useState<GameWindows | null>(null);
  const [advanced, setAdvanced] = useState(false);
  const [error, setError] = useState("");
  const save = useRef<ReturnType<typeof createSaver<Own>> | null>(null);
  const choices = useRef(0);
  const choosing = useRef<Promise<void>>(Promise.resolve());
  const failed = (error: unknown) => setError(errorMessage(error));

  useEffect(() => {
    let current = true;
    // Saving can take longer than it takes to select another PC.
    const profileId = connection.get().profile?.id ?? null;
    const keep = <T,>(set: (value: T) => void) => (value: T) => { if (current) set(value); };
    getStreamSettings().then(keep(setShared), keep(failed));
    getGameSettings(gameId).then(keep((loaded: Own) => {
      save.current = createSaver(loaded, value => setGameSettings(gameId, Object.keys(value).length ? value : null, profileId), setOwn);
      setOwn(loaded);
      setAdvanced(STREAM_FIELDS.some(field => field.advanced && hasOwn(field, loaded)));
    }), keep(failed));
    fetchWindows(gameId).then(keep(setWindows), keep(failed));
    return () => { current = false; };
  }, [gameId]);

  const change = (next: (current: Own) => Own) => {
    setError("");
    save.current?.(next).catch(failed);
  };
  const choose = (program: string) => {
    setError("");
    // One after the other, since the PC takes longer for some than for others. Only the last one counts.
    const choice = ++choices.current;
    const isLast = () => choice === choices.current;
    choosing.current = choosing.current
      .then(() => isLast() ? chooseWindow(gameId, program || null) : null)
      .then(result => { if (result && isLast()) setWindows(result); }, error => { if (isLast()) failed(error); });
  };
  const reset = () => {
    change(() => ({}));
    if (windows?.chosen) choose("");
  };

  const programs = windows ? windows.windows.map(({ program, title }) => ({ data: program, label: title ? `${title} (${program})` : program })) : [];
  if (windows?.chosen && !programs.some(option => option.data.toLowerCase() === windows.chosen!.toLowerCase())) {
    programs.push({ data: windows.chosen, label: windows.chosen });
  }
  const chosen = programs.find(option => option.data.toLowerCase() === windows?.chosen?.toLowerCase())?.data ?? "";

  const dropdown = (field: StreamField) => {
    const merged = { ...shared!, ...own };
    const isOwn = hasOwn(field, own!);
    return (
      <DropdownItem key={field.label} label={field.label} selectedOption={isOwn ? idOf(field, merged) : ""}
        rgOptions={[
          { data: "", label: `Same as other games (${labelOf(field, shared!)})` },
          ...optionsFor(field, isOwn ? merged : shared!),
        ]}
        onChange={option => change(current => withChoice(current, field, option.data))} />
    );
  };

  return (
    <ModalRoot closeModal={closeModal} onCancel={closeModal}>
      <Styled className="pnd-modal">
        <h2>{name}</h2>
        {(!shared || !own || !windows) && !error ? <Spinner className="pnd-spinner" /> : (
          <>
            {shared && own && (
              <>
                {STREAM_FIELDS.filter(field => !field.advanced).map(dropdown)}
                <ToggleField label="Advanced" checked={advanced} onChange={setAdvanced} />
                {advanced && STREAM_FIELDS.filter(field => field.advanced).map(field => (
                  <div key={field.label}>
                    {dropdown(field)}
                    {field.keys[0] === "hdr" && <p className="pnd-note">{HDR_NOTE}</p>}
                    {field.keys[0] === "screenMode" && (
                      <p className="pnd-note">{SCREEN_MODE_NOTES[own.screenMode ?? shared.screenMode]}</p>
                    )}
                  </div>
                ))}
                <p className="pnd-note">These apply from the next start.</p>
              </>
            )}
            {windows && (
              <>
                <DropdownItem label="Game window" selectedOption={chosen}
                  rgOptions={[{ data: "", label: "Find it automatically" }, ...programs]}
                  onChange={option => choose(option.data)} />
                <p className="pnd-note">
                  {windows.isRunning
                    ? "If a launcher covers the game, choose the game's own window. It comes to the front now and at every start."
                    : "If a launcher covers this game, start the game, then come back here to choose its own window."}
                </p>
              </>
            )}
          </>
        )}
        {error && <p role="alert" className="error">{error}</p>}
        <DialogButton disabled={!(own && Object.keys(own).length) && !windows?.chosen} onClick={reset}>Reset to defaults</DialogButton>
        <DialogButton onClick={closeModal}>Done</DialogButton>
      </Styled>
    </ModalRoot>
  );
}
