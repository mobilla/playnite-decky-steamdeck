import sys
from pathlib import Path
from typing import Optional, Dict, Any, List

import decky

# Decky loads main.py by pathname and only adds py_modules to the import path.
sys.path.insert(0, str(Path(__file__).resolve().parent))
from backend.src.main import PlayniteBackend

class Plugin:
    def __init__(self):
        self.backend = PlayniteBackend(runtime_dir=decky.DECKY_PLUGIN_RUNTIME_DIR, user_home=decky.DECKY_USER_HOME)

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

    async def delete_profile(self, profile_id: str) -> List[Dict[str, Any]]:
        return self.backend.delete_profile(profile_id)

    async def fetch_status(self) -> Any:
        return await self.backend.fetch_status()

    async def fetch_library(self, query: Dict[str, Any]) -> Any:
        return await self.backend.fetch_library(query)

    async def fetch_game(self, game_id: str) -> Any:
        return await self.backend.fetch_game(game_id)

    async def fetch_actions(self, game_id: str) -> Any:
        return await self.backend.fetch_actions(game_id)

    async def fetch_filters(self) -> Any:
        return await self.backend.fetch_filters()

    async def fetch_presets(self) -> Any:
        return await self.backend.fetch_presets()

    async def fetch_sorts(self) -> Any:
        return await self.backend.fetch_sorts()

    async def fetch_image(self, game_id: str, kind: str, image_id: str, width: int) -> Any:
        return await self.backend.fetch_image(game_id, kind, image_id, width)

    async def start_play(self, game_id: str, action_index: Optional[int], request_id: str, profile_id: Optional[str] = None) -> Any:
        return await self.backend.start_play(game_id, action_index, request_id, profile_id)

    async def quit_game(self, game_id: str, run_id: str, force: bool) -> Any:
        return await self.backend.quit_game(game_id, run_id, force)

    async def install_game(self, game_id: str) -> Any:
        return await self.backend.install_game(game_id)

    async def fetch_windows(self, game_id: str) -> Any:
        return await self.backend.fetch_windows(game_id)

    async def choose_window(self, game_id: str, program: Optional[str]) -> Any:
        return await self.backend.choose_window(game_id, program)

    async def can_wake(self) -> bool:
        return self.backend.can_wake()

    async def wake_pc(self) -> Any:
        return await self.backend.wake_pc()

    async def save_diagnostics(self) -> str:
        return await self.backend.save_diagnostics()

    async def get_game_settings(self, game_id: str) -> Any:
        return self.backend.get_game_settings(game_id)

    async def set_game_settings(self, game_id: str, value: Optional[Dict[str, Any]], profile_id: Optional[str] = None) -> Any:
        return self.backend.set_game_settings(game_id, value, profile_id)

    async def get_play(self) -> Any:
        return await self.backend.get_play()

    async def stream_now(self, request_id: Optional[str]) -> Any:
        return await self.backend.stream_now(request_id)

    async def cancel_play(self, request_id: Optional[str]) -> Any:
        return await self.backend.cancel_play(request_id)

    async def get_saved_filters(self) -> Any:
        return self.backend.get_saved_filters()

    async def save_filter(self, value: Dict[str, Any]) -> Any:
        return self.backend.save_filter(value)

    async def delete_filter(self, filter_id: str) -> Any:
        return self.backend.delete_filter(filter_id)

    async def get_moonlight(self) -> Any:
        return self.backend.get_moonlight()

    async def set_moonlight_path(self, path: str) -> Any:
        return self.backend.set_moonlight_path(path)

    async def get_launch_options(self, stream_app: Optional[str] = None, game_id: Optional[str] = None, display: Any = None, screen_mode: Optional[str] = None) -> Any:
        return self.backend.get_launch_options(stream_app, game_id, display, screen_mode)

    async def get_stream_settings(self) -> Any:
        return self.backend.get_stream_settings()

    async def set_stream_settings(self, value: Dict[str, Any], profile_id: Optional[str] = None) -> Any:
        return self.backend.set_stream_settings(value, profile_id)

    async def quit_stream(self) -> Any:
        return self.backend.quit_stream()

    async def get_shortcut(self) -> Any:
        return self.backend.get_shortcut()

    async def set_shortcut(self, app_id: int, pending: bool, executable: str) -> Any:
        return self.backend.set_shortcut(app_id, pending, executable)

    async def set_stream_session(self, session_id: str) -> Any:
        return self.backend.set_stream_session(session_id)
