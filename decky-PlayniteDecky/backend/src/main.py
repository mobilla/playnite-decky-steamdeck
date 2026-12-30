import asyncio
import base64
import hashlib
import hmac
import json
import logging
import os
import re
import secrets
import signal
import socket
import ssl
import time
from ipaddress import IPv4Address, IPv6Address, ip_address
from pathlib import Path
from tempfile import NamedTemporaryFile
from typing import Awaitable, Optional, Dict, Any, List, Sequence, Tuple
from uuid import uuid4

import aiohttp

logger = logging.getLogger("playnite_decky.backend")

# Matches DiscoveryResponder in the Playnite extension.
DISCOVERY_PORT = 19821
DISCOVERY_PROBE = b"playnite-decky:discover:1"

API_VERSION = 4
UPDATE_MESSAGE = "Update the Playnite extension on your PC, then restart Playnite"
MOONLIGHT_APP = "com.moonlight_stream.Moonlight"
FLATPAK = "/usr/bin/flatpak"
IMAGE_CACHE_BYTES = 200 * 1024 * 1024
MAX_IMAGE_BYTES = 8 * 1024 * 1024
# None, "" and 0 leave a setting to Moonlight.
STREAM_DEFAULTS = {"width": 1920, "height": 1080, "fps": 60, "hdr": None, "bitrate": 0, "audio": "", "audioOnPc": None,
                   "screenMode": "resize"}
DISPLAY_LIMITS = {"width": (640, 7680), "height": (360, 4320), "fps": (10, 480)}
AUDIO = ("", "stereo", "5.1-surround", "7.1-surround")
SCREEN_MODES = ("resize", "leave", "virtual")
MAC = re.compile(r"[0-9A-Fa-f]{2}(?::[0-9A-Fa-f]{2}){5}")
DIAGNOSTICS_FILE = "playnite-decky-diagnostics.txt"
GUID = re.compile(r"[0-9a-fA-F]{8}-(?:[0-9a-fA-F]{4}-){3}[0-9a-fA-F]{12}")
STREAM_HOST = re.compile(r"[A-Za-z0-9_][A-Za-z0-9._:%-]{0,252}|::[A-Fa-f0-9:.]+")
HEX_256 = re.compile(r"[0-9a-f]{64}")
REQUEST_ID = re.compile(r"[0-9A-Za-z-]{1,64}")
# What moonlight_launch_options puts after the host and the app, with NUL between the arguments as in /proc.
STREAM_ARGUMENTS = re.compile(
    r"--resolution\0\d+x\d+\0--fps\0\d+\0--(no-)?game-optimization(\0--(no-)?hdr)?(\0--bitrate\0\d+)?"
    r"(\0--audio-config\0(stereo|5\.1-surround|7\.1-surround))?(\0--(no-)?audio-on-host)?")
# A PC that has not shown who it is only gets to send a short answer.
MAX_ANONYMOUS_BYTES = 16 * 1024
MAX_CANDIDATES = 8
# How long a PC on plain http counts as the right one. After that its address could belong to another device.
PROOF_SECONDS = 60


class AddressError(RuntimeError):
    """The saved PC cannot be used at its address. It may have another one now, or have switched to https.

    reason: silent (no answer), refused (the token), old (the extension), insecure (the certificate)
    or other.
    """

    def __init__(self, message: str, reason: str = "other"):
        super().__init__(message)
        self.reason = reason


def require_guid(value: Any, what: str) -> str:
    """Ids end up in URL paths and file contents, so only real GUIDs are let through."""
    if not isinstance(value, str) or not GUID.fullmatch(value):
        raise ValueError(f"That {what} id is not valid")
    return value


def library_params(query: Dict[str, Any]) -> Dict[str, str]:
    """Turns the Deck's library request into the query string of GET /games."""
    params = {
        "page": str(max(1, int(query.get("page") or 1))),
        "pageSize": str(min(500, max(1, int(query.get("pageSize") or 60)))),
    }
    text = str(query.get("q") or "").strip()
    if text:
        params["q"] = text
    if query.get("presetId"):
        params["presetId"] = require_guid(query["presetId"], "preset")
    if query.get("installed"):
        params["installed"] = "true"
    conditions = query.get("conditions") or []
    if conditions:
        params["filter"] = json.dumps({"filters": conditions}, separators=(",", ":"), ensure_ascii=False)
    if query.get("sort"):
        params["sort"] = str(query["sort"])
        params["sortAscending"] = "true" if query.get("sortAscending") else "false"
    return params


def clean_partial_settings(value: Any) -> Dict[str, Any]:
    """The settings that are given. They become Moonlight arguments, so anything but sensible values is refused."""
    if not isinstance(value, dict):
        raise ValueError("Those stream settings cannot be used")
    settings = {name: value[name] for name in STREAM_DEFAULTS if name in value}
    for name, item in settings.items():
        if name in DISPLAY_LIMITS:
            low, high = DISPLAY_LIMITS[name]
            valid = type(item) is int and low <= item <= high
        elif name == "bitrate":
            valid = type(item) is int and (item == 0 or 500 <= item <= 150000)
        elif name == "audio":
            valid = item in AUDIO
        elif name == "screenMode":
            valid = item in SCREEN_MODES
        else:
            valid = item is None or type(item) is bool
        if not valid:
            raise ValueError("That resolution or refresh rate cannot be used" if name in DISPLAY_LIMITS
                             else f"That {name} setting cannot be used")
    if ("width" in settings) != ("height" in settings):
        raise ValueError("That resolution or refresh rate cannot be used")
    return settings


def clean_stream_settings(value: Any) -> Dict[str, Any]:
    """A complete set. The resolution and refresh rate must be there; older files lack the rest."""
    settings = clean_partial_settings(value)
    if not all(name in settings for name in DISPLAY_LIMITS):
        raise ValueError("That resolution or refresh rate cannot be used")
    return {**STREAM_DEFAULTS, **settings}


def display_of(settings: Dict[str, Any]) -> Dict[str, int]:
    return {name: settings[name] for name in DISPLAY_LIMITS}


def check_moonlight_path(value: Any) -> str:
    """The user's own Moonlight. Steam runs shortcuts through a shell, so nothing that it would interpret is allowed."""
    path = value.strip() if isinstance(value, str) else ""
    if not path.startswith("/"):
        raise ValueError("Enter the full path of Moonlight, starting with /")
    if (len(path) > 1024 or not path.isprintable() or any(char in path for char in "\"'`$\\")
            or "%command%" in path.lower()):
        raise ValueError("Steam cannot start a path with quotes, $, ` or \\ in it. Rename the file or its folder.")
    return path


def is_program(path: str) -> bool:
    return Path(path).is_file() and os.access(path, os.X_OK)


