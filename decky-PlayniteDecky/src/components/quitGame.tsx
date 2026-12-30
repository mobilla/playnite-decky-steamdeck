import { ConfirmModal } from "@decky/ui";
import { openModal } from "../overlays";
import * as controller from "../state/launch";

export const quitLabel = (state: ReturnType<typeof controller.launch.get>, runId: string) =>
  state.quitAsked === runId ? "Force quit" : "Quit game";

/** The first time the game is only asked, so that it can save. Force is offered once it had that chance. */
export function confirmQuit(gameId: string, runId: string, name: string) {
  const force = controller.launch.get().quitAsked === runId;
  openModal(
    <ConfirmModal strTitle={force ? `Force ${name} to quit?` : `Quit ${name}?`}
      strDescription={force
        ? "The PC ends the game at once. Anything that is not saved is lost."
        : "The PC asks the game to close. Save first if the game does not do that by itself."}
      strOKButtonText={force ? "Force quit" : "Quit game"} bDestructiveWarning={force}
      onOK={() => void controller.quit(gameId, runId, force)} />,
  );
}
