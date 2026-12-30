import { useEffect, useRef, useState } from "react";
import { GameDto } from "../backend/api";
import { useImage } from "../covers";

export type Watch = (element: Element, changed: (near: boolean) => void) => () => void;

/** One observer per scrolling list, reporting which covers are close enough to be worth loading. */
export function createWatcher(root: Element): { watch: Watch; disconnect: () => void } {
  const listeners = new Map<Element, (near: boolean) => void>();
  const observer = new IntersectionObserver(
    entries => entries.forEach(entry => listeners.get(entry.target)?.(entry.isIntersecting)),
    { root, rootMargin: "600px 0px" },
  );
  return {
    watch(element, changed) {
      listeners.set(element, changed);
      observer.observe(element);
      return () => {
        listeners.delete(element);
        observer.unobserve(element);
      };
    },
    disconnect: () => observer.disconnect(),
  };
}

export default function Cover({ game, watch, className = "" }: { game: GameDto; watch?: Watch | null; className?: string }) {
  const element = useRef<HTMLDivElement>(null);
  // Without a watcher (outside the grid) the cover is always wanted.
  const [near, setNear] = useState(watch === undefined);
  const url = useImage(game.id, "cover", game.coverId, 320, near);

  useEffect(() => {
    if (watch && element.current) return watch(element.current, setNear);
  }, [watch]);

  return (
    <div ref={element} className={`pnd-cover ${className}`}>
      {url ? <img src={url} alt="" /> : <span className="pnd-cover-name">{game.name}</span>}
    </div>
  );
}
