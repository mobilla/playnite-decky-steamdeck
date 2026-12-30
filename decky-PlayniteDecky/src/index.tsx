import { definePlugin, routerHook } from "@decky/api";
import Page from "./components/Page";
import QuickPanel from "./components/QuickPanel";
import Styled from "./components/Styled";
import { ROUTE } from "./route";
import { clearImages } from "./covers";
import { closeOverlays } from "./overlays";
import { disposeMoonlight } from "./steam/moonlight";
import { onResume } from "./steam/resume";
import { restoreConnection } from "./state/connection";
import { dispose, resumed } from "./state/launch";

export default definePlugin(() => {
  routerHook.addRoute(ROUTE, Page, { exact: true });
  const stopWatchingResume = onResume(() => void resumed());
  // Also picks up a stream left over from before a reload, without waiting for the panel to be opened.
  void restoreConnection();
  return {
    name: "Playnite Decky",
    titleView: <>Playnite Decky</>,
    content: <Styled className="pnd-panel"><QuickPanel /></Styled>,
    icon: <span aria-hidden="true">▶</span>,
    onDismount() {
      routerHook.removeRoute(ROUTE);
      stopWatchingResume();
      closeOverlays();
      dispose();
      disposeMoonlight();
      clearImages();
    },
  };
});
