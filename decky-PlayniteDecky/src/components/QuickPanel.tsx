import { useQuickAccessVisible } from "@decky/api";
import { ButtonItem, Navigation, PanelSection, PanelSectionRow } from "@decky/ui";
import { useEffect, useRef, useState } from "react";
import { GameDto, saveDiagnostics } from "../backend/api";
import { playtime } from "../format";
import { ROUTE } from "../route";
import { connection, refreshStatus, restoreConnection, setProfile, wake } from "../state/connection";
import * as controller from "../state/launch";
import { library, loadRecent, recent } from "../state/library";
import ConnectionScreen from "./ConnectionScreen";
import { errorMessage } from "./errorMessage";
import { statusText } from "./LaunchView";
import { confirmQuit, quitLabel } from "./quitGame";
import { startGame } from "./startGame";
import StreamingSection from "./StreamingSection";

export default function QuickPanel() {
  const { restored, profile, profiles, status, error, wakeable, waking } = connection.use();
  const session = controller.launch.use();
  const [changing, setChanging] = useState(false);
  const [starting, setStarting] = useState("");
  const [startError, setStartError] = useState("");
  const [report, setReport] = useState("");
  const { games } = recent.use();
  const visible = useQuickAccessVisible();
  const shown = useRef(visible);
  shown.current = visible;

  useEffect(() => {
    if (visible) void restoreConnection().then(refreshStatus);
  }, [visible]);

  const connected = Boolean(status);
  useEffect(() => {
    // Without this list the panel still does everything else.
    if (visible && connected) loadRecent().catch(() => {});
  }, [visible, connected, session.phase === "idle"]);

  if (!restored) return <PanelSection title="Checking the saved PC" spinner />;

  if (!profile || changing) {
    return (
      <>
        {profile && (
          <PanelSection>
            <PanelSectionRow>
              <ButtonItem layout="below" onClick={() => setChanging(false)}>Back</ButtonItem>
            </PanelSectionRow>
          </PanelSection>
        )}
        <ConnectionScreen profiles={profiles} initialError={error}
          onConnected={connected => { setProfile(connected); setChanging(false); }} />
      </>
    );
  }

  const openLibrary = () => {
    library.set({ openGameId: null });
    controller.hide();
    Navigation.Navigate(ROUTE);
    Navigation.CloseSideMenus();
  };
  const showPage = () => {
    Navigation.Navigate(ROUTE);
    Navigation.CloseSideMenus();
  };
  const start = async (game: GameDto, target: EventTarget | null) => {
    setStarting(game.id);
    setStartError("");
    try {
      await startGame(game, target, () => shown.current, showPage);
    } catch (error) {
      setStartError(errorMessage(error));
    } finally {
      setStarting("");
    }
  };
  const saveReport = () => {
    setReport("One moment…");
    saveDiagnostics().then(path => setReport(`Saved as ${path}`), error => setReport(errorMessage(error)));
  };
  const sunshine = status?.sunshine;
  const busy = session.phase === "launching" || session.phase === "streaming";

  return (
    <>
      <PanelSection>
        <PanelSectionRow>
          <ButtonItem layout="below" onClick={openLibrary}>Open library</ButtonItem>
        </PanelSectionRow>
      </PanelSection>

      {session.phase !== "idle" && (
        <PanelSection title={session.gameName}>
          <PanelSectionRow>
            <div className="pnd-note">{statusText(session, profile.name)}</div>
          </PanelSectionRow>
          {session.phase !== "failed" && session.error && (
            <PanelSectionRow><div role="alert" className="error">{session.error}</div></PanelSectionRow>
          )}
          {session.phase === "failed" && (
            <PanelSectionRow>
              <ButtonItem layout="below" onClick={() => void controller.retry()}>Try again</ButtonItem>
            </PanelSectionRow>
          )}
          {((session.phase === "preparing" && (session.session || session.requestId))
            || (session.phase === "detached" && session.session)) && (
            <PanelSectionRow>
              <ButtonItem layout="below" onClick={() => { Navigation.CloseSideMenus(); void controller.streamNow(); }}>
                {session.phase === "detached" ? "Resume stream" : "Stream now"}
              </ButtonItem>
            </PanelSectionRow>
          )}
          {controller.waitsForDisplay(session) && (
            <PanelSectionRow>
              <ButtonItem layout="below" onClick={() => void controller.streamNow()}>Start the game now</ButtonItem>
            </PanelSectionRow>
          )}
          {busy && (
            <PanelSectionRow>
              <ButtonItem layout="below" onClick={() => void controller.stopStreaming()}>Stop streaming</ButtonItem>
            </PanelSectionRow>
          )}
          {session.session?.runId && (session.phase === "streaming" || session.phase === "detached") && (
            <PanelSectionRow>
              <ButtonItem layout="below" onClick={() => confirmQuit(session.gameId, session.session!.runId!, session.gameName)}>
                {quitLabel(session, session.session.runId)}
              </ButtonItem>
            </PanelSectionRow>
          )}
          {session.phase !== "streaming" && (
            <PanelSectionRow>
              <ButtonItem layout="below" onClick={() => void controller.cancel()}>
                {session.phase === "preparing" || session.phase === "launching" ? "Cancel" : "Dismiss"}
              </ButtonItem>
            </PanelSectionRow>
          )}
        </PanelSection>
      )}

      {session.phase === "idle" && status && Boolean(games?.length) && (
        <PanelSection title="Continue playing">
          {games!.map(game => (
            <PanelSectionRow key={game.id}>
              <ButtonItem layout="below" disabled={Boolean(starting)} description={playtime(game.playtime)}
                onClick={event => void start(game, event.currentTarget)}>
                {game.name}
              </ButtonItem>
            </PanelSectionRow>
          ))}
          {startError && <PanelSectionRow><div role="alert" className="error">{startError}</div></PanelSectionRow>}
        </PanelSection>
      )}

      <PanelSection title="PC">
        <PanelSectionRow>
          <div>{profile.name}</div>
          <div className={error && !waking ? "error" : "pnd-note"}>
            {waking ? "Waking it. This can take a minute." : error || (status ? `Connected. Playnite ${status.playniteVersion}` : "Checking…")}
          </div>
          {status && (
            <div className="pnd-note">
              {profile.use_ssl ? "Encrypted connection." : "Not encrypted. Select \"Set up Windows\" in the extension's settings in Playnite."}
            </div>
          )}
          {sunshine && !(sunshine.configured && sunshine.reachable) && sunshine.message && (
            <div className="pnd-note">{sunshine.message}</div>
          )}
        </PanelSectionRow>
        {wakeable && !waking && (
          <PanelSectionRow>
            <ButtonItem layout="below" onClick={() => void wake()}>Wake PC</ButtonItem>
          </PanelSectionRow>
        )}
        {error && !waking && (
          <PanelSectionRow>
            <ButtonItem layout="below" onClick={() => void refreshStatus()}>Try again</ButtonItem>
          </PanelSectionRow>
        )}
        <PanelSectionRow>
          <ButtonItem layout="below" onClick={() => setChanging(true)}>Change PC</ButtonItem>
        </PanelSectionRow>
      </PanelSection>

      <StreamingSection pc={profile.name} busy={busy} />

      <PanelSection title="Troubleshooting">
        <PanelSectionRow>
          <ButtonItem layout="below" onClick={saveReport}>Save diagnostics</ButtonItem>
        </PanelSectionRow>
        {report && <PanelSectionRow><div className="pnd-note pnd-wrap" aria-live="polite">{report}</div></PanelSectionRow>}
      </PanelSection>
    </>
  );
}
