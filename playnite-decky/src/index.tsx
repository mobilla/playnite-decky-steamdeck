import { definePlugin } from "@decky/api";
import App from "./components/App";
import styles from "./styles.css";

export default definePlugin(() => ({
  name: "Playnite Decky",
  titleView: <>Playnite Decky</>,
  content: (
    <div className="playnite-decky">
      <style>{styles}</style>
      <App />
    </div>
  ),
  icon: <span aria-hidden="true">▶</span>,
}));
