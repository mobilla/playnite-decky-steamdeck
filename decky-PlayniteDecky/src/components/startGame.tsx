import { Menu, MenuItem } from "@decky/ui";
import { fetchActions, GameDto } from "../backend/api";
import { openMenu } from "../overlays";
import { connection } from "../state/connection";
import * as controller from "../state/launch";

/** Starts a game, after a menu if Playnite offers more than one way to play it. */
export async function startGame(
  game: Pick<GameDto, "id" | "name">, target: EventTarget | null, isShown: () => boolean, started: () => void = () => {},
) {
  const pc = connection.get().profile?.id ?? null;
  const { actions, choiceOnPc } = await fetchActions(game.id);
  // The user may have gone back, or to another PC, while this one was answering.
  if (!isShown() || (connection.get().profile?.id ?? null) !== pc) return;
  const run = (index: number | null) => {
    void controller.play(game.id, game.name, index, pc);
    started();
  };
  if (choiceOnPc || actions.length <= 1) return run(choiceOnPc ? null : actions[0]?.index ?? null);
  openMenu(
    <Menu label={game.name}>
      {actions.map(action => <MenuItem key={action.index} onSelected={() => run(action.index)}>{action.name}</MenuItem>)}
    </Menu>,
    target ?? undefined,
  );
}
