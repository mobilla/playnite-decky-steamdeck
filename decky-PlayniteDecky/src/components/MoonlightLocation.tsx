import { openFilePicker } from "@decky/api";
import { ButtonItem, PanelSectionRow } from "@decky/ui";
import { useState } from "react";
import { changeMoonlightPath, connection } from "../state/connection";
import { errorMessage } from "./errorMessage";

const HOME = "/home/deck";
// FileSelectionType.FILE: the package declares the enum but does not export it.
const FILE = 0 as Parameters<typeof openFilePicker>[0];

export default function MoonlightLocation() {
  const { moonlight } = connection.use();
  const [error, setError] = useState("");
  if (!moonlight) return null;

  const use = (path: string) => {
    setError("");
    changeMoonlightPath(path).catch(error => setError(errorMessage(error)));
  };
  const choose = async () => {
    const folder = moonlight.path.slice(0, moonlight.path.lastIndexOf("/")) || HOME;
    let path: string;
    try {
      // No filter: an AppImage and a program without an extension must both be listed.
      ({ path } = await openFilePicker(FILE, folder, true, true));
    } catch {
      // Closing the picker rejects too.
      return;
    }
    use(path);
  };

  return (
    <>
      <PanelSectionRow>
        <div>Moonlight's location</div>
        <div className="pnd-note pnd-wrap">{moonlight.path || "Flatpak from Discover"}</div>
      </PanelSectionRow>
      <PanelSectionRow>
        <ButtonItem layout="below" onClick={() => void choose()}>Choose a file</ButtonItem>
      </PanelSectionRow>
      {moonlight.path && (
        <PanelSectionRow>
          <ButtonItem layout="below" onClick={() => use("")}>Use the Flatpak</ButtonItem>
        </PanelSectionRow>
      )}
      {error && <PanelSectionRow><div role="alert" className="error">{error}</div></PanelSectionRow>}
    </>
  );
}
