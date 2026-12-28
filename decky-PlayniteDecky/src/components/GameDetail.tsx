import { ButtonItem, Field, Focusable, PanelSection, PanelSectionRow } from "@decky/ui";
import { GameDto } from "../backend/api";

interface GameDetailProps {
  game: GameDto;
  onBack: () => void;
}

export default function GameDetail({ game, onBack }: GameDetailProps) {
  const metadata: [string, string][] = [
    ["Status", game.installStatus === "None" ? "Not installed" : game.installStatus],
    ["Favorite", game.favorite ? "Yes" : ""],
    ["Platforms", game.platforms.join(", ")],
    ["Genres", game.genres.join(", ")],
    ["Playtime", game.playtime > 0 ? `${Math.round(game.playtime / 60)} min` : ""],
    ["User score", game.rating != null ? `${game.rating}/100` : ""],
    ["Released", game.releaseDate ?? ""],
    ["Source", game.source],
    ["Developers", game.developers.join(", ")],
    ["Publishers", game.publishers.join(", ")],
  ];

  // Rows are focusable so the controller can scroll through them.
  return (
    <Focusable onCancelButton={onBack}>
      <PanelSection title={game.name}>
        <PanelSectionRow>
          <ButtonItem layout="below" onClick={onBack}>Back to library</ButtonItem>
        </PanelSectionRow>
        {game.description && (
          <PanelSectionRow>
            <Field focusable childrenLayout="below">
              <div className="game-description">{game.description}</div>
            </Field>
          </PanelSectionRow>
        )}
        {metadata.filter(([, value]) => value).map(([label, value]) => (
          <PanelSectionRow key={label}>
            <Field focusable label={label} childrenLayout="below">{value}</Field>
          </PanelSectionRow>
        ))}
      </PanelSection>
    </Focusable>
  );
}
