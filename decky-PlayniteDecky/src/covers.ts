import { useEffect, useState } from "react";
import { fetchImage } from "./backend/api";

const MAX_CACHED = 240;
const MAX_ACTIVE = 4;

interface Job {
  key: string;
  epoch: number;
  load: () => Promise<string>;
  listeners: Set<(url: string) => void>;
}

// Map keeps insertion order, which makes it the least-recently-used list.
const cache = new Map<string, string>();
const jobs = new Map<string, Job>();
let queue: Job[] = [];
let active = 0;
// Which PC the images belong to, and a count of how often the cache has been emptied.
let scope = "";
let epoch = 0;

function remember(key: string, url: string) {
  cache.delete(key);
  cache.set(key, url);
  if (cache.size > MAX_CACHED) cache.delete(cache.keys().next().value as string);
}

function pump() {
  while (active < MAX_ACTIVE && queue.length) {
    const job = queue.shift()!;
    active += 1;
    job.load()
      .then(url => {
        // Asked for before the cache was emptied, possibly from another PC.
        if (job.epoch !== epoch) return;
        remember(job.key, url);
        job.listeners.forEach(listener => listener(url));
      })
      // A failed cover keeps the placeholder and is asked for again when it next scrolls into view.
      .catch(() => job.listeners.forEach(listener => listener("")))
      .finally(() => {
        active -= 1;
        if (jobs.get(job.key) === job) jobs.delete(job.key);
        pump();
      });
  }
}

/** Returns a function that drops the request again, if it has not started. */
function request(key: string, load: () => Promise<string>, listener: (url: string) => void): () => void {
  let job = jobs.get(key);
  if (!job) {
    job = { key, epoch, load, listeners: new Set() };
    jobs.set(key, job);
    queue.push(job);
  }
  const wanted = job;
  wanted.listeners.add(listener);
  pump();
  return () => {
    wanted.listeners.delete(listener);
    if (!wanted.listeners.size && queue.includes(wanted)) {
      queue = queue.filter(other => other !== wanted);
      jobs.delete(key);
    }
  };
}

export function setImageScope(profileId: string) {
  if (profileId === scope) return;
  scope = profileId;
  clearImages();
}

export function clearImages() {
  epoch += 1;
  queue = [];
  jobs.clear();
  cache.clear();
}

export function useImage(gameId: string, kind: "cover" | "background", imageId: string | null, width: number, wanted: boolean): string {
  const key = imageId ? `${scope}|${epoch}|${gameId}|${kind}|${imageId}|${width}` : "";
  const [loaded, setLoaded] = useState({ key: "", url: "" });
  useEffect(() => {
    if (!wanted || !key) {
      // Off-screen covers give up their memory; the cache above still holds recent ones.
      setLoaded(previous => previous.key ? { key: "", url: "" } : previous);
      return;
    }
    const cached = cache.get(key);
    if (cached !== undefined) {
      remember(key, cached);
      setLoaded({ key, url: cached });
      return;
    }
    return request(key, () => fetchImage(gameId, kind, imageId!, width), url => setLoaded({ key, url }));
  }, [key, wanted]);
  return loaded.key === key ? loaded.url : "";
}