def clean_wake_targets(value: Any) -> List[Dict[str, str]]:
    """Packets go to these addresses, so only ones on a home network are kept."""
    targets = []
    for item in value if isinstance(value, list) else []:
        try:
            mac, broadcast = item["mac"], str(IPv4Address(item["broadcast"]))
        except (KeyError, TypeError, ValueError):
            continue
        if isinstance(mac, str) and MAC.fullmatch(mac) and ip_address(broadcast).is_private:
            targets.append({"mac": mac.upper(), "broadcast": broadcast})
    return targets[:8]


def send_wake(targets: List[Dict[str, str]], port: int = 9):
    """Wake on LAN: six times FF, then the network card's address sixteen times. Nothing answers it."""
    sent = False
    error: Optional[OSError] = None
    with socket.socket(socket.AF_INET, socket.SOCK_DGRAM) as sock:
        sock.setsockopt(socket.SOL_SOCKET, socket.SO_BROADCAST, 1)
        for target in targets:
            packet = b"\xff" * 6 + bytes.fromhex(target["mac"].replace(":", "")) * 16
            for address in dict.fromkeys((target["broadcast"], "255.255.255.255")):
                # More than once, because a broadcast is easily lost on Wi-Fi.
                for _ in range(3):
                    try:
                        sock.sendto(packet, (address, port))
                        sent = True
                    except OSError as problem:
                        error = problem
    if not sent:
        raise RuntimeError(f"Could not send the wake-up packet. {error or ''}".strip())


def find_streams(hosts: List[str], proc: Path = Path("/proc"), programs: Sequence[str] = ()) -> List[int]:
    """The Moonlight processes that our shortcut started, told by their exact arguments. The user may run others.

    programs: the user's own Moonlight files, which can have any name. Wrappers such as flatpak are left out.
    """
    hosts = [host.strip("[]") for host in hosts]
    files = {os.path.realpath(program) for program in programs}
    found = {}
    for entry in proc.iterdir():
        if not entry.name.isdigit():
            continue
        try:
            command = (entry / "cmdline").read_bytes().decode("utf-8", "replace").split("\0")
        except OSError:
            continue
        arguments = command[1:-1]
        if (arguments[:2] != ["--quit-after", "stream"] or len(arguments) < 4 or arguments[2] not in hosts
                or not STREAM_ARGUMENTS.fullmatch("\0".join(arguments[4:]))):
            continue
        try:
            file = os.readlink(entry / "exe").removesuffix(" (deleted)")
        except OSError:
            file = ""
        # An AppImage runs the program inside it from a folder of its own.
        in_app_image = bool(programs) and any(name.startswith("/tmp/.mount_") for name in (command[0], file))
        named = any(Path(name).name.lower().startswith("moonlight") for name in (command[0], file))
        if named or command[0] in programs or in_app_image:
            found[int(entry.name)] = file
    # The AppImage's own process keeps the files available and has the same arguments. Without it Moonlight could not end well.
    inner = [process for process, file in found.items() if file and file not in files]
    return inner if inner and files.intersection(found.values()) else list(found)


def moonlight_launch_options(host: str, app: Optional[str] = None, settings: Optional[Dict[str, Any]] = None,
                             custom: bool = False) -> str:
    """Launch options for the Moonlight shortcut. Steam runs them through a shell, and host and app came over the network.

    custom: the shortcut starts Moonlight itself and not the Flatpak.
    """
    prefix = "" if custom else f"run {MOONLIGHT_APP}"
    if app is None:
        return prefix
    host = host[1:-1] if host.startswith("[") and host.endswith("]") else host
    if not STREAM_HOST.fullmatch(host) or "%command%" in host.lower():
        raise ValueError("The PC address cannot be passed to Moonlight")
    if (not isinstance(app, str) or not 0 < len(app) <= 64 or app.startswith("-") or not app.isprintable()
            or any(char in app for char in '"\\$`') or "%command%" in app.lower()):
        raise ValueError("The stream name from the PC cannot be passed to Moonlight")
    mode = clean_stream_settings(settings or STREAM_DEFAULTS)
    # --quit-after closes the app in Sunshine when the stream ends; left open, the PC cannot switch monitors for 10 s.
    # Sunshine only changes the PC's resolution for clients that ask for game optimization.
    # find_streams looks for exactly these arguments in this order.
    optimize = "--no-game-optimization" if mode["screenMode"] == "leave" else "--game-optimization"
    options = (f'{prefix} --quit-after stream {host} "{app}" --resolution {mode["width"]}x{mode["height"]}'
               f' --fps {mode["fps"]} {optimize}')
    if mode["hdr"] is not None:
        options += " --hdr" if mode["hdr"] else " --no-hdr"
    if mode["bitrate"]:
        options += f' --bitrate {mode["bitrate"]}'
    if mode["audio"]:
        options += f' --audio-config {mode["audio"]}'
    if mode["audioOnPc"] is not None:
        options += " --audio-on-host" if mode["audioOnPc"] else " --no-audio-on-host"
    return options.strip()


def paired_in_moonlight(config: str, host: str) -> Optional[bool]:
    """Reads Moonlight's saved hosts. None means it cannot be told apart, for example another name for the same PC."""
    entries: Dict[str, Dict[str, str]] = {}
    section = ""
    for line in config.splitlines():
        line = line.strip()
        if line.startswith("["):
            section = line
        elif section == "[hosts]" and "=" in line:
            key, value = line.split("=", 1)
            index, _, name = key.partition("\\")
            if name:
                entries.setdefault(index, {})[name] = value.strip('"')
    wanted = host.strip("[]").lower()
    names = ("hostname", "localaddress", "manualaddress", "remoteaddress", "ipv6address")
    matches = [entry for entry in entries.values() if wanted in {entry.get(name, "").lower() for name in names}]
    if matches:
        return any("srvcert" in entry for entry in matches)
    return None if any("srvcert" in entry for entry in entries.values()) else False


def write_json_atomic(path: Path, data: Any):
    with NamedTemporaryFile(mode="w", encoding="utf-8", dir=path.parent, delete=False) as file:
        temp_path = Path(file.name)
        try:
            json.dump(data, file)
            file.close()
            temp_path.replace(path)
        finally:
            temp_path.unlink(missing_ok=True)


def read_json(path: Path) -> Dict[str, Any]:
    """An unreadable file is moved aside rather than overwritten by the next save."""
    try:
        data = json.loads(path.read_text(encoding="utf-8"))
        if isinstance(data, dict):
            return data
    except FileNotFoundError:
        return {}
    except (OSError, ValueError):
        logger.warning(f"Could not read {path.name}")
    try:
        path.replace(path.with_name(path.name + ".bad"))
    except OSError:
        pass
    return {}


