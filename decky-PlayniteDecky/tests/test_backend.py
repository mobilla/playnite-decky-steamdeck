import unittest
import sys
from pathlib import Path
from tempfile import TemporaryDirectory
from unittest.mock import patch, MagicMock, AsyncMock
import asyncio

class ClientError(Exception):
    pass


class ContentTypeError(ClientError):
    pass


sys.modules["aiohttp"] = MagicMock(ClientError=ClientError, ContentTypeError=ContentTypeError)

sys.path.insert(0, str(Path(__file__).resolve().parents[1]))

from backend.src.main import Profile, PlayniteBackend, _parse_discovery_reply


class TestProfile(unittest.TestCase):
    def test_http_url(self):
        p = Profile("1", "Test", "192.168.1.1", 19821, "token123", False)
        self.assertEqual(p.base_url, "http://192.168.1.1:19821/api/v1")
        self.assertEqual(p.headers()["Authorization"], "Bearer token123")
        self.assertEqual(p.headers()["Content-Type"], "application/json")

    def test_https_url(self):
        p = Profile("1", "Test", "host.local", 443, "token456", True)
        self.assertEqual(p.base_url, "https://host.local:443/api/v1")


class TestDiscovery(unittest.TestCase):
    reply = b'{"service":"playnite-decky","name":"GAMING-PC","port":19821,"useSsl":false}'

    def test_accepts_a_reply_from_the_local_network(self):
        self.assertEqual(
            _parse_discovery_reply(self.reply, "192.168.1.20"),
            {"name": "GAMING-PC", "host": "192.168.1.20", "port": 19821, "use_ssl": False},
        )

    def test_ignores_public_senders_and_malformed_replies(self):
        self.assertIsNone(_parse_discovery_reply(self.reply, "8.8.8.8"))
        for data in (b"nonsense", b"[]", b'{"service":"other","name":"x","port":1,"useSsl":false}',
                     b'{"service":"playnite-decky","name":"x","port":"1","useSsl":false}'):
            self.assertIsNone(_parse_discovery_reply(data, "192.168.1.20"), data)


class TestPlayniteBackend(unittest.TestCase):
    def setUp(self):
        temp = self.enterContext(TemporaryDirectory())
        self.tmpdir = Path(temp)
        self.backend = PlayniteBackend(temp)

    def test_add_profile(self):
        p = self.backend.add_profile("Home", "192.168.1.10", 19821, "tok", False)
        self.assertEqual(p.name, "Home")
        self.assertEqual(p.host, "192.168.1.10")
        self.assertIn(p.id, [x["id"] for x in self.backend.get_profiles()])
        self.assertEqual(self.backend.active_profile_id, p.id)

    def test_set_active_profile(self):
        p1 = self.backend.add_profile("A", "1.1.1.1", 1, "t", False)
        p2 = self.backend.add_profile("B", "2.2.2.2", 2, "t", False)
        self.backend.set_active_profile(p1.id)
        self.assertEqual(self.backend.active_profile_id, p1.id)
        active = self.backend.get_active_profile()
        self.assertIsNotNone(active)
        self.assertEqual(active.name, "A")

    def test_get_profiles(self):
        self.backend.add_profile("X", "x", 1, "t", False)
        profiles = self.backend.get_profiles()
        self.assertEqual(len(profiles), 1)
        self.assertTrue(profiles[0]["active"])

    def test_persistence(self):
        self.backend.add_profile("P", "p", 9, "t", True)
        backend2 = PlayniteBackend(str(self.tmpdir))
        self.assertEqual(len(backend2.profiles), 1)
        self.assertEqual(backend2.profiles[list(backend2.profiles.keys())[0]].name, "P")
        self.assertEqual(backend2.active_profile_id, list(backend2.profiles.keys())[0])

    def test_no_active_profile(self):
        self.assertIsNone(self.backend.get_active_profile())

    def test_fetch_status_requires_profile(self):
        with self.assertRaisesRegex(Exception, "No active profile"):
            asyncio.run(self.backend.fetch_status())


