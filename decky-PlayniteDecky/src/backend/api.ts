import { callable } from "@decky/api";

export interface Profile {
  id: string;
  name: string;
  host: string;
  port: number;
  use_ssl: boolean;
  active: boolean;
}

export interface GameDto {
  id: string;
  name: string;
  platforms: string[];
  genres: string[];
  installStatus: string;
  description?: string | null;
  developers: string[];
  publishers: string[];
  favorite: boolean;
  playtime: number;
  rating?: number | null;
  source: string;
  releaseDate?: string | null;
  lastPlayed?: string | null;
  isCustom: boolean;
}

export interface FilterFieldDto {
  field: string;
  label: string;
  type: string;
  operators: string[];
  values?: string[];
}

export interface FilterConditionDto {
  field: string;
  operator: string;
  value?: any;
  value2?: any;
}

export interface FilterPresetDto {
  id: string;
  name: string;
  sortOrder: string;
  sortAscending: boolean;
  filters: FilterConditionDto[];
}

export interface LauncherDto {
  name: string;
  executable: string;
  arguments: string;
  workingDir: string;
  type: string;
}

interface LibraryQuery {
  page?: number;
  pageSize?: number;
  query?: string;
  filter?: string;
  presetId?: string;
}

interface LibraryPage {
  items: GameDto[];
  total: number;
  page: number;
  pageSize: number;
}

export const connectProfile = callable<
  [name: string, host: string, port: number, token: string, useSsl: boolean],
  Profile
>("connect_profile");
export interface Pairing {
  state: "none" | "pending" | "approved" | "denied" | "expired";
  code?: string;
  host?: string;
  profile?: Profile;
}

export interface FoundHost {
  name: string;
  host: string;
  port: number;
  use_ssl: boolean;
}

export const findHosts = callable<[], FoundHost[]>("find_hosts");
export const startPairing = callable<[host: string, port: number, useSsl: boolean], Pairing>("start_pairing");
export const getPairing = callable<[], Pairing>("get_pairing");
export const checkPairing = callable<[], Pairing>("check_pairing");
export const cancelPairing = callable<[], Pairing>("cancel_pairing");
export const connectSavedProfile = callable<[profileId: string], Profile>("connect_saved_profile");
export const getProfiles = callable<[], Profile[]>("get_profiles");
export const fetchLibrary = callable<[params: LibraryQuery], LibraryPage>("fetch_library");
export const fetchFilters = callable<[], FilterFieldDto[]>("fetch_filters");
export const fetchPresets = callable<[], FilterPresetDto[]>("fetch_presets");