def clean_saved_filter(value: Any) -> Dict[str, Any]:
    if not isinstance(value, dict):
        raise ValueError("That filter cannot be saved")
    name = str(value.get("name") or "").strip()[:40]
    if not name:
        raise ValueError("Give the filter a name")
    conditions = value.get("conditions") or []
    if not isinstance(conditions, list) or not all(
            isinstance(c, dict) and isinstance(c.get("field"), str) and isinstance(c.get("operator"), str)
            for c in conditions):
        raise ValueError("That filter cannot be saved")
    preset_id = value.get("presetId")
    return {
        "id": require_guid(value["id"], "filter") if value.get("id") else str(uuid4()),
        "name": name,
        "presetId": require_guid(preset_id, "preset") if preset_id else None,
        "installed": bool(value.get("installed")),
        "conditions": conditions,
        "sort": str(value.get("sort") or ""),
        "sortAscending": bool(value.get("sortAscending")),
    }


class ImageCache:
    """Covers on disk, oldest-used removed first once the size cap is passed."""

    def __init__(self, directory: Path, limit: int = IMAGE_CACHE_BYTES):
        self.directory = directory
        self.limit = limit
        self.size: Optional[int] = None

    def _path(self, key: str) -> Path:
        return self.directory / f"{hashlib.sha256(key.encode('utf-8')).hexdigest()}.jpg"

    def get(self, key: str) -> Optional[bytes]:
        path = self._path(key)
        try:
            data = path.read_bytes()
            os.utime(path)
            return data
        except OSError:
            return None

    def put(self, key: str, data: bytes):
        try:
            self.directory.mkdir(parents=True, exist_ok=True)
            if self.size is None:
                self.size = sum(file.stat().st_size for file in self.directory.glob("*.jpg"))
            path = self._path(key)
            replaced = path.stat().st_size if path.exists() else 0
            temp = path.with_suffix(".part")
            temp.write_bytes(data)
            temp.replace(path)
            self.size += len(data) - replaced
            if self.size > self.limit:
                self._trim()
        except OSError as error:
            logger.warning(f"Could not cache an image: {error}")

    def _trim(self):
        files = sorted(((file, file.stat()) for file in self.directory.glob("*.jpg")), key=lambda item: item[1].st_mtime)
        self.size = sum(stat.st_size for _, stat in files)
        for file, stat in files:
            if self.size <= self.limit * 0.9:
                break
            file.unlink(missing_ok=True)
            self.size -= stat.st_size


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
            if host and len(hosts) < 64:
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
    # An older extension sends no hostId. It is still listed, so that pairing with it can say to update.
    return {"name": name[:40] or address, "host": address, "port": port, "use_ssl": use_ssl,
            "host_id": clean_host_id(reply.get("hostId"))}


def clean_host_id(value: Any) -> str:
    """Empty if it is not one, as with an extension from before there were any."""
    return value.lower() if isinstance(value, str) and GUID.fullmatch(value) else ""


def pairing_code(request_id: str, deck_nonce: str, pc_nonce: str, fingerprint: str) -> str:
    """Shown on both sides. Someone in the middle has another certificate, which gives another number."""
    message = f"playnite-decky:pair:1\n{request_id}\n{deck_nonce}\n{pc_nonce}\n{fingerprint}"
    return f"{int.from_bytes(hashlib.sha256(message.encode('utf-8')).digest()[:4], 'big') % 10000:04d}"


def identity_proof(token: str, nonce: str, host_id: str, fingerprint: str) -> str:
    message = f"playnite-decky:identify:1\n{nonce}\n{host_id}\n{fingerprint}"
    return hmac.new(token.encode("utf-8"), message.encode("utf-8"), hashlib.sha256).hexdigest()


async def read_fingerprint(host: str, port: int, timeout: float = 2) -> str:
    """The fingerprint of the certificate that a server presents. Nothing is trusted yet, and nothing is sent."""
    context = ssl.SSLContext(ssl.PROTOCOL_TLS_CLIENT)
    context.check_hostname = False
    context.verify_mode = ssl.CERT_NONE
    host = host.strip("[]")
    try:
        _, writer = await asyncio.wait_for(asyncio.open_connection(host, port, ssl=context, server_hostname=host), timeout)
        try:
            certificate = writer.get_extra_info("ssl_object").getpeercert(binary_form=True)
        finally:
            # A normal close would wait for the other side.
            writer.transport.abort()
    except TimeoutError as error:
        raise AddressError(f"Connection to {host}:{port} timed out", "silent") from error
    except ssl.SSLError as error:
        raise AddressError(f"{host}:{port} does not offer a secure connection", "insecure") from error
    except (OSError, ValueError) as error:
        raise AddressError(f"Could not reach {host}:{port}. {error}", "silent") from error
    if not certificate:
        raise AddressError(f"{host}:{port} does not offer a secure connection", "insecure")
    return hashlib.sha256(certificate).hexdigest()


class Profile:
    """A saved PC. Never changed in place, so that a slow request can tell that its PC was changed or deleted meanwhile."""

    def __init__(self, id: str, name: str, host: str, port: int, token: str, use_ssl: bool = False,
                 host_id: str = "", fingerprint: str = ""):
        self.id = id
        self.name = name
        self.host = host
        self.port = port
        self.token = token
        # A PC with a known certificate is never spoken to without it.
        self.use_ssl = use_ssl or bool(fingerprint)
        self.host_id = host_id
        self.fingerprint = fingerprint
        scheme = "https" if self.use_ssl else "http"
        if ":" in host:
            address = host[1:-1] if host.startswith("[") and host.endswith("]") else host
            authority = f"[{IPv6Address(address)}]"
        elif host and all(char.isalnum() or char in ".-_" for char in host):
            authority = host
        else:
            raise ValueError("Enter an IP address or hostname without a URL or port")
        self.base_url = f"{scheme}://{authority}:{port}/api/v1"

    def headers(self) -> Dict[str, str]:
        headers = {"Content-Type": "application/json"}
        if self.token:
            headers["Authorization"] = f"Bearer {self.token}"
        return headers

    def changed(self, **changes) -> "Profile":
        names = ("id", "name", "host", "port", "token", "use_ssl", "host_id", "fingerprint")
        return Profile(**{**{name: getattr(self, name) for name in names}, **changes})

    @property
    def address(self) -> Tuple[str, int]:
        return self.host.strip("[]"), self.port


