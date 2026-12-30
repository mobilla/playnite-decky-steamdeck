import { ButtonItem, DropdownItem, Navigation, PanelSection, PanelSectionRow, ToggleField } from "@decky/ui";
import { useEffect, useState } from "react";
import { changeStreamSettings, connection, loadStreamSettings } from "../state/connection";
import * as controller from "../state/launch";
import { HDR_NOTE, idOf, moonlightMissing, optionsFor, SCREEN_MODE_NOTES, STREAM_FIELDS, StreamField } from "../streamOptions";
import { errorMessage } from "./errorMessage";
import MoonlightLocation from "./MoonlightLocation";

/** The settings for all games, and Moonlight itself. */
export default function StreamingSection({ pc, busy }: { pc: string; busy: boolean }) {
  const { profile, moonlight, stream } = connection.use();
  const [advanced, setAdvanced] = useState(false);
  const [error, setError] = useState("");

  // The screen mode is kept per PC.
  useEffect(() => {
    setError("");
    loadStreamSettings().catch(error => setError(errorMessage(error)));
  }, [profile?.id]);

  const dropdown = (field: StreamField) => stream && (
    <PanelSectionRow key={field.label}>
      <DropdownItem label={field.label} selectedOption={idOf(field, stream)} rgOptions={optionsFor(field, stream)}
        onChange={option => {
          const choice = field.choices.find(other => other.id === option.data);
          if (!choice) return;
          setError("");
          changeStreamSettings(choice.patch).catch(error => setError(errorMessage(error)));
        }} />
    </PanelSectionRow>
  );
  const note = (text: string) => <PanelSectionRow><div className="pnd-note">{text}</div></PanelSectionRow>;

  return (
    <PanelSection title="Streaming">
      {STREAM_FIELDS.filter(field => !field.advanced).map(dropdown)}
      {error && <PanelSectionRow><div role="alert" className="error">{error}</div></PanelSectionRow>}
      <PanelSectionRow>
        {moonlight && !moonlight.installed ? (
          <div className="error pnd-wrap">{moonlightMissing(moonlight.path)}</div>
        ) : moonlight?.paired === false ? (
          <div className="error">Moonlight is not paired with {pc}. Open Moonlight, choose your PC and enter the PIN in Sunshine or Apollo.</div>
        ) : (
          <div className="pnd-note">Applies to the next game you start, except for games with their own options.</div>
        )}
      </PanelSectionRow>
      {/* The advanced settings explain the screen mode themselves. */}
      {!advanced && stream?.screenMode === "resize" && note("The game's monitor switches too, if it supports this and Sunshine's display device options are on.")}
      <PanelSectionRow>
        <ToggleField label="Advanced" checked={advanced} onChange={setAdvanced} />
      </PanelSectionRow>
      {advanced && (
        <>
          {STREAM_FIELDS.filter(field => field.advanced).map(field => (
            <div key={field.label}>
              {dropdown(field)}
              {field.keys[0] === "hdr" && note(HDR_NOTE)}
              {field.keys[0] === "screenMode" && stream && note(SCREEN_MODE_NOTES[stream.screenMode])}
            </div>
          ))}
          <MoonlightLocation />
        </>
      )}
      {moonlight?.installed && (
        <PanelSectionRow>
          <ButtonItem layout="below" disabled={busy}
            onClick={() => { Navigation.CloseSideMenus(); void controller.openMoonlight(); }}>
            Open Moonlight
          </ButtonItem>
        </PanelSectionRow>
      )}
    </PanelSection>
  );
}
