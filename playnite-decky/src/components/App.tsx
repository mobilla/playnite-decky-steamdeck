import { useEffect, useState } from "react";
import ConnectionScreen from "./ConnectionScreen";
import LibraryGrid from "./LibraryGrid";
import { connectSavedProfile, getProfiles, Profile } from "../backend/api";

export default function App() {
  const [profile, setProfile] = useState<Profile | null>(null);
  const [profiles, setProfiles] = useState<Profile[]>([]);
  const [loading, setLoading] = useState(true);
  const [error, setError] = useState("");

  useEffect(() => {
    let current = true;
    async function restore() {
      try {
        const saved = await getProfiles();
        if (!current) return;
        setProfiles(saved);
        const active = saved.find(p => p.active);
        if (!active) return;
        const connected = await connectSavedProfile(active.id);
        if (current) setProfile(connected);
      } catch (error) {
        if (current) setError(error instanceof Error ? error.message : String(error));
      } finally {
        if (current) setLoading(false);
      }
    }
    void restore();
    return () => { current = false; };
  }, []);

  if (loading) return <p className="app" role="status">Checking saved connection…</p>;

  if (!profile) {
    return (
      <ConnectionScreen
        profiles={profiles}
        initialError={error}
        onConnected={(connected) => {
          setProfiles(previous => [connected, ...previous.filter(p => p.id !== connected.id).map(p => ({ ...p, active: false }))]);
          setError("");
          setProfile(connected);
        }}
      />
    );
  }

  return <LibraryGrid onChangeHost={() => setProfile(null)} />;
}
