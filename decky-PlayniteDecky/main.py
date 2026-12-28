import sys
from pathlib import Path
from typing import Optional, Dict, Any, List

import decky

# Decky loads main.py by pathname and only adds py_modules to the import path.
sys.path.insert(0, str(Path(__file__).resolve().parent))
from backend.src.main import PlayniteBackend

class Plugin:
    def __init__(self):
        self.backend = PlayniteBackend(runtime_dir=decky.DECKY_PLUGIN_RUNTIME_DIR)

    async def connect_profile(self, name: str, host: str, port: int, token: str, use_ssl: bool) -> Dict[str, Any]:
        return await self.backend.connect_profile(name, host, port, token, use_ssl)

    async def find_hosts(self) -> List[Dict[str, Any]]:
        return await self.backend.find_hosts()

    async def start_pairing(self, host: str, port: int, use_ssl: bool) -> Dict[str, Any]:
        return await self.backend.start_pairing(host, port, use_ssl)

    async def get_pairing(self) -> Dict[str, Any]:
        return self.backend.get_pairing()

    async def check_pairing(self) -> Dict[str, Any]:
        return await self.backend.check_pairing()

    async def cancel_pairing(self) -> Dict[str, Any]:
        return await self.backend.cancel_pairing()

    async def connect_saved_profile(self, profile_id: str) -> Dict[str, Any]:
        return await self.backend.connect_saved_profile(profile_id)

    async def get_profiles(self) -> List[Dict[str, Any]]:
        return self.backend.get_profiles()

    async def fetch_status(self) -> Dict[str, Any]:
        return await self.backend.fetch_status()

    async def fetch_library(self, params: Dict[str, Any]) -> Dict[str, Any]:
        return await self.backend.fetch_library(
            page=params.get("page", 1),
            page_size=params.get("pageSize", 100),
            query=params.get("query", ""),
            filter_json=params.get("filter", ""),
            preset_id=params.get("presetId", "")
        )

    async def fetch_game(self, game_id: str) -> Dict[str, Any]:
        return await self.backend.fetch_game(game_id)

    async def fetch_filters(self) -> Dict[str, Any]:
        return await self.backend.fetch_filters()

    async def fetch_presets(self) -> Dict[str, Any]:
        return await self.backend.fetch_presets()

    async def fetch_settings(self) -> Dict[str, Any]:
        return await self.backend.fetch_settings()

    async def fetch_platforms(self) -> Dict[str, Any]:
        return await self.backend.fetch_platforms()

    async def fetch_launchers(self, game_id: Optional[str] = None) -> Dict[str, Any]:
        return await self.backend.fetch_launchers(game_id)

    async def get_install_command(self, game_id: str) -> Dict[str, Any]:
        return await self.backend.get_install_command(game_id)

    async def get_launch_command(self, game_id: str) -> Dict[str, Any]:
        return await self.backend.get_launch_command(game_id)

    async def stream_launch(self, game_id: str) -> Dict[str, Any]:
        return await self.backend.stream_launch(game_id)
