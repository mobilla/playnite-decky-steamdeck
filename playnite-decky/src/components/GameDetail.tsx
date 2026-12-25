import { GameDto } from "../backend/api";

interface GameDetailProps {
  game: GameDto;
  onBack: () => void;
}

export default function GameDetail({ game, onBack }: GameDetailProps) {
  return (
    <div className="app">
      <div className="header">
        <button className="btn btn-secondary" onClick={onBack}>&larr; Back</button>
      </div>
      <article className="card">
        <h1>{game.name}</h1>
        <p>
          <span className={`status-badge status-${game.installStatus.toLowerCase()}`}>
            {game.installStatus === "None" ? "Not installed" : game.installStatus}
          </span>
          {game.favorite && " · Favorite"}
        </p>
        {game.description && <p className="game-description">{game.description}</p>}
        <dl className="game-metadata">
          {game.platforms.length > 0 && <><dt>Platforms</dt><dd>{game.platforms.join(", ")}</dd></>}
          {game.genres.length > 0 && <><dt>Genres</dt><dd>{game.genres.join(", ")}</dd></>}
          {game.playtime > 0 && <><dt>Playtime</dt><dd>{Math.round(game.playtime / 60)} min</dd></>}
          {game.rating != null && <><dt>User score</dt><dd>{game.rating}/100</dd></>}
          {game.releaseDate && <><dt>Released</dt><dd>{game.releaseDate}</dd></>}
          {game.source && <><dt>Source</dt><dd>{game.source}</dd></>}
          {game.developers.length > 0 && <><dt>Developers</dt><dd>{game.developers.join(", ")}</dd></>}
          {game.publishers.length > 0 && <><dt>Publishers</dt><dd>{game.publishers.join(", ")}</dd></>}
        </dl>
      </article>
    </div>
  );
}
