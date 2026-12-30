import { DialogButton, Focusable, Spinner } from "@decky/ui";
import { useEffect, useRef } from "react";
import { connection } from "../state/connection";
import * as controller from "../state/launch";
import { library } from "../state/library";
import Cover from "./Cover";
import { confirmQuit, quitLabel } from "./quitGame";

export function statusText(state: ReturnType<typeof controller.launch.get>, pc: string): string {
  const { phase, session, gameName } = state;
  if (phase === "failed") return state.error;
  if (session?.state === "waitingForStream" && !state.unreachable) {
    return phase === "detached"
      ? `${pc} is waiting for the stream before it opens ${gameName}`
      : "Starting the stream. The game opens once the PC has its virtual display.";
  }
  if (state.quitAsked && state.quitAsked === session?.runId && (phase === "streaming" || phase === "detached")) return `Waiting for ${gameName} to close`;
  if (phase === "streaming") return "Streaming with Moonlight";
  if (phase === "detached") return `Running on ${pc}, not streaming`;
  if (phase === "launching") return "Starting Moonlight";
  if (state.unreachable) return `Cannot reach ${pc}. Still trying.`;
  if (session?.state === "waitingForWindow") return "Waiting for its window";
  if (session?.state === "preparingStream") {
    return `Switching the stream to ${session.monitor?.displayName ?? "the game's monitor"}`;
  }
  return `Starting ${gameName} on ${pc}`;
}

export default function LaunchView() {
  const state = controller.launch.use();
  const { profile } = connection.use();
  const { results } = library.use();
  const primary = useRef<HTMLDivElement>(null);
  const { phase, session, requestId, gameId, gameName, error } = state;
  const game = results.items.find(item => item.id === gameId);
  const working = phase === "preparing" || phase === "launching";

  useEffect(() => {
    const timer = window.setTimeout(() => primary.current?.focus(), 50);
    return () => window.clearTimeout(timer);
  }, [phase, Boolean(session || requestId)]);

  return (
    <Focusable className="pnd-center pnd-launch" onCancelButton={controller.hide} onCancelActionDescription="Back">
      {game && <Cover game={game} className="pnd-launch-cover" />}
      <h1>{gameName}</h1>
      <p className={phase === "failed" ? "error" : ""} aria-live="polite">
        {working && <Spinner className="pnd-spinner" />}
        {statusText(state, profile?.name ?? "your PC")}
      </p>
      {phase !== "failed" && (error || session?.message) && <p className="pnd-note">{error || session?.message}</p>}
      <Focusable className="pnd-actions" flow-children="row">
        {phase === "preparing" && (session || requestId) && (
          <DialogButton ref={primary} onClick={() => void controller.streamNow()}>Stream now</DialogButton>
        )}
        {controller.waitsForDisplay(state) && (
          <DialogButton onClick={() => void controller.streamNow()}>Start the game now</DialogButton>
        )}
        {phase === "detached" && session && (
          <DialogButton ref={primary} onClick={() => void controller.streamNow()}>Resume stream</DialogButton>
        )}
        {phase === "streaming" && (
          <DialogButton ref={primary} onClick={() => void controller.stopStreaming()}>Stop streaming</DialogButton>
        )}
        {working && <DialogButton onClick={() => void controller.cancel()}>Cancel</DialogButton>}
        {phase === "failed" && gameId && (
          <DialogButton ref={primary} onClick={() => void controller.retry()}>Try again</DialogButton>
        )}
        {phase === "failed" && <DialogButton onClick={controller.dismiss}>Close</DialogButton>}
        {(phase === "detached" || phase === "streaming") && session?.runId && (
          <DialogButton onClick={() => confirmQuit(gameId, session.runId!, gameName)}>{quitLabel(state, session.runId)}</DialogButton>
        )}
        {!working && phase !== "failed" && <DialogButton onClick={controller.hide}>Back to library</DialogButton>}
        {phase === "detached" && <DialogButton onClick={() => void controller.cancel()}>Dismiss</DialogButton>}
      </Focusable>
    </Focusable>
  );
}