class TestConnectionAndLibrary(unittest.IsolatedAsyncioTestCase):
    def setUp(self):
        self.backend = PlayniteBackend(self.enterContext(TemporaryDirectory()))
        self.response = MagicMock(status=200, content_type="application/json")
        self.response.json = AsyncMock()
        aiohttp = sys.modules["aiohttp"]
        self.session = aiohttp.ClientSession.return_value.__aenter__.return_value
        self.session.request = MagicMock()
        self.session.request.return_value.__aenter__.return_value = self.response

    async def test_failed_connection_keeps_saved_active_profile(self):
        saved = self.backend.add_profile("Saved", "saved", 19821, "working")
        self.response.status = 401
        self.response.json.return_value = {"error": "Invalid token"}
        with self.assertRaisesRegex(RuntimeError, "Check the bearer token"):
            await self.backend.connect_profile("New", "new", 19821, "wrong", False)

        reloaded = PlayniteBackend(self.backend.runtime_dir)
        self.assertEqual(self.backend.active_profile_id, saved.id)
        self.assertEqual(reloaded.active_profile_id, saved.id)
        self.assertEqual(len(reloaded.get_profiles()), 1)

    async def test_reconnecting_to_same_host_updates_profile_and_hides_token(self):
        saved = self.backend.add_profile("Saved", "saved", 19821, "old")
        self.response.json.return_value = {"status": "ok"}
        connected = await self.backend.connect_profile("Updated", "saved", 19821, "new", False)
        self.assertEqual(connected["id"], saved.id)
        self.assertNotIn("token", connected)
        self.assertEqual(len(self.backend.get_profiles()), 1)
        reloaded = PlayniteBackend(self.backend.runtime_dir)
        self.assertEqual(reloaded.get_active_profile().token, "new")

    async def test_library_passes_search_and_preset_and_raises_on_http_error(self):
        self.backend.add_profile("Saved", "saved", 19821, "working")
        self.response.status = 404
        self.response.json.return_value = {"error": "Preset not found"}
        with self.assertRaisesRegex(RuntimeError, "HTTP 404: Preset not found"):
            await self.backend.fetch_library(page=2, query="Portal & co", preset_id="old")
        args, kwargs = self.session.request.call_args
        self.assertEqual(args, ("GET", "http://saved:19821/api/v1/games"))
        self.assertEqual(kwargs["params"], {"page": "2", "pageSize": "100", "q": "Portal & co", "presetId": "old"})
        self.assertFalse(kwargs["allow_redirects"])

    async def test_pairing_saves_token_only_after_approval(self):
        self.response.json.return_value = {"requestId": "abc", "code": "0421", "hostName": "GAMING-PC"}
        started = await self.backend.start_pairing("PC", 19821, False)
        self.assertEqual(started, {"state": "pending", "code": "0421", "host": "pc"})

        self.response.json.return_value = {"state": "pending", "token": None}
        self.assertEqual((await self.backend.check_pairing())["state"], "pending")
        self.assertEqual(self.backend.get_profiles(), [])

        self.response.json.return_value = {"state": "approved", "token": "secret"}
        result = await self.backend.check_pairing()
        self.assertEqual(result["state"], "approved")
        self.assertNotIn("token", result["profile"])
        self.assertEqual((result["profile"]["name"], result["profile"]["host"]), ("GAMING-PC", "pc"))
        self.assertEqual(PlayniteBackend(self.backend.runtime_dir).get_active_profile().token, "secret")
        self.assertEqual((await self.backend.check_pairing())["state"], "none")

    async def test_denied_pairing_saves_nothing(self):
        self.response.json.return_value = {"requestId": "abc", "code": "0421"}
        await self.backend.start_pairing("pc", 19821, False)
        self.response.json.return_value = {"state": "denied", "token": None}
        self.assertEqual((await self.backend.check_pairing())["state"], "denied")
        self.assertEqual(self.backend.get_profiles(), [])
        self.assertEqual(self.backend.get_pairing(), {"state": "none"})


if __name__ == "__main__":
    unittest.main()
