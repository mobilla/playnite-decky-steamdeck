import asyncio
import json
import logging
import socket
import time
from ipaddress import IPv6Address, ip_address
from pathlib import Path
from tempfile import NamedTemporaryFile
from typing import Optional, Dict, Any, List
from uuid import uuid4

import aiohttp

logger = logging.getLogger("playnite_decky.backend")

# Matches DiscoveryResponder in the Playnite extension.
DISCOVERY_PORT = 19821
DISCOVERY_PROBE = b"playnite-decky:discover:1"


def discover_hosts(timeout: float = 1.5, target: str = "255.255.255.255") -> List[Dict[str, Any]]:
    """Broadcasts on the local network and collects the PCs that answer. Routers do not forward it."""
    hosts: Dict[str, Dict[str, Any]] = {}
    with socket.socket(socket.AF_INET, socket.SOCK_DGRAM) as sock:
        sock.setsockopt(socket.SOL_SOCKET, socket.SO_BROADCAST, 1)
        # Sent twice because a single broadcast is easily lost on Wi-Fi.
        for _ in range(2):
            sock.sendto(DISCOVERY_PROBE, (target, DISCOVERY_PORT))
        deadline = time.monotonic() + timeout
        while (remaining := deadline - time.monotonic()) > 0:
            sock.settimeout(remaining)
            try:
                data, (address, _) = sock.recvfrom(1024)
            except TimeoutError:
                break
            host = _parse_discovery_reply(data, address)
            if host:
                hosts[address] = host
    return sorted(hosts.values(), key=lambda host: host["name"].lower())


def _parse_discovery_reply(data: bytes, address: str) -> Optional[Dict[str, Any]]:
    if not ip_address(address).is_private:
        return None
    try:
        reply = json.loads(data.decode("utf-8"))
        name, port, use_ssl = reply["name"], reply["port"], reply["useSsl"]
        if reply["service"] != "playnite-decky":
            return None
    except (UnicodeDecodeError, ValueError, KeyError, TypeError):
        return None
    if not isinstance(name, str) or type(port) is not int or not 1 <= port <= 65535 or type(use_ssl) is not bool:
        return None
    return {"name": name[:40] or address, "host": address, "port": port, "use_ssl": use_ssl}


class Profile:
    def __init__(self, id: str, name: str, host: str, port: int, token: str, use_ssl: bool = False):
        self.id = id
        self.name = name
        self.host = host
        self.port = port
        self.token = token
        self.use_ssl = use_ssl
        scheme = "https" if use_ssl else "http"
        if ":" in host:
            address = host[1:-1] if host.startswith("[") and host.endswith("]") else host
            authority = f"[{IPv6Address(address)}]"
        elif host and all(char.isalnum() or char in ".-_" for char in host):
            authority = host
        else:
            raise ValueError("Enter an IP address or hostname without a URL or port")
        self.base_url = f"{scheme}://{authority}:{port}/api/v1"

    def headers(self) -> Dict[str, str]:
        return {"Authorization": f"Bearer {self.token}", "Content-Type": "application/json"}