class PlayniteBackend:
    def __init__(self, runtime_dir: str, user_home: Optional[str] = None):
        self.user_home = Path(user_home) if user_home else Path.home()
        self.runtime_dir = Path(runtime_dir)
        self.runtime_dir.mkdir(parents=True, exist_ok=True)
        self.profiles_file = self.runtime_dir / "profiles.json"
        self.profiles: Dict[str, Profile] = {}
        self.active_profile_id: Optional[str] = None
        # Held here so pairing survives the Decky panel being closed and reopened.
        self.pairing: Optional[Dict[str, Any]] = None
        self._pairing_lock = asyncio.Lock()
        self.filters_file = self.runtime_dir / "filters.json"
        self.moonlight_file = self.runtime_dir / "moonlight.json"
        self.stream_file = self.runtime_dir / "stream.json"
        self.games_file = self.runtime_dir / "games.json"
        self.wake_file = self.runtime_dir / "wake.json"
        self.screens_file = self.runtime_dir / "screens.json"
        # Whether the latest request to the active PC got no answer at all, which is when waking it can help.
        self.unreachable = False
        self._searches: Dict[Profile, asyncio.Task] = {}
        # Until when a PC without a pinned certificate counts as the right one, by address and token.
        self._proofs: Dict[Tuple[str, str], float] = {}
        self._stream_host = ""
        self.images = ImageCache(self.runtime_dir / "covers")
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
                            use_ssl=p.get("use_ssl", False),
                            host_id=clean_host_id(p.get("host_id")),
                            fingerprint=self._saved_fingerprint(p)
                        )
                    except (KeyError, TypeError, ValueError):
                        logger.warning("Skipping an invalid saved Playnite profile")
                        continue
                    self.profiles[profile.id] = profile
                self.active_profile_id = data.get("active_profile_id")
            except Exception as e:
                logger.error(f"Failed to load profiles: {e}")

    @staticmethod
    def _saved_fingerprint(saved: Dict[str, Any]) -> str:
        fingerprint = saved.get("fingerprint") or ""
        if fingerprint and not (isinstance(fingerprint, str) and HEX_256.fullmatch(fingerprint)):
            raise ValueError("The saved certificate is damaged")
        return fingerprint

    def _save_profiles(self, profiles: Dict[str, Profile], active_profile_id: Optional[str]):
        data = {
            "profiles": [
                {
                    "id": p.id,
                    "name": p.name,
                    "host": p.host,
                    "port": p.port,
                    "token": p.token,
                    "use_ssl": p.use_ssl,
                    "host_id": p.host_id,
                    "fingerprint": p.fingerprint
                }
                for p in profiles.values()
            ],
            "active_profile_id": active_profile_id
        }
        write_json_atomic(self.profiles_file, data)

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
        # Typing the address again must not undo a secure connection.
        if any(saved.fingerprint and saved.address == profile.address for saved in self.profiles.values()):
            profile = profile.changed(use_ssl=True)
        try:
            if profile.use_ssl:
                profile = await self._first_contact(profile)
            try:
                profile = await self._identify(profile)
            except AddressError:
                secure = None if profile.use_ssl else await self._prove(profile, profile.host, profile.port, True)
                if not secure:
                    raise
                profile = secure
            # Before the token is sent, which over http anyone could read.
            saved = self._find_saved(profile)
            if saved and saved.fingerprint and not profile.fingerprint:
                raise RuntimeError("This PC was saved with a secure connection. Pair with it again to change that.")
            await self._check_status(profile)
        except AddressError as error:
            if error.reason == "refused":
                raise RuntimeError("This PC does not accept that token. Check the token and the address, or pair instead.") from error
            raise
        return self._remember(profile)

    def _new_profile(self, name: str, host: str, port: int, token: str, use_ssl: bool) -> Profile:
        host = host.strip().lower()
        if not host:
            raise ValueError("Host is required")
        if type(port) is not int or not 1 <= port <= 65535:
            raise ValueError("Port must be between 1 and 65535")
        return Profile(str(uuid4()), name.strip() or host, host, port, token, use_ssl)

    def _find_saved(self, profile: Profile) -> Optional[Profile]:
        """The address only counts for a PC whose identity is not known yet, since another PC can get it."""
        saved = self.profiles.values()
        return (next((p for p in saved if p.host_id and p.host_id == profile.host_id), None)
                or next((p for p in saved if not p.host_id and p.address == profile.address), None))

    def _remember(self, profile: Profile) -> Dict[str, Any]:
        """Saves a profile as active, replacing any earlier one for the same PC."""
        existing = self._find_saved(profile)
        if existing:
            profile = profile.changed(id=existing.id)
        self._save_profiles({**self.profiles, profile.id: profile}, profile.id)
        return self._profile_info(profile)

    def _replace(self, profile: Profile, changed: Profile):
        """Does nothing if the profile was deleted or changed in the meantime."""
        if self.profiles.get(profile.id) is not profile:
            return
        try:
            self._save_profiles({**self.profiles, profile.id: changed}, self.active_profile_id)
        except OSError as error:
            logger.warning(f"Could not save what was learned about the PC: {error}")

    def delete_profile(self, profile_id: str) -> List[Dict[str, Any]]:
        """Forgets a PC and everything that was kept for it."""
        if profile_id in self.profiles:
            active = self.active_profile_id if self.active_profile_id != profile_id else None
            self._save_profiles({key: item for key, item in self.profiles.items() if key != profile_id}, active)
            if active is None:
                self.unreachable = False
        for file in (self.filters_file, self.games_file, self.wake_file, self.screens_file):
            data = read_json(file)
            if profile_id in data:
                write_json_atomic(file, {key: item for key, item in data.items() if key != profile_id})
        data = read_json(self.moonlight_file)
        owner = data.get("stream")
        if isinstance(owner, dict) and owner.get("profileId") == profile_id:
            del data["stream"]
            write_json_atomic(self.moonlight_file, data)
        return self.get_profiles()

    async def find_hosts(self) -> List[Dict[str, Any]]:
        try:
            return await asyncio.to_thread(discover_hosts)
        except OSError as error:
            raise RuntimeError(f"Could not search the network. {error}") from error

    async def start_pairing(self, host: str, port: int, use_ssl: bool) -> Dict[str, Any]:
        await self.cancel_pairing()
        profile = self._new_profile("", host, port, "", use_ssl)
        # The PC gets this number only after it has sent its own, so neither side can steer the code.
        nonce = secrets.token_hex(32)
        body = {"deviceName": socket.gethostname(), "commitment": hashlib.sha256(nonce.encode("ascii")).hexdigest()}
        try:
            if use_ssl:
                profile = await self._first_contact(profile)
            try:
                reply = await self._request(profile, "POST", "/pair/request", json=body)
            except AddressError as error:
                if use_ssl or error.reason == "refused":
                    raise
                # The PC may have been set up for https since it was found, or the address was typed.
                try:
                    profile = await self._first_contact(profile)
                except AddressError:
                    raise error
                reply = await self._request(profile, "POST", "/pair/request", json=body)
        except AddressError as error:
            if error.reason == "refused":
                raise RuntimeError(UPDATE_MESSAGE) from error
            raise
        reply = reply if isinstance(reply, dict) else {}
        request_id, pc_nonce, host_id = reply.get("requestId"), reply.get("nonce"), clean_host_id(reply.get("hostId"))
        if not isinstance(request_id, str) or not REQUEST_ID.fullmatch(request_id):
            raise RuntimeError("Host returned an unexpected pairing reply")
        name = reply.get("hostName")
        if isinstance(name, str) and name.strip() and name.isprintable():
            profile = profile.changed(name=name.strip()[:40])
        pairing = {"profile": profile.changed(host_id=host_id), "request_id": request_id, "code": ""}
        if "nonce" not in reply:
            # An older extension is already asking its user to compare a code that will never be shown here.
            self.pairing = pairing
            await self.cancel_pairing()
            raise RuntimeError(UPDATE_MESSAGE)
        if not isinstance(pc_nonce, str) or not HEX_256.fullmatch(pc_nonce) or not host_id:
            raise RuntimeError("Host returned an unexpected pairing reply")
        pairing["code"] = pairing_code(request_id, nonce, pc_nonce, profile.fingerprint)
        # Known before the PC shows its prompt, so that a cancel from here on also takes that away.
        self.pairing = pairing
        try:
            await self._request(pairing["profile"], "POST", "/pair/confirm", json={"requestId": request_id, "nonce": nonce})
        except RuntimeError:
            if self.pairing is pairing:
                self.pairing = None
                raise
        return self.get_pairing()

    async def _first_contact(self, profile: Profile) -> Profile:
        """Holds the PC to the certificate that it shows first. The code then proves that it is the PC's own."""
        return profile.changed(use_ssl=True, fingerprint=await read_fingerprint(profile.host, profile.port))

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
            state = reply.get("state") if isinstance(reply, dict) else None
            if not isinstance(state, str):
                raise RuntimeError("Host returned an unexpected pairing reply")
            if state == "pending" or pairing is not self.pairing:
                return self.get_pairing()
            self.pairing = None
            if state != "approved":
                return {"state": state}
            token = reply.get("token")
            if not isinstance(token, str) or not 0 < len(token) <= 1024 or not token.isascii() or not token.isprintable():
                raise RuntimeError("Host returned an unexpected token. Pair again.")
            # The PC hands the token out once, so save it before doing anything else.
            return {"state": "approved", "profile": self._remember(profile.changed(token=token))}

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
        active = self.active_profile_id
        await self._check_saved(profile)
        # This can take a while, and must not undo a choice that was made since.
        if profile_id in self.profiles and self.active_profile_id != active:
            raise RuntimeError("Another PC was selected in the meantime")
        # Fails if it was deleted meanwhile.
        self.set_active_profile(profile_id)
        return self._profile_info(self.profiles[profile_id])

    def get_profiles(self) -> List[Dict[str, Any]]:
        return [self._profile_info(profile) for profile in self.profiles.values()]

    def _profile_info(self, profile: Profile) -> Dict[str, Any]:
        return {
            "id": profile.id,
            "name": profile.name,
            "host": profile.host,
            "port": profile.port,
            "use_ssl": profile.use_ssl,
            "secure": bool(profile.fingerprint),
            "active": profile.id == self.active_profile_id
        }

    async def _check_status(self, profile: Profile) -> Dict[str, Any]:
        # Asked every time, as this is how a change of address is noticed.
        self._proofs.pop((profile.base_url, profile.token), None)
        # A device that takes the connection and says nothing must not hold up the search for the PC.
        status = await self._request(profile, "GET", "/status", timeout=10)
        if not isinstance(status, dict) or status.get("status") != "ok":
            raise AddressError("Host returned an unexpected Playnite status")
        version = status.get("apiVersion")
        if type(version) is not int or version < API_VERSION:
            raise ValueError(UPDATE_MESSAGE)
        host_id = clean_host_id(status.get("hostId"))
        if profile.host_id and host_id != profile.host_id:
            raise AddressError(f"Another PC answers at {profile.host}. Pair with {profile.name} again.")
        self._remember_wake(profile, status.get("wake"))
        if host_id and not profile.host_id:
            self._replace(profile, profile.changed(host_id=host_id))
        return status

    # Finding a saved PC again

    async def _check_saved(self, profile: Profile) -> Dict[str, Any]:
        try:
            return await self._check_status(profile)
        except AddressError:
            current = self.profiles.get(profile.id)
            if current and current.base_url == profile.base_url:
                # At most its identity was learned, which does not make it reachable.
                profile = current
            moved = await self._find_again(profile)
            if moved is None:
                raise
            return await self._check_status(moved)

    async def _find_again(self, profile: Profile) -> Optional[Profile]:
        """The profile as it is now, or None if it is gone or nothing better is known. Callers share one search."""
        if self.profiles.get(profile.id) is profile:
            search = self._searches.get(profile)
            if search is None or search.done():
                search = self._searches[profile] = asyncio.create_task(self._search(profile))
            await asyncio.shield(search)
            if self._searches.get(profile) is search:
                del self._searches[profile]
        current = self.profiles.get(profile.id)
        return current if current is not profile else None

    async def _search(self, profile: Profile):
        async def discover():
            try:
                return await asyncio.to_thread(discover_hosts)
            except OSError:
                return []

        async def saved_address():
            # Its certificate is known, so there is nothing new to learn there.
            return None if profile.fingerprint else await self._prove(profile, profile.host, profile.port, True)

        # Side by side, since both take their full time when the PC is only asleep.
        hosts, proven = await asyncio.gather(discover(), saved_address())
        if proven is None:
            hosts = [host for host in hosts if (host["use_ssl"] or not profile.use_ssl)
                     and (not profile.host_id or host["host_id"] == profile.host_id)]
            hosts.sort(key=lambda host: not host["use_ssl"])
            answers = await asyncio.gather(*(self._prove(profile, host["host"], host["port"], host["use_ssl"])
                                             for host in hosts[:MAX_CANDIDATES]))
            proven = next((answer for answer in answers if answer), None)
        if proven:
            self._replace(profile, proven)

    async def _prove(self, profile: Profile, host: str, port: int, use_ssl: bool) -> Optional[Profile]:
        """The profile at this address, if the PC there knows its token. The token itself is not sent."""
        if profile.use_ssl and not use_ssl:
            return None
        try:
            fingerprint = await read_fingerprint(host, port) if use_ssl else ""
            if profile.fingerprint and fingerprint != profile.fingerprint:
                return None
            return await self._identify(
                profile.changed(host=host, port=port, use_ssl=use_ssl, fingerprint=fingerprint), timeout=3)
        except (RuntimeError, ValueError):
            return None

    async def _identify(self, profile: Profile, timeout: float = 10) -> Profile:
        """The profile with its PC's identity, once the PC has shown that it knows the token. The token itself is not sent."""
        nonce = secrets.token_hex(32)
        try:
            reply = await self._request(profile.changed(token=""), "POST", "/identify", timeout=timeout, json={"nonce": nonce})
        except AddressError as error:
            if error.reason == "refused":
                # Extensions from before this request want a token for it.
                raise AddressError(UPDATE_MESSAGE, "old") from error
            raise
        except RuntimeError as error:
            raise AddressError(str(error)) from error
        host_id, proof = (reply.get("hostId"), reply.get("proof")) if isinstance(reply, dict) else (None, None)
        if not clean_host_id(host_id) or not isinstance(proof, str) or not HEX_256.fullmatch(proof):
            raise AddressError(f"{profile.host} did not answer like Playnite")
        if not hmac.compare_digest(proof, identity_proof(profile.token, nonce, host_id, profile.fingerprint)):
            raise AddressError(f"{profile.name or 'This PC'} no longer accepts this Deck. Pair with it again.", "refused")
        if profile.host_id and clean_host_id(host_id) != profile.host_id:
            raise AddressError(f"Another PC answers at {profile.host}. Pair with {profile.name} again.")
        return profile.changed(host_id=clean_host_id(host_id))

    # Wake on LAN

    def _remember_wake(self, profile: Profile, value: Any):
        """Learned while the PC is on, since a sleeping PC cannot be asked."""
        targets = clean_wake_targets(value)
        if not targets or profile.id not in self.profiles:
            return
        try:
            saved = read_json(self.wake_file)
            if saved.get(profile.id) != targets:
                write_json_atomic(self.wake_file, {**saved, profile.id: targets})
        except OSError as error:
            logger.warning(f"Could not save how to wake the PC: {error}")

    def _wake_targets(self) -> List[Dict[str, str]]:
        profile = self.get_active_profile()
        return clean_wake_targets(read_json(self.wake_file).get(profile.id)) if profile else []

    def can_wake(self) -> bool:
        return self.unreachable and bool(self._wake_targets())

    async def wake_pc(self):
        targets = self._wake_targets()
        if not targets:
            raise RuntimeError("Connect to this PC once while it is on. After that, the Deck can wake it.")
        await asyncio.to_thread(send_wake, targets)

    async def _request(self, profile: Profile, method: str, path: str, **kwargs) -> Any:
        if profile.token and not profile.fingerprint:
            profile = await self._proven(profile)
        return await self._track(profile, self._send(profile, method, path, **kwargs))

    async def _proven(self, profile: Profile) -> Profile:
        """Every request with a token comes through here: without a pin, nothing else tells whether the PC is still the right one."""
        key = (profile.base_url, profile.token)
        if self._proofs.get(key, 0) > time.monotonic():
            return profile
        known = await self._track(profile, self._first_contact(profile)) if profile.use_ssl else profile
        known = await self._identify(known)
        if (known.fingerprint, known.host_id) == (profile.fingerprint, profile.host_id):
            known = profile
        else:
            self._replace(profile, known)
        if not known.fingerprint:
            self._proofs[key] = time.monotonic() + PROOF_SECONDS
        return known

    async def _track(self, profile: Profile, contact: Awaitable[Any]) -> Any:
        """Notes whether the active PC answers."""
        silent = False
        try:
            return await contact
        except AddressError as error:
            silent = error.reason == "silent"
            self._proofs.pop((profile.base_url, profile.token), None)
            raise
        finally:
            # A PC that is being paired, or an address that is no longer used, says nothing about the active one.
            active = self.get_active_profile()
            if active and (active.id, active.base_url) == (profile.id, profile.base_url):
                self.unreachable = silent

    async def _send(self, profile: Profile, method: str, path: str, binary: bool = False,
                    timeout: Optional[float] = None, **kwargs) -> Any:
        url = f"{profile.base_url}{path}"
        where = f"{profile.host}:{profile.port}"
        limits = aiohttp.ClientTimeout(total=timeout or 30, connect=5)
        if profile.fingerprint:
            # Checked after the TLS handshake and before anything is sent, instead of the name and issuer.
            kwargs["ssl"] = aiohttp.Fingerprint(bytes.fromhex(profile.fingerprint))
        try:
            async with aiohttp.ClientSession(timeout=limits) as session:
                async with session.request(method, url, headers=profile.headers(), allow_redirects=False, **kwargs) as resp:
                    if binary and resp.status == 404:
                        return None
                    if resp.status == 204:
                        return {}
                    if resp.status == 401:
                        raise AddressError(f"{profile.name or 'This PC'} no longer accepts this Deck. Pair with it again."
                                           if profile.token else "The PC refused the request", "refused")
                    if not 200 <= resp.status < 300:
                        if resp.content_type != "application/json":
                            # Not from the extension, which always explains itself.
                            raise AddressError(f"Host returned HTTP {resp.status}")
                        payload = await self._read_json(resp, profile)
                        message = payload.get("error") if isinstance(payload, dict) else None
                        raise RuntimeError(message[:500] if isinstance(message, str) else f"Host returned HTTP {resp.status}")
                    if binary:
                        if resp.content_type != "image/jpeg" or (resp.content_length or 0) > MAX_IMAGE_BYTES:
                            raise RuntimeError("Host returned an unexpected image")
                        return await self._read(resp, MAX_IMAGE_BYTES, "Host returned an unexpected image")
                    return await self._read_json(resp, profile)
        except (aiohttp.ContentTypeError, json.JSONDecodeError, UnicodeDecodeError) as error:
            raise AddressError("Host returned an invalid JSON response") from error
        except TimeoutError as error:
            raise AddressError(f"Connection to {where} timed out", "silent") from error
        except aiohttp.ServerFingerprintMismatch as error:
            raise AddressError(f"The certificate of {profile.name or where} has changed. Pair with this PC again.", "insecure") from error
        except aiohttp.ClientSSLError as error:
            raise AddressError(f"Could not make a secure connection to {profile.name or where}. Pair with this PC again.",
                               "insecure") from error
        except (aiohttp.ClientConnectionError, OSError) as error:
            raise AddressError(f"Could not reach {where}. {error}", "silent") from error
        except aiohttp.ClientError as error:
            # An answer that is not HTTP. A port that now speaks https gives this too.
            raise AddressError(f"Could not reach {where}. {error}") from error

    async def _read_json(self, resp: Any, profile: Profile) -> Any:
        if profile.token:
            return await resp.json()
        return json.loads(await self._read(resp, MAX_ANONYMOUS_BYTES, "Host returned an unexpected reply"))

    @staticmethod
    async def _read(resp: Any, limit: int, message: str) -> bytes:
        # The length header can be absent or wrong, so stop as soon as too much has arrived.
        data = bytearray()
        async for chunk in resp.content.iter_chunked(64 * 1024):
            data += chunk
            if len(data) > limit:
                raise RuntimeError(message)
        return bytes(data)

    def _require_profile(self) -> Profile:
        profile = self.get_active_profile()
        if not profile:
            raise RuntimeError("Connect to your PC first")
        return profile

    async def _call(self, method: str, path: str, **kwargs) -> Any:
        return await self._request(self._require_profile(), method, path, **kwargs)

    # Library

    async def fetch_status(self) -> Dict[str, Any]:
        return await self._check_saved(self._require_profile())

    async def fetch_library(self, query: Dict[str, Any]) -> Dict[str, Any]:
        return await self._call("GET", "/games", params=library_params(query))

    async def fetch_game(self, game_id: str) -> Dict[str, Any]:
        return await self._call("GET", f"/games/{require_guid(game_id, 'game')}")

    async def fetch_actions(self, game_id: str) -> Dict[str, Any]:
        return await self._call("GET", f"/games/{require_guid(game_id, 'game')}/actions")

    async def fetch_filters(self) -> List[Dict[str, Any]]:
        return await self._call("GET", "/filters")

    async def fetch_presets(self) -> List[Dict[str, Any]]:
        return await self._call("GET", "/presets")

    async def fetch_sorts(self) -> List[Dict[str, Any]]:
        return await self._call("GET", "/sorts")

    async def fetch_image(self, game_id: str, kind: str, image_id: str, width: int) -> str:
        """A data URL, or an empty string if the game has no such image. An <img> cannot send the token itself."""
        profile = self._require_profile()
        require_guid(game_id, "game")
        if kind not in ("cover", "background"):
            raise ValueError("Unknown image kind")
        width = min(1280, max(32, int(width)))
        key = "\n".join((profile.id, game_id, kind, str(image_id), str(width)))
        data = self.images.get(key)
        if data is None:
            data = await self._request(profile, "GET", f"/games/{game_id}/image", binary=True,
                                       params={"kind": kind, "width": str(width)})
            if not data:
                return ""
            self.images.put(key, data)
        return "data:image/jpeg;base64," + base64.b64encode(data).decode("ascii")

    # Launch

    async def start_play(self, game_id: str, action_index: Optional[int] = None,
                         request_id: Optional[str] = None, profile_id: Optional[str] = None) -> Dict[str, Any]:
        # The choice was made on the page of one PC, and another may have been selected since.
        if profile_id and self._require_profile().id != profile_id:
            raise RuntimeError("Another PC was selected, so the game was not started")
        settings = self.stream_settings_for(require_guid(game_id, "game"))
        body: Dict[str, Any] = {"gameId": game_id, "display": display_of(settings), "screenMode": settings["screenMode"]}
        if request_id:
            body["requestId"] = require_guid(request_id, "request")
        if action_index is not None:
            body["actionIndex"] = int(action_index)
        return await self._call("POST", "/play", json=body)

    async def quit_game(self, game_id: str, run_id: str, force: bool):
        """The run id keeps a late answer to a question from closing the game after it was started again."""
        await self._call("POST", f"/games/{require_guid(game_id, 'game')}/quit", json={"runId": str(run_id), "force": bool(force)})

    async def install_game(self, game_id: str):
        await self._call("POST", f"/games/{require_guid(game_id, 'game')}/install")

    async def fetch_windows(self, game_id: str) -> Dict[str, Any]:
        return await self._call("GET", f"/games/{require_guid(game_id, 'game')}/windows")

    async def choose_window(self, game_id: str, program: Optional[str]) -> Dict[str, Any]:
        return await self._call("POST", f"/games/{require_guid(game_id, 'game')}/window", json={"program": program})

    async def get_play(self) -> Dict[str, Any]:
        return await self._call("GET", "/play")

    async def stream_now(self, request_id: Optional[str] = None) -> Dict[str, Any]:
        return await self._call_session("/play/stream-now", request_id)

    async def cancel_play(self, request_id: Optional[str] = None) -> Dict[str, Any]:
        return await self._call_session("/play/cancel", request_id)

    async def _call_session(self, path: str, request_id: Optional[str]) -> Dict[str, Any]:
        """With a request id the PC only acts on that start, never on someone else's."""
        if not request_id:
            return await self._call("POST", path)
        return await self._call("POST", path, json={"requestId": require_guid(request_id, "request")})

    # Saved filters, kept on the Deck for each PC

    def get_saved_filters(self) -> List[Dict[str, Any]]:
        profile = self._require_profile()
        filters = read_json(self.filters_file).get(profile.id, [])
        return filters if isinstance(filters, list) else []

    def _write_saved_filters(self, filters: List[Dict[str, Any]]):
        data = read_json(self.filters_file)
        data[self._require_profile().id] = filters
        write_json_atomic(self.filters_file, data)

    def save_filter(self, value: Dict[str, Any]) -> Dict[str, Any]:
        saved = clean_saved_filter(value)
        filters = self.get_saved_filters()
        index = next((i for i, item in enumerate(filters) if item.get("id") == saved["id"]), None)
        if index is None:
            filters.append(saved)
        else:
            filters[index] = saved
        self._write_saved_filters(filters)
        return saved

    def delete_filter(self, filter_id: str) -> List[Dict[str, Any]]:
        filters = [item for item in self.get_saved_filters() if item.get("id") != filter_id]
        self._write_saved_filters(filters)
        return filters

    # Moonlight

    def _custom_moonlight(self) -> str:
        """The user's own Moonlight, or an empty string for the Flatpak."""
        try:
            return check_moonlight_path(read_json(self.moonlight_file).get("path"))
        except ValueError:
            return ""

    def get_moonlight(self) -> Dict[str, Any]:
        path = self._custom_moonlight()
        installed = is_program(path) if path else any(
            (root / "app" / MOONLIGHT_APP).is_dir()
            for root in (Path("/var/lib/flatpak"), self.user_home / ".local/share/flatpak"))
        paired = None
        profile = self.get_active_profile()
        # A path can also lead to the Flatpak, through the launcher that Flatpak makes for each app.
        flatpak = not path or Path(path).name == MOONLIGHT_APP
        config = (self.user_home / (f".var/app/{MOONLIGHT_APP}/config" if flatpak else ".config")
                  / "Moonlight Game Streaming Project/Moonlight.conf")
        if installed and profile:
            try:
                paired = paired_in_moonlight(config.read_text(encoding="utf-8", errors="replace"), profile.host)
            except FileNotFoundError:
                paired = False
            except OSError:
                pass
        return {"installed": installed, "paired": paired, "path": path}

    def set_moonlight_path(self, path: str) -> Dict[str, Any]:
        """An empty path goes back to the Flatpak."""
        path = path.strip() if isinstance(path, str) else ""
        if path:
            path = check_moonlight_path(path)
            if not Path(path).is_file():
                raise ValueError("There is no file at that path")
            if not is_program(path):
                raise ValueError("That file cannot be run. Allow it to run in its properties, in desktop mode.")
        write_json_atomic(self.moonlight_file, {**read_json(self.moonlight_file), "path": path})
        return self.get_moonlight()

    def get_launch_options(self, stream_app: Optional[str] = None, game_id: Optional[str] = None,
                           display: Any = None, screen_mode: Optional[str] = None) -> Dict[str, str]:
        """Without a stream name the options just open Moonlight.

        display, screen_mode: what the PC was asked for at the start of the game.
        """
        path = self._custom_moonlight()
        if stream_app is None:
            return {"executable": path or FLATPAK, "options": moonlight_launch_options("", custom=bool(path))}
        settings = self.stream_settings_for(game_id)
        # The stream has to match the mode that the PC has, whatever was changed here since.
        try:
            settings.update(display_of(clean_stream_settings(display)))
        except ValueError:
            pass
        if screen_mode in SCREEN_MODES:
            settings["screenMode"] = screen_mode
        host = self._require_profile().host
        options = moonlight_launch_options(host, stream_app, settings, bool(path))
        self._stream_host = host
        return {"executable": path or FLATPAK, "options": options}

    def get_stream_settings(self) -> Dict[str, Any]:
        """The screen mode belongs to a PC, the rest is for all of them."""
        try:
            settings = clean_stream_settings(read_json(self.stream_file))
        except ValueError:
            settings = dict(STREAM_DEFAULTS)
        mode = read_json(self.screens_file).get(self.active_profile_id)
        return {**settings, "screenMode": mode if mode in SCREEN_MODES else STREAM_DEFAULTS["screenMode"]}

    def set_stream_settings(self, value: Dict[str, Any], profile_id: Optional[str] = None) -> Dict[str, Any]:
        """value: only what changed. profile_id: the PC that the screen mode was chosen for. Another may have been selected since."""
        if not isinstance(value, dict):
            raise ValueError("Those settings cannot be used")
        settings = clean_stream_settings({**self.get_stream_settings(), **value})
        mode = settings.pop("screenMode")
        write_json_atomic(self.stream_file, settings)
        profile_id = profile_id or self.active_profile_id
        if "screenMode" in value and profile_id in self.profiles:
            write_json_atomic(self.screens_file, {**read_json(self.screens_file), profile_id: mode})
        return self.get_stream_settings()

    # Per game, kept on the Deck for each PC

    def get_game_settings(self, game_id: str) -> Dict[str, Any]:
        """Only what the game has of its own. The rest comes from the settings for all games."""
        games = read_json(self.games_file).get(self._require_profile().id)
        try:
            return clean_partial_settings(games.get(game_id.lower()) if isinstance(games, dict) else None)
        except ValueError:
            return {}

    def set_game_settings(self, game_id: str, value: Optional[Dict[str, Any]], profile_id: Optional[str] = None) -> Dict[str, Any]:
        """profile_id: the PC that the game is on. Another may have been selected since."""
        game_id = require_guid(game_id, "game").lower()
        settings = clean_partial_settings(value) if value is not None else {}
        profile_id = profile_id or self._require_profile().id
        if profile_id not in self.profiles:
            raise ValueError("Saved profile was not found")
        data = read_json(self.games_file)
        games = data.get(profile_id)
        games = {key: item for key, item in games.items() if key != game_id} if isinstance(games, dict) else {}
        if settings:
            games[game_id] = settings
        write_json_atomic(self.games_file, {**data, profile_id: games})
        return settings

    def stream_settings_for(self, game_id: Optional[str]) -> Dict[str, Any]:
        return {**self.get_stream_settings(), **(self.get_game_settings(game_id) if game_id else {})}

    # Diagnostics

    async def save_diagnostics(self) -> str:
        """Writes a report to the Deck's home folder and returns its path. It holds no token or address."""
        moonlight = self.get_moonlight()
        profile = self.get_active_profile()
        lines = [
            "Playnite Decky, Steam Deck",
            f"Time: {time.strftime('%Y-%m-%d %H:%M:%S')}",
            f"Needs API: {API_VERSION}",
            f"Moonlight: {'custom location' if moonlight['path'] else 'Flatpak'}",
            f"Moonlight installed: {moonlight['installed']}",
            f"Moonlight paired: {'unknown' if moonlight['paired'] is None else moonlight['paired']}",
            f"Moonlight running: {bool(self._find_streams())}",
            f"Stream settings: {self.get_stream_settings()}",
            f"Secure connection: {bool(profile and profile.fingerprint)}",
            f"Can find the PC at a new address: {bool(profile and profile.host_id)}",
            f"Can wake the PC: {bool(self._wake_targets())}",
            "",
        ]
        try:
            lines.append((await self._call("GET", "/diagnostics"))["text"])
        except (RuntimeError, KeyError, TypeError):
            # The error would name the PC's address.
            lines.append("The PC did not send its part. Use Copy diagnostics in the extension's settings in Playnite.")
        path = self.user_home / DIAGNOSTICS_FILE
        path.write_text("\n".join(lines), encoding="utf-8")
        return str(path)

    def _find_streams(self) -> List[int]:
        data = read_json(self.moonlight_file)
        # The PC, or the choice of Moonlight, can have changed since the stream was started.
        owner = data.get("stream")
        hosts = [profile.host for profile in self.profiles.values()] + [
            self._stream_host, owner.get("host") if isinstance(owner, dict) else ""]
        programs = (self._custom_moonlight(), data.get("executable"))
        try:
            return find_streams([host for host in hosts if isinstance(host, str) and host], programs=[
                program for program in programs if isinstance(program, str) and program and program != FLATPAK])
        except OSError:
            return []

    def quit_stream(self) -> bool:
        """Asks Moonlight to end the stream, close the app in Sunshine and exit. False if it is not running.

        Moonlight exits on the spot at a second signal, which Steam's own way of closing it can cause.
        """
        asked = False
        for process in self._find_streams():
            try:
                os.kill(process, signal.SIGTERM)
                asked = True
            except OSError as error:
                logger.warning("Could not signal Moonlight: %s", error)
        return asked

    def get_shortcut(self) -> Dict[str, Any]:
        data = read_json(self.moonlight_file)
        app_id = data.get("appId")
        owner = data.get("stream")
        executable = data.get("executable")
        # A stream started for another PC says nothing about this one's session.
        same_pc = isinstance(owner, dict) and owner.get("profileId") == self.active_profile_id
        return {
            "appId": app_id if type(app_id) is int else 0,
            "pending": data.get("pending") is True,
            "sessionId": str(owner.get("sessionId") or "") if same_pc else "",
            "executable": executable if isinstance(executable, str) and executable else FLATPAK,
        }

    def set_shortcut(self, app_id: int, pending: bool, executable: str = FLATPAK):
        """executable: what the shortcut was made with, which a later choice of Moonlight does not change."""
        if executable != FLATPAK:
            executable = check_moonlight_path(executable)
        data = {**read_json(self.moonlight_file), "appId": int(app_id), "pending": bool(pending), "executable": executable}
        write_json_atomic(self.moonlight_file, data)

    def set_stream_session(self, session_id: str):
        profile = self.get_active_profile()
        owner = {"sessionId": str(session_id)[:64], "profileId": self.active_profile_id,
                 "host": self._stream_host or (profile.host if profile else "")}
        write_json_atomic(self.moonlight_file, {**read_json(self.moonlight_file), "stream": owner})
