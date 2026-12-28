import deckyPlugin from "@decky/rollup";
import { readFile } from "node:fs/promises";

export default deckyPlugin({
  plugins: [
    {
      name: "inline-styles",
      async load(id) {
        if (!id.replaceAll("\\", "/").endsWith("/src/styles.css")) return null;
        return `export default ${JSON.stringify(await readFile(id, "utf8"))};`;
      },
    },
  ],
});
