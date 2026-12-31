import { useEffect, useState } from "react";
import { ButtonItem, PanelSection, PanelSectionRow, TextField, ToggleField } from "@decky/ui";
import {
  cancelPairing, checkPairing, connectSavedProfile, findHosts, getPairing, startPairing,
  FoundHost, Pairing, Profile,
} from "../backend/api";
import { errorMessage } from "./errorMessage";
import SavedPcs from "./SavedPcs";

interface ConnectionScreenProps {
  onConnected: (profile: Profile) => void;
  profiles: Profile[];
  initialError: string;
}

export default function ConnectionScreen({ onConnected, profiles, initialError }: ConnectionScreenProps) {
  const [host, setHost] = useState("");
  const [port, setPort] = useState("19821");
  const [advanced, setAdvanced] = useState(false);
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState(initialError);
  const [pairing, setPairing] = useState<Pairing>({ state: "none" });

  const run = async (action: () => Promise<void>) => {
    setBusy(true);
    setError("");
    try {
      await action();
    } catch (error) {
      setError(errorMessage(error));
    } finally {
      setBusy(false);
    }
  };

  const [found, setFound] = useState<FoundHost[]>([]);
  const [searching, setSearching] = useState(false);

  const search = async () => {
    setSearching(true);
    try {
      setFound(await findHosts());
    } catch (error) {
      setError(errorMessage(error));
    } finally {
      setSearching(false);
    }
  };

  const pair = (host: string, port: number) =>
    run(async () => setPairing(await startPairing(host, port)));

  useEffect(() => {
    void search();
  }, []);

  // Resume a pairing that was started before the panel was closed.
  useEffect(() => {
    void getPairing().then(setPairing).catch(error => setError(errorMessage(error)));
  }, []);

  useEffect(() => {
    if (pairing.state !== "pending") return;
    let current = true;
    let timer = 0;
    const poll = async () => {
      try {
        const next = await checkPairing();
        if (!current) return;
        setError("");
        if (next.state === "approved" && next.profile) return onConnected(next.profile);
        if (next.state !== "pending") {
          setPairing(next);
          if (next.state === "denied") setError("The PC declined the pairing.");
          if (next.state === "expired") setError("The pairing timed out. Try again.");
          return;
        }
      } catch (error) {
        if (current) setError(errorMessage(error));
      }
      if (current) timer = window.setTimeout(poll, 1500);
    };
    void poll();
    return () => {
      current = false;
      window.clearTimeout(timer);
    };
  }, [pairing.state]);

  const errorRow = error && (
    <PanelSectionRow>
      <div role="alert" className="error">{error}</div>
    </PanelSectionRow>
  );

  if (pairing.state === "pending") {
    return (
      <PanelSection title={`Pairing with ${pairing.host}`}>
        <PanelSectionRow>
          <div className="pairing-code">{pairing.code}</div>
          <div>If your PC shows this number, choose "Numbers match" there.</div>
        </PanelSectionRow>
        {errorRow}
        <PanelSectionRow>
          <ButtonItem layout="below" onClick={() => void cancelPairing().then(setPairing)}>Cancel</ButtonItem>
        </PanelSectionRow>
      </PanelSection>
    );
  }

  return (
    <>
      {profiles.length > 0 && (
        <SavedPcs profiles={profiles} busy={busy} onDeleted={() => setError("")}
          onConnect={profile => void (profile.secure
            ? run(async () => onConnected(await connectSavedProfile(profile.id)))
            : pair(profile.host, profile.port))} />
      )}
      <PanelSection title="PCs on this network" spinner={searching}>
        {found.map(pc => (
          <PanelSectionRow key={pc.host}>
            <ButtonItem layout="below" disabled={busy} description={pc.host}
              onClick={() => void pair(pc.host, pc.port)}>
              Pair with {pc.name}
            </ButtonItem>
          </PanelSectionRow>
        ))}
        {!searching && found.length === 0 && (
          <PanelSectionRow>
            <div>No PCs found. Check that Playnite is running and Set up Windows has been completed, or enter the address below.</div>
          </PanelSectionRow>
        )}
        {errorRow}
        <PanelSectionRow>
          <ButtonItem layout="below" disabled={searching || busy} onClick={() => void search()}>
            {searching ? "Searching…" : "Search again"}
          </ButtonItem>
        </PanelSectionRow>
      </PanelSection>
      <PanelSection title="Enter an address">
        <PanelSectionRow>
          <TextField label="PC IP address or name" value={host} onChange={event => setHost(event.target.value)} />
        </PanelSectionRow>
        <PanelSectionRow>
          <ButtonItem layout="below" disabled={busy || !host.trim()}
            onClick={() => void pair(host, Number(port))}>
            {busy ? "Connecting…" : "Pair"}
          </ButtonItem>
        </PanelSectionRow>
        <PanelSectionRow>
          <ToggleField label="Advanced" checked={advanced} onChange={setAdvanced} />
        </PanelSectionRow>
        {advanced && (
          <PanelSectionRow>
            <TextField label="Port" mustBeNumeric value={port} onChange={event => setPort(event.target.value)} />
          </PanelSectionRow>
        )}
      </PanelSection>
    </>
  );
}
