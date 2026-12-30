import { DialogButton, Focusable, Navigation, Spinner } from "@decky/ui";
import { useEffect } from "react";
import { closeOverlays } from "../overlays";
import { connection, refreshStatus, restoreConnection, wake } from "../state/connection";
import { launch } from "../state/launch";
import { closeFilters, library } from "../state/library";
import FilterPage from "./FilterPage";
import GamePage from "./GamePage";
import LaunchView from "./LaunchView";
import LibraryPage from "./LibraryPage";
import Styled from "./Styled";

const back = () => Navigation.NavigateBack();

export default function Page() {
  useEffect(() => () => { closeOverlays(); closeFilters(); }, []);
  return <Styled className="pnd pnd-page"><View /></Styled>;
}

function View() {
  const { restored, profile, status, error, wakeable, waking } = connection.use();
  const { visible } = launch.use();
  const { openGameId, filtering } = library.use();

  useEffect(() => {
    void restoreConnection().then(refreshStatus);
  }, []);

  if (visible) return <LaunchView />;
  if (profile && status) {
    if (openGameId) return <GamePage key={openGameId} gameId={openGameId} />;
    return filtering ? <FilterPage /> : <LibraryPage />;
  }

  const checking = !restored || waking || Boolean(profile && !error);
  return (
    <Focusable className="pnd-center" onCancelButton={back} onCancelActionDescription="Back">
      {checking ? <p><Spinner className="pnd-spinner" />{waking ? `Waking ${profile?.name}. This can take a minute.` : `Connecting to ${profile?.name ?? "your PC"}`}</p> : (
        <>
          <h1>{profile ? `Cannot use ${profile.name}` : "No PC connected"}</h1>
          <p>{profile ? error : "Open the Quick Access menu and choose Playnite Decky to connect to your PC."}</p>
          <Focusable className="pnd-actions" flow-children="row">
            {wakeable && <DialogButton onClick={() => void wake()}>Wake PC</DialogButton>}
            {profile && <DialogButton onClick={() => void refreshStatus()}>Try again</DialogButton>}
            <DialogButton onClick={back}>Back</DialogButton>
          </Focusable>
        </>
      )}
    </Focusable>
  );
}
