import { ScreenMode, StreamSettings } from "./backend/api";

// The choices for a stream, shared by the settings for all games and those of one game.

export const RESOLUTIONS = [
  [1280, 720], [1280, 800], [1920, 1080], [1920, 1200], [2560, 1080], [2560, 1440], [2560, 1600], [3440, 1440], [3840, 2160],
];
export const REFRESH_RATES = [30, 60, 90, 100, 120, 144];
const BITRATES = [0, 5, 10, 15, 20, 30, 40, 50, 60, 80, 100, 150].map(mbps => mbps * 1000);
const MOONLIGHT = "Moonlight's own setting";

interface Choice {
  id: string;
  label: string;
  patch: Partial<StreamSettings>;
}

export interface StreamField {
  label: string;
  /** What this choice sets. Resetting it leaves every other one alone. */
  keys: (keyof StreamSettings)[];
  advanced: boolean;
  choices: Choice[];
  /** How a value that is not among the choices is shown. */
  describe: (settings: StreamSettings) => string;
}

function field<K extends keyof StreamSettings>(
  label: string, key: K, values: [StreamSettings[K], string][], advanced = true,
  describe: (value: StreamSettings[K]) => string = String,
): StreamField {
  return {
    label, keys: [key], advanced, describe: settings => describe(settings[key]),
    // An empty id stands for "same as other games".
    choices: values.map(([value, label]) => ({ id: String(value) || "default", label, patch: { [key]: value } })),
  };
}

export const STREAM_FIELDS: StreamField[] = [
  {
    label: "Resolution", keys: ["width", "height"], advanced: false, describe: ({ width, height }) => `${width} × ${height}`,
    choices: RESOLUTIONS.map(([width, height]) => ({ id: `${width}x${height}`, label: `${width} × ${height}`, patch: { width, height } })),
  },
  field("Refresh rate", "fps", REFRESH_RATES.map(fps => [fps, `${fps} Hz`]), false, fps => `${fps} Hz`),
  field("HDR", "hdr", [[null, MOONLIGHT], [true, "On"], [false, "Off"]]),
  field("Bitrate", "bitrate", BITRATES.map(kbps => [kbps, kbps ? `${kbps / 1000} Mbps` : "Automatic"]), true,
    kbps => `${kbps / 1000} Mbps`),
  field("Audio", "audio", [["", MOONLIGHT], ["stereo", "Stereo"], ["5.1-surround", "5.1 surround"], ["7.1-surround", "7.1 surround"]]),
  field("Sound on the PC", "audioOnPc", [[null, MOONLIGHT], [true, "Also play on the PC"], [false, "Only on the Deck"]]),
  field<"screenMode">("PC screen mode", "screenMode",
    [["resize", "Match the Deck"], ["leave", "Leave the PC's screen alone"], ["virtual", "Virtual display (Apollo)"]]),
];

export const HDR_NOTE =
  "HDR needs an HDR screen, such as the Deck OLED or an HDR TV, and an HDR display or Apollo's virtual display on the PC.";

export const SCREEN_MODE_NOTES: Record<ScreenMode, string> = {
  resize: "The game's monitor switches to the resolution and refresh rate chosen here, and back afterwards, so the picture is "
    + "not scaled. The monitor must have that mode, and Sunshine's or Apollo's display device options must be on.",
  leave: "The PC's monitor stays as it is. The picture is scaled to the resolution chosen here, so it can look softer or have "
    + "black bars. Works with Sunshine or Apollo.",
  virtual: "Apollo, a variant of Sunshine that you install instead of it, adds a screen just for the stream at exactly the "
    + "chosen resolution, so the picture is not scaled and your monitors are not changed. The game starts after the stream does. When the stream ends that "
    + "screen disappears, so the game may move to a real monitor.",
};

export const idOf = (field: StreamField, settings: StreamSettings) =>
  field.choices.find(choice => field.keys.every(key => choice.patch[key] === settings[key]))?.id ?? "custom";

export const labelOf = (field: StreamField, settings: StreamSettings) =>
  field.choices.find(choice => choice.id === idOf(field, settings))?.label ?? field.describe(settings);

/** The options of a dropdown, including a current value that is not one of the usual ones. */
export function optionsFor(field: StreamField, settings: StreamSettings) {
  const options = field.choices.map(choice => ({ data: choice.id, label: choice.label }));
  return idOf(field, settings) === "custom" ? [...options, { data: "custom", label: field.describe(settings) }] : options;
}

export const hasOwn = (field: StreamField, own: Partial<StreamSettings>) => field.keys.some(key => own[key] !== undefined);

/** A game's own settings after picking `id` for one field. An empty id goes back to the shared setting. */
export function withChoice(own: Partial<StreamSettings>, field: StreamField, id: string): Partial<StreamSettings> {
  const choice = field.choices.find(other => other.id === id);
  if (id && !choice) return own;
  const next = { ...own };
  field.keys.forEach(key => delete next[key]);
  return { ...next, ...choice?.patch };
}

export const moonlightMissing = (path: string) => path
  ? `Moonlight was not found at ${path}. Choose it again, or go back to the Flatpak, under Streaming and Advanced.`
  : "Moonlight is not installed. Install it from Discover in desktop mode, then pair it with your PC.";
