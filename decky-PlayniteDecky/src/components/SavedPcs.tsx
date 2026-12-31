import { ConfirmModal, DialogButton, Focusable, PanelSection, PanelSectionRow } from "@decky/ui";
import { useState } from "react";
import { Profile } from "../backend/api";
import { openModal } from "../overlays";
import { removeProfile } from "../state/connection";
import { errorMessage } from "./errorMessage";

export default function SavedPcs({ profiles, busy, onConnect, onPair, onDeleted }: {
  profiles: Profile[]; busy: boolean; onConnect: (profile: Profile) => void; onPair: (profile: Profile) => void; onDeleted: () => void;
}) {
  const [error, setError] = useState("");

  const confirmDelete = ({ id, name }: Profile) => {
    setError("");
    openModal(
      <ConfirmModal strTitle={`Delete ${name}?`}
        strDescription="Its saved filters and game options on this Deck are deleted too. Nothing changes on the PC."
        strOKButtonText="Delete" bDestructiveWarning
        onOK={() => { removeProfile(id).then(onDeleted, error => setError(errorMessage(error))); }} />,
    );
  };

  return (
    <PanelSection title="Saved PCs">
      {profiles.map(profile => (
        <PanelSectionRow key={profile.id}>
          <Focusable className="pnd-saved-pc" flow-children="row">
            <DialogButton className="pnd-saved-connect" disabled={busy} onClick={() => profile.secure ? onConnect(profile) : onPair(profile)}>
              {profile.name}
              <span className="pnd-note">{profile.secure ? profile.host : `${profile.host} · Pair again`}</span>
            </DialogButton>
            {profile.secure && <DialogButton className="pnd-saved-action" disabled={busy} aria-label={`Pair with ${profile.name} again`}
              onClick={() => onPair(profile)}>Pair again</DialogButton>}
            <DialogButton className="pnd-saved-action" disabled={busy} aria-label={`Delete ${profile.name}`}
              onClick={() => confirmDelete(profile)}>
              Delete
            </DialogButton>
          </Focusable>
        </PanelSectionRow>
      ))}
      {error && <PanelSectionRow><div role="alert" className="error">{error}</div></PanelSectionRow>}
    </PanelSection>
  );
}
