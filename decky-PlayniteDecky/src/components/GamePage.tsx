import { DialogButton, Focusable, Spinner } from "@decky/ui";
import { useEffect, useRef, useState } from "react";
import { fetchGame, GameDto, installGame } from "../backend/api";
import { useImage } from "../covers";
import { isInstalled, playtime } from "../format";
import { openModal } from "../overlays";
import * as controller from "../state/launch";
import { library, updateGame } from "../state/library";
import Cover from "./Cover";
import { errorMessage } from "./errorMessage";
import GameOptionsModal from "./GameOptionsModal";
import { confirmQuit, quitLabel } from "./quitGame";
import { startGame } from "./startGame";

const close = () => library.set({ openGameId: null });
const date = (value?: string | null) => value ? new Date(value).toLocaleDateString() : "";

export default function GamePage({ gameId }: { gameId: string }) {
  const listed = library.use().results.items.find(item => item.id === gameId);
  const [detail, setDetail] = useState<GameDto | null>(null);
  const [error, setError] = useState("");
  const [busy, setBusy] = useState(false);
  const [attempt, setAttempt] = useState(0);
  const [awaitingInstall, setAwaitingInstall] = useState(false);
  const session = controller.launch.use();
  const primary = useRef<HTMLDivElement>(null);
  const game = detail ?? listed;
  const shown = useRef(true);
  useEffect(() => {
    shown.current = true;
    return () => { shown.current = false; };
  }, []);
  const background = useImage(gameId, "background", game?.backgroundId ?? null, 1280, true);

  useEffect(() => {
    let current = true;
    setError("");
    fetchGame(gameId).then(
      value => {
        if (!current) return;
        setDetail(value);
        updateGame(value);
      },
      error => { if (current) setError(errorMessage(error)); },
    );
    return () => { current = false; };
  }, [gameId, attempt]);

  // The PC says nothing by itself when an installation or a game has ended.
  const isChanging = detail?.installStatus === "Installing" || detail?.installStatus === "Running" || awaitingInstall;
  useEffect(() => {
    if (!isChanging) return;
    const timer = window.setTimeout(() => setAttempt(attempt + 1), 4000);
    return () => window.clearTimeout(timer);
  }, [isChanging, detail, attempt, error]);

  const installed = game ? isInstalled(game) : false;
  useEffect(() => {
    if (!awaitingInstall) return;
    if (installed) return setAwaitingInstall(false);
    // Nothing tells that the user has closed the store's window on the PC, so offer it again.
    const timer = window.setTimeout(() => setAwaitingInstall(false), 60000);
    return () => window.clearTimeout(timer);
  }, [awaitingInstall, installed]);
  useEffect(() => {
    const timer = window.setTimeout(() => primary.current?.focus(), 50);
    return () => window.clearTimeout(timer);
  }, [Boolean(game), installed]);

  const active = session.phase !== "idle" && session.phase !== "failed" && session.gameId === gameId;

  const start = async (target: EventTarget | null) => {
    if (active) return controller.show();
    if (!game || busy) return;
    setBusy(true);
    setError("");
    try {
      await startGame(game, target, () => shown.current);
    } catch (error) {
      if (shown.current) setError(errorMessage(error));
    } finally {
      if (shown.current) setBusy(false);
    }
  };

  const install = async () => {
    setBusy(true);
    setError("");
    try {
      await installGame(gameId);
      if (shown.current) setAwaitingInstall(true);
    } catch (error) {
      if (shown.current) setError(errorMessage(error));
    } finally {
      if (shown.current) setBusy(false);
    }
  };
  const isInstalling = game?.installStatus === "Installing";
  const runId = active
    ? (session.phase === "detached" || session.phase === "streaming") && session.session?.runId
    : detail?.installStatus === "Running" && detail.runId;

  const facts = game && [
    ["Playtime", playtime(game.playtime)],
    ["Last played", date(game.lastPlayed)],
    ["Released", game.releaseDate?.match(/\d{4}/)?.[0]],
    ["Platform", game.platforms.join(", ")],
    ["Genre", game.genres.join(", ")],
    ["Developer", game.developers.join(", ")],
    ["Status", game.completionStatus],
    ["User score", game.rating != null ? `${game.rating} of 100` : ""],
  ].filter(([, value]) => value);

  return (
    <Focusable className="pnd-game" onCancelButton={close} onCancelActionDescription="Back">
      {background && <img className="pnd-game-background" src={background} alt="" />}
      <div className="pnd-game-content">
        {game && <Cover game={game} className="pnd-game-cover" />}
        <div className="pnd-game-text">
          <h1>{game?.name ?? "Loading"}</h1>
          <Focusable className="pnd-actions" flow-children="row">
            {game && (installed || active) && (
              <DialogButton ref={primary} className="pnd-play" disabled={busy} onClick={event => void start(event.currentTarget)}>
                {!active ? "Play" : session.phase === "detached" ? "Resume stream" : "Show progress"}
              </DialogButton>
            )}
            {game && runId && (
              <DialogButton onClick={() => confirmQuit(gameId, runId, game.name)}>{quitLabel(session, runId)}</DialogButton>
            )}
            {game && !installed && !active && !isInstalling && !awaitingInstall && (
              <DialogButton ref={primary} disabled={busy} onClick={() => void install()}>Install on PC</DialogButton>
            )}
            {(!game || ((isInstalling || awaitingInstall) && !installed)) && <DialogButton ref={primary} onClick={close}>Back</DialogButton>}
            {game && installed && (
              <DialogButton onClick={() => openModal(<GameOptionsModal gameId={gameId} name={game.name} />)}>Options</DialogButton>
            )}
            {error && !detail && <DialogButton onClick={() => setAttempt(attempt + 1)}>Try again</DialogButton>}
          </Focusable>
          {game && !installed && (
            <p className="pnd-warning">
              {isInstalling ? "Installing on your PC."
                : awaitingInstall ? "Asked Playnite to install it. Some stores show a window on the PC that has to be confirmed there."
                  : "Not installed on your PC."}
            </p>
          )}
          {error && <p role="alert" className="error">{error}</p>}
          <dl className="pnd-facts">
            {facts?.map(([label, value]) => <div key={label as string}><dt>{label}</dt><dd>{value}</dd></div>)}
          </dl>
          {!detail && !error && <Spinner className="pnd-spinner" />}
          {/* One focus stop per paragraph, so a long description scrolls with the D-pad. */}
          {detail?.description?.split(/\n+/).filter(text => text.trim()).map((text, index) => (
            <Focusable key={index} className="pnd-paragraph" noFocusRing onActivate={() => {}}>{text}</Focusable>
          ))}
        </div>
      </div>
    </Focusable>
  );
}
