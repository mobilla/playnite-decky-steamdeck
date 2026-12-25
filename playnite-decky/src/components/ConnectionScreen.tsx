import { useState } from "react";
import { connectProfile, connectSavedProfile, Profile } from "../backend/api";

interface ConnectionScreenProps {
  onConnected: (profile: Profile) => void;
  profiles: Profile[];
  initialError: string;
}

export default function ConnectionScreen({ onConnected, profiles, initialError }: ConnectionScreenProps) {
  const [host, setHost] = useState("");
  const [port, setPort] = useState(19821);
  const [token, setToken] = useState("");
  const [useSsl, setUseSsl] = useState(false);
  const [name, setName] = useState("");
  const [loading, setLoading] = useState(false);
  const [error, setError] = useState(initialError);
  const [savedProfileId, setSavedProfileId] = useState(profiles.find(p => p.active)?.id ?? "");

  const testConnection = async () => {
    setLoading(true);
    setError("");
    try {
      const profile = savedProfileId
        ? await connectSavedProfile(savedProfileId)
        : await connectProfile(name, host, port, token, useSsl);
      onConnected(profile);
    } catch (error) {
      setError(error instanceof Error ? error.message : String(error));
    } finally {
      setLoading(false);
    }
  };

  return (
    <div className="app">
      <div className="header">
        <h1>Playnite Decky</h1>
      </div>
      <form className="card" onSubmit={(event) => {
        event.preventDefault();
        void testConnection();
      }}>
        <h2 style={{ fontSize: 16, marginBottom: 12 }}>Connect to Host</h2>
        {profiles.length > 0 && (
          <div className="filter-group">
            <label htmlFor="playnite-profile">Saved profiles</label>
            <select className="input" id="playnite-profile" value={savedProfileId}
              onChange={event => setSavedProfileId(event.target.value)} disabled={loading}>
              <option value="">Enter connection details</option>
              {profiles.map(profile => <option key={profile.id} value={profile.id}>{profile.name}</option>)}
            </select>
          </div>
        )}
        {!savedProfileId && (
          <fieldset disabled={loading}>
            <div className="filter-group">
              <label htmlFor="playnite-name">Profile Name</label>
              <input
                className="input"
                id="playnite-name"
                value={name}
                onChange={event => setName(event.target.value)}
                placeholder="My Playnite Host"
              />
            </div>
            <div className="filter-group">
              <label htmlFor="playnite-host">Host IP / Hostname</label>
              <input
                className="input"
                id="playnite-host"
                value={host}
                onChange={event => setHost(event.target.value)}
                required
                placeholder="192.168.1.100"
              />
            </div>
            <div className="filter-group">
              <label htmlFor="playnite-port">Port</label>
              <input
                className="input"
                id="playnite-port"
                type="number"
                min={1}
                max={65535}
                required
                value={port}
                onChange={event => setPort(Number(event.target.value))}
              />
            </div>
            <div className="filter-group">
              <label htmlFor="playnite-token">Bearer Token</label>
              <input
                className="input"
                id="playnite-token"
                type="password"
                required
                value={token}
                onChange={event => setToken(event.target.value)}
                placeholder="Enter token from Playnite plugin"
              />
            </div>
            <div className="filter-group">
              <label style={{ display: "flex", alignItems: "center", gap: 8 }}>
                <input
                  type="checkbox"
                  checked={useSsl}
                  onChange={event => setUseSsl(event.target.checked)}
                />
                Use HTTPS
              </label>
            </div>
          </fieldset>
        )}
        {error && (
          <div role="alert" style={{ color: "var(--error)", fontSize: 13, marginBottom: 12 }}>{error}</div>
        )}
        <button className="btn" type="submit" disabled={loading}>
          {loading ? "Connecting..." : "Connect"}
        </button>
      </form>
    </div>
  );
}