class PlayniteBackend:
    def __init__(self, runtime_dir: str):
        self.runtime_dir = Path(runtime_dir)
        self.runtime_dir.mkdir(parents=True, exist_ok=True)
        self.profiles_file = self.runtime_dir / "profiles.json"
        self.profiles: Dict[str, Profile] = {}
        self.active_profile_id: Optional[str] = None
        # Held here so pairing survives the Decky panel being closed and reopened.
        self.pairing: Optional[Dict[str, Any]] = None
        self._pairing_lock = asyncio.Lock()
        self._load_profiles()

    def _load_profiles(self):
        if self.profiles_file.exists():
            try:
                data = json.loads(self.profiles_file.read_text(encoding="utf-8"))
                for p in data.get("profiles", []):
                    try:
                        profile = Profile(
                            id=p["id"],
                            name=p["name"],
                            host=p["host"],
                            port=p["port"],
                            token=p["token"],
                            use_ssl=p.get("use_ssl", False)
                        )
                    except (KeyError, TypeError, ValueError):
                        logger.warning("Skipping an invalid saved Playnite profile")
                        continue
                    self.profiles[profile.id] = profile
                self.active_profile_id = data.get("active_profile_id")
            except Exception as e:
                logger.error(f"Failed to load profiles: {e}")

    def _save_profiles(self, profiles: Dict[str, Profile], active_profile_id: str):
        data = {
            "profiles": [
                {
                    "id": p.id,
                    "name": p.name,
                    "host": p.host,
                    "port": p.port,
                    "token": p.token,
                    "use_ssl": p.use_ssl
                }
                for p in profiles.values()
            ],
            "active_profile_id": active_profile_id
        }
        with NamedTemporaryFile(mode="w", encoding="utf-8", dir=self.runtime_dir, delete=False) as file:
            temp_path = Path(file.name)
            try:
                json.dump(data, file)
                file.close()
                temp_path.replace(self.profiles_file)
            finally:
                temp_path.unlink(missing_ok=True)

        self.profiles = profiles
        self.active_profile_id = active_profile_id

    def get_active_profile(self) -> Optional[Profile]:
        if self.active_profile_id and self.active_profile_id in self.profiles:
            return self.profiles[self.active_profile_id]
        return None

    def add_profile(self, name: str, host: str, port: int, token: str, use_ssl: bool = False) -> Profile:
        profile = Profile(str(uuid4()), name, host, port, token, use_ssl)
        self._save_profiles({**self.profiles, profile.id: profile}, profile.id)
        return profile

    def set_active_profile(self, profile_id: str):
        if profile_id not in self.profiles:
            raise ValueError("Saved profile was not found")
        if profile_id != self.active_profile_id:
            self._save_profiles(self.profiles, profile_id)

    async def connect_profile(self, name: str, host: str, port: int, token: str, use_ssl: bool) -> Dict[str, Any]:
        token = token.strip()
        if not token:
            raise ValueError("Token is required")
        profile = self._new_profile(name, host, port, token, use_ssl)
        await self._check_status(profile)
        return self._remember(profile)

    def _new_profile(self, name: str, host: str, port: int, token: str, use_ssl: bool) -> Profile:
        host = host.strip().lower()
        if not host:
            raise ValueError("Host is required")
        if type(port) is not int or not 1 <= port <= 65535:
            raise ValueError("Port must be between 1 and 65535")
        return Profile(str(uuid4()), name.strip() or host, host, port, token, use_ssl)

    def _remember(self, profile: Profile) -> Dict[str, Any]:
        """Saves a profile as active, replacing any earlier one for the same address."""
        existing = next((p for p in self.profiles.values() if p.base_url == profile.base_url), None)
        if existing:
            profile.id = existing.id
        self._save_profiles({**self.profiles, profile.id: profile}, profile.id)
        return self._profile_info(profile)

    async def find_hosts(self) -> List[Dict[str, Any]]:
        try:
            return await asyncio.to_thread(discover_hosts)
        except OSError as error:
            raise RuntimeError(f"Could not search the network. {error}") from error

    async def start_pairing(self, host: str, port: int, use_ssl: bool) -> Dict[str, Any]:
        await self.cancel_pairing()
        profile = self._new_profile("", host, port, "", use_ssl)
        try:
            reply = await self._request(profile, "POST", "/pair/request", json={"deviceName": socket.gethostname()})
        except RuntimeError as error:
            if str(error) == "Check the bearer token":
                raise RuntimeError("Update the Playnite extension on your PC, then restart Playnite") from error
            raise
        profile.name = reply.get("hostName") or profile.host
        self.pairing = {"profile": profile, "request_id": reply["requestId"], "code": reply["code"]}
        return self.get_pairing()

    def get_pairing(self) -> Dict[str, Any]:
        if not self.pairing:
            return {"state": "none"}
        return {"state": "pending", "code": self.pairing["code"], "host": self.pairing["profile"].host}

    async def check_pairing(self) -> Dict[str, Any]:
        async with self._pairing_lock:
            pairing = self.pairing
            if not pairing:
                return {"state": "none"}
            profile = pairing["profile"]
            reply = await self._request(profile, "GET", "/pair/status", params={"requestId": pairing["request_id"]})
            if reply["state"] == "pending" or pairing is not self.pairing:
                return self.get_pairing()
            self.pairing = None
            if reply["state"] != "approved":
                return {"state": reply["state"]}
            # The PC hands the token out once, so save it before doing anything else.
            profile.token = reply["token"]
            return {"state": "approved", "profile": self._remember(profile)}

    async def cancel_pairing(self) -> Dict[str, Any]:
        pairing, self.pairing = self.pairing, None
        if pairing:
            try:
                await self._request(pairing["profile"], "POST", "/pair/cancel", json={"requestId": pairing["request_id"]})
            except RuntimeError as error:
                logger.warning(f"Could not cancel pairing on the PC: {error}")
        return {"state": "none"}

    async def connect_saved_profile(self, profile_id: str) -> Dict[str, Any]:
        profile = self.profiles.get(profile_id)
        if profile is None:
            raise ValueError("Saved profile was not found")
        await self._check_status(profile)
        self.set_active_profile(profile.id)
        return self._profile_info(profile)

    def get_profiles(self) -> List[Dict[str, Any]]:
        return [self._profile_info(profile) for profile in self.profiles.values()]

    def _profile_info(self, profile: Profile) -> Dict[str, Any]:
        return {
            "id": profile.id,
            "name": profile.name,
            "host": profile.host,
            "port": profile.port,
            "use_ssl": profile.use_ssl,
            "active": profile.id == self.active_profile_id
        }

    async def _check_status(self, profile: Profile):
        status = await self._request(profile, "GET", "/status")
        if not isinstance(status, dict) or status.get("status") != "ok":
            raise ValueError("Host returned an unexpected Playnite status")

    async def _request(self, profile: Profile, method: str, path: str, **kwargs) -> Any:
        url = f"{profile.base_url}{path}"
        timeout = aiohttp.ClientTimeout(total=30, connect=5)
        try:
            async with aiohttp.ClientSession(timeout=timeout) as session:
                async with session.request(method, url, headers=profile.headers(), allow_redirects=False, **kwargs) as resp:
                    if resp.status == 204:
                        return {}
                    if resp.status == 401:
                        raise RuntimeError("Check the bearer token")
                    if not 200 <= resp.status < 300:
                        message = f"Host returned HTTP {resp.status}"
                        if resp.content_type == "application/json":
                            payload = await resp.json()
                            if isinstance(payload, dict) and isinstance(payload.get("error"), str):
                                message = f"{message}: {payload['error']}"
                        raise RuntimeError(message)
                    return await resp.json()
        except (aiohttp.ContentTypeError, json.JSONDecodeError) as error:
            raise RuntimeError("Host returned an invalid JSON response") from error
        except TimeoutError as error:
            raise RuntimeError(f"Connection to {profile.host}:{profile.port} timed out") from error
        except aiohttp.ClientError as error:
            raise RuntimeError(f"Could not reach {profile.host}:{profile.port}. {error}") from error

    async def fetch_status(self) -> Dict[str, Any]:
        profile = self.get_active_profile()
        if not profile:
            raise Exception("No active profile")
        return await self._request(profile, "GET", "/status")

    async def fetch_library(self, page: int = 1, page_size: int = 100, query: str = "", filter_json: str = "", preset_id: str = "") -> Dict[str, Any]:
        profile = self.get_active_profile()
        if not profile:
            raise Exception("No active profile")
        params = {"page": str(page), "pageSize": str(page_size)}
        if query:
            params["q"] = query
        if filter_json:
            params["filter"] = filter_json
        if preset_id:
            params["presetId"] = preset_id

        return await self._request(profile, "GET", "/games", params=params)

    async def fetch_game(self, game_id: str) -> Dict[str, Any]:
        profile = self.get_active_profile()
        if not profile:
            raise Exception("No active profile")
        return await self._request(profile, "GET", f"/games/{game_id}")

    async def fetch_filters(self) -> Dict[str, Any]:
        profile = self.get_active_profile()
        if not profile:
            raise Exception("No active profile")
        return await self._request(profile, "GET", "/filters")

    async def fetch_presets(self) -> Dict[str, Any]:
        profile = self.get_active_profile()
        if not profile:
            raise Exception("No active profile")
        return await self._request(profile, "GET", "/presets")

    async def fetch_settings(self) -> Dict[str, Any]:
        profile = self.get_active_profile()
        if not profile:
            raise Exception("No active profile")
        return await self._request(profile, "GET", "/settings")

    async def fetch_platforms(self) -> Dict[str, Any]:
        profile = self.get_active_profile()
        if not profile:
            raise Exception("No active profile")
        return await self._request(profile, "GET", "/platforms")

    async def fetch_launchers(self, game_id: Optional[str] = None) -> Dict[str, Any]:
        profile = self.get_active_profile()
        if not profile:
            raise Exception("No active profile")
        path = "/launchers"
        if game_id:
            path += f"?gameId={game_id}"
        return await self._request(profile, "GET", path)

    async def get_install_command(self, game_id: str) -> Dict[str, Any]:
        profile = self.get_active_profile()
        if not profile:
            raise Exception("No active profile")
        return await self._request(profile, "POST", "/commands/install", json={"gameId": game_id})

    async def get_launch_command(self, game_id: str) -> Dict[str, Any]:
        profile = self.get_active_profile()
        if not profile:
            raise Exception("No active profile")
        return await self._request(profile, "POST", "/commands/launch", json={"gameId": game_id})

    async def stream_launch(self, game_id: str) -> Dict[str, Any]:
        profile = self.get_active_profile()
        if not profile:
            raise Exception("No active profile")
        return await self._request(profile, "POST", "/stream/launch", json={"gameId": game_id})
