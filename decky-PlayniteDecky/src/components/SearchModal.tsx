import { ConfirmModal, TextField } from "@decky/ui";
import { useState } from "react";
import { library, setQuery } from "../state/library";
import Styled from "./Styled";

export default function SearchModal({ closeModal }: { closeModal?: () => void }) {
  const [text, setText] = useState(library.get().query);
  return (
    <ConfirmModal closeModal={closeModal} strTitle="Search games" strOKButtonText="Search"
      strMiddleButtonText={library.get().query ? "Clear search" : undefined}
      onOK={() => setQuery(text)}
      onMiddleButton={() => { setQuery(""); closeModal?.(); }}>
      <Styled className="pnd-modal">
        <TextField label="Name" focusOnMount value={text} onChange={event => setText(event.target.value)} />
      </Styled>
    </ConfirmModal>
  );
}
