import asyncio
import hashlib
import json
import os
import shlex
import ssl
import sys
import unittest
from uuid import uuid4
from pathlib import Path
from tempfile import TemporaryDirectory
from unittest.mock import patch, MagicMock, AsyncMock

try:
    import aiohttp
except ImportError:
    # Most tests do without it. The ones that talk to a real server are skipped.
    class ClientError(Exception):
        pass

    class ClientConnectionError(ClientError):
        pass

    class ServerFingerprintMismatch(ClientConnectionError):
        pass

    class ClientSSLError(ClientConnectionError):
        pass

    class ContentTypeError(ClientError):
        pass

    aiohttp = None
    sys.modules["aiohttp"] = MagicMock(
        ClientError=ClientError, ClientConnectionError=ClientConnectionError, ClientSSLError=ClientSSLError,
        ServerFingerprintMismatch=ServerFingerprintMismatch, ContentTypeError=ContentTypeError)

sys.path.insert(0, str(Path(__file__).resolve().parents[1]))

from backend.src.main import (
    AddressError, ImageCache, Profile, PlayniteBackend, _parse_discovery_reply, clean_wake_targets, find_streams,
    identity_proof, library_params, moonlight_launch_options, paired_in_moonlight, pairing_code, read_fingerprint, send_wake,
)

GAME = "11111111-2222-3333-4444-555555555555"
DISPLAY = {"width": 1920, "height": 1080, "fps": 60}
DEFAULTS = {**DISPLAY, "hdr": None, "bitrate": 0, "audio": "", "audioOnPc": None, "screenMode": "resize"}
HOST_ID = "8e2f1c6e-6a6a-4f0d-9b5c-7a0d1f8b2c44"
OTHER_ID = "11111111-6a6a-4f0d-9b5c-7a0d1f8b2c44"
FINGERPRINT = "ab" * 32
DECK_ID = "22222222-3333-4444-5555-666666666666"
TOKEN = "12" * 32
PRESET = "aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee"


async def chunks(*parts):
    for part in parts:
        yield part


class TestProfile(unittest.TestCase):
    def test_legacy_profiles_have_no_authorization_headers(self):
        for use_ssl, fingerprint in ((False, ""), (True, ""), (False, FINGERPRINT)):
            p = Profile("1", "Test", "192.168.1.1", 19821, "token123", use_ssl,
                        fingerprint=fingerprint, deck_id=DECK_ID)
            self.assertEqual(p.base_url, "https://192.168.1.1:19821/api/v1")
            self.assertEqual(p.headers(), {"Content-Type": "application/json"})

    def test_paired_https_profile_only_authorizes_private_routes(self):
        p = Profile("1", "Test", "host.local", 443, TOKEN, True, fingerprint=FINGERPRINT, deck_id=DECK_ID)
        self.assertEqual(p.base_url, "https://host.local:443/api/v1")
        self.assertEqual(p.headers()["Authorization"], f"Bearer {TOKEN}")
        self.assertEqual(p.headers()["X-Playnite-Deck-Id"], DECK_ID)
        self.assertNotIn("Authorization", p.headers(public=True))


class TestDiscovery(unittest.TestCase):
    reply = b'{"service":"playnite-decky","name":"GAMING-PC","port":19821,"useSsl":true}'

    def test_accepts_a_reply_from_the_local_network(self):
        self.assertEqual(
            _parse_discovery_reply(self.reply, "192.168.1.20"),
            {"name": "GAMING-PC", "host": "192.168.1.20", "port": 19821, "use_ssl": True, "host_id": ""},
        )
        with_id = self.reply[:-1] + b',"hostId":"%s"}'
        self.assertEqual(_parse_discovery_reply(with_id % HOST_ID.upper().encode(), "192.168.1.20")["host_id"], HOST_ID)
        self.assertEqual(_parse_discovery_reply(with_id % b"../x", "192.168.1.20")["host_id"], "")

    def test_ignores_http_advertisements(self):
        self.assertIsNone(_parse_discovery_reply(self.reply.replace(b"true", b"false"), "192.168.1.20"))

    def test_ignores_public_senders_and_malformed_replies(self):
        self.assertIsNone(_parse_discovery_reply(self.reply, "8.8.8.8"))
        for data in (b"nonsense", b"[]", b'{"service":"other","name":"x","port":1,"useSsl":true}',
                     b'{"service":"playnite-decky","name":"x","port":"1","useSsl":true}'):
            self.assertIsNone(_parse_discovery_reply(data, "192.168.1.20"), data)


class TestPlayniteBackend(unittest.TestCase):
    def setUp(self):
        temp = self.enterContext(TemporaryDirectory())
        self.tmpdir = Path(temp)
        self.backend = PlayniteBackend(temp)

    def test_remember_profile(self):
        p = save_profile(self.backend, "Home", "192.168.1.10", 19821, "tok")
        self.assertEqual(p.name, "Home")
        self.assertEqual(p.host, "192.168.1.10")
        self.assertIn(p.id, [x["id"] for x in self.backend.get_profiles()])
        self.assertEqual(self.backend.active_profile_id, p.id)

    def test_set_active_profile(self):
        p1 = save_profile(self.backend, "A", "1.1.1.1", 1, "t")
        p2 = save_profile(self.backend, "B", "2.2.2.2", 2, "t")
        self.backend.set_active_profile(p1.id)
        self.assertEqual(self.backend.active_profile_id, p1.id)
        active = self.backend.get_active_profile()
        self.assertIsNotNone(active)
        self.assertEqual(active.name, "A")

    def test_get_profiles(self):
        save_profile(self.backend, "X", "x", 1, "t")
        profiles = self.backend.get_profiles()
        self.assertEqual(len(profiles), 1)
        self.assertTrue(profiles[0]["active"])

    def test_persistence(self):
        save_profile(self.backend, "P", "p", 9, "t")
        backend2 = PlayniteBackend(str(self.tmpdir))
        self.assertEqual(len(backend2.profiles), 1)
        self.assertEqual(backend2.profiles[list(backend2.profiles.keys())[0]].name, "P")
        self.assertEqual(backend2.active_profile_id, list(backend2.profiles.keys())[0])

    def test_no_active_profile(self):
        self.assertIsNone(self.backend.get_active_profile())

    def test_fetch_status_requires_profile(self):
        with self.assertRaisesRegex(Exception, "Connect to your PC first"):
            asyncio.run(self.backend.fetch_status())


def save_profile(backend, name, host, port, token, **changes):
    profile = Profile(str(uuid4()), name, host, port, token, True, fingerprint=FINGERPRINT, deck_id=DECK_ID)
    profile = profile.changed(**changes)
    backend._save_profiles({**backend.profiles, profile.id: profile}, profile.id)
    return profile


class TestConnectionAndLibrary(unittest.IsolatedAsyncioTestCase):
    def setUp(self):
        self.backend = PlayniteBackend(self.enterContext(TemporaryDirectory()))
        self.response = MagicMock(status=200, content_type="application/json")
        self.response.payload = {}
        self.response.content.iter_chunked = lambda size: chunks(json.dumps(self.response.payload).encode())
        self.session = self.enterContext(patch("backend.src.main.aiohttp.ClientSession")).return_value.__aenter__.return_value
        self.session.request = MagicMock()
        self.session.request.return_value.__aenter__.return_value = self.response
        self.enterContext(patch("backend.src.main.read_fingerprint", AsyncMock(return_value=FINGERPRINT)))

    async def test_failed_connection_keeps_saved_active_profile(self):
        saved = save_profile(self.backend, "Saved", "saved", 19821, "working")
        new = save_profile(self.backend, "New", "new", 19821, "revoked")
        self.backend.set_active_profile(saved.id)
        self.response.status = 401
        with self.assertRaisesRegex(RuntimeError, "Pair with it again"):
            await self.backend.connect_saved_profile(new.id)
        reloaded = PlayniteBackend(self.backend.runtime_dir)
        self.assertEqual(self.backend.active_profile_id, saved.id)
        self.assertEqual(reloaded.active_profile_id, saved.id)
        self.assertEqual(len(reloaded.get_profiles()), 2)

    async def test_an_old_extension_is_told_to_update(self):
        save_profile(self.backend, "Old", "old", 19821, "token")
        for reply in ({"status": "ok"}, {"status": "ok", "apiVersion": 4}, {"status": "ok", "apiVersion": "5"}):
            self.response.payload = reply
            with self.assertRaisesRegex(ValueError, "Update the Playnite extension on your PC"):
                await self.backend.fetch_status()

    async def test_library_passes_search_and_preset_and_raises_on_http_error(self):
        save_profile(self.backend, "Saved", "saved", 19821, "working")
        self.response.status = 404
        self.response.payload = {"error": "Preset not found"}
        with self.assertRaisesRegex(RuntimeError, "Preset not found"):
            await self.backend.fetch_library({"page": 2, "q": "Portal & co", "presetId": PRESET})
        args, kwargs = self.session.request.call_args
        self.assertEqual(args, ("GET", "https://saved:19821/api/v1/games"))
        self.assertEqual(kwargs["params"], {"page": "2", "pageSize": "60", "q": "Portal & co", "presetId": PRESET})
        self.assertFalse(kwargs["allow_redirects"])

    async def test_ids_are_checked_before_they_reach_a_path(self):
        save_profile(self.backend, "Saved", "saved", 19821, "working")
        for call in (self.backend.fetch_game("../settings"), self.backend.fetch_actions(GAME + "/x"),
                     self.backend.start_play("1"), self.backend.fetch_image("..", "cover", "c", 300)):
            with self.assertRaisesRegex(ValueError, "not valid"):
                await call
        self.session.request.assert_not_called()

    async def test_play_sends_the_action_only_when_one_was_chosen(self):
        save_profile(self.backend, "Saved", "saved", 19821, "working")
        self.response.payload = {"state": "starting"}
        await self.backend.start_play(GAME)
        self.assertEqual(self.session.request.call_args.kwargs["json"], {"gameId": GAME, "display": DISPLAY, "screenMode": "resize"})
        await self.backend.start_play(GAME, 0)
        self.assertEqual(self.session.request.call_args.kwargs["json"], {"gameId": GAME, "display": DISPLAY, "screenMode": "resize", "actionIndex": 0})

    async def test_images_are_fetched_once_per_cover_id(self):
        save_profile(self.backend, "Saved", "saved", 19821, "working")
        self.response.content_type = "image/jpeg"
        self.response.content_length = 3
        self.response.content.iter_chunked = lambda size: chunks(b"j", b"pg")
        url = await self.backend.fetch_image(GAME, "cover", "v1", 320)
        self.assertEqual(url, "data:image/jpeg;base64,anBn")
        self.assertEqual(await self.backend.fetch_image(GAME, "cover", "v1", 320), url)
        self.assertEqual(self.session.request.call_count, 1)
        await self.backend.fetch_image(GAME, "cover", "v2", 320)
        self.assertEqual(self.session.request.call_count, 2)

    async def test_an_oversized_image_is_dropped_while_it_is_still_arriving(self):
        save_profile(self.backend, "Saved", "saved", 19821, "working")
        self.response.content_type = "image/jpeg"
        self.response.content_length = None
        sent = []

        async def endless(size):
            while True:
                sent.append(size)
                yield b"x" * size

        self.response.content.iter_chunked = endless
        with self.assertRaisesRegex(RuntimeError, "unexpected image"):
            await self.backend.fetch_image(GAME, "cover", "v1", 320)
        self.assertEqual(len(sent), 129)  # just past 8 MiB in 64 KiB pieces

    async def test_play_cancel_and_stream_now_carry_the_request_id(self):
        save_profile(self.backend, "Saved", "saved", 19821, "working")
        self.response.payload = {"state": "starting"}
        await self.backend.start_play(GAME, None, PRESET)
        self.assertEqual(self.session.request.call_args.kwargs["json"], {"gameId": GAME, "display": DISPLAY, "screenMode": "resize", "requestId": PRESET})
        for call, path in ((self.backend.cancel_play, "cancel"), (self.backend.stream_now, "stream-now")):
            await call(PRESET)
            self.assertTrue(self.session.request.call_args.args[1].endswith(f"/play/{path}"))
            self.assertEqual(self.session.request.call_args.kwargs["json"], {"requestId": PRESET})
            await call(None)
            self.assertNotIn("json", self.session.request.call_args.kwargs)
            with self.assertRaisesRegex(ValueError, "not valid"):
                await call("abc")

    async def test_a_game_without_an_image_is_not_an_error(self):
        save_profile(self.backend, "Saved", "saved", 19821, "working")
        self.response.status = 404
        self.assertEqual(await self.backend.fetch_image(GAME, "cover", "v1", 320), "")

    async def test_authenticated_json_is_bounded_while_streaming(self):
        save_profile(self.backend, "Saved", "saved", 19821, TOKEN)
        consumed = []

        async def response_chunks(size):
            for part in (b'{"name":"', b'x' * 40, b'x' * 40, b'"}'):
                consumed.append(len(part))
                yield part

        self.response.content.iter_chunked = response_chunks
        with patch("backend.src.main.MAX_AUTHENTICATED_JSON_BYTES", 64):
            with self.assertRaisesRegex(RuntimeError, "unexpected reply"):
                await self.backend.fetch_presets()
        self.assertEqual(consumed, [9, 40, 40])

    async def test_pairing_saves_token_only_after_approval(self):
        request = self.enterContext(patch.object(self.backend, "_request", AsyncMock()))
        started = {"requestId": "abc", "nonce": "22" * 32, "hostName": "GAMING-PC", "hostId": HOST_ID, "apiVersion": 5}
        request.side_effect = [started, {}]
        shown = await self.backend.start_pairing("PC", 19821)
        first, second = [call.kwargs["json"] for call in request.call_args_list]
        self.assertEqual(first["commitment"], hashlib.sha256(second["nonce"].encode()).hexdigest())
        self.assertNotIn(second["nonce"], json.dumps(first))
        self.assertEqual(shown, {"state": "pending", "code": pairing_code("abc", second["nonce"], "22" * 32, FINGERPRINT), "host": "pc"})

        request.side_effect = [{"state": "pending", "token": None}]
        self.assertEqual((await self.backend.check_pairing())["state"], "pending")
        self.assertEqual(self.backend.get_profiles(), [])

        request.side_effect = [{"state": "approved", "token": TOKEN, "deckId": second["deckId"]}]
        result = await self.backend.check_pairing()
        self.assertEqual(result["state"], "approved")
        self.assertNotIn("token", result["profile"])
        self.assertEqual((result["profile"]["name"], result["profile"]["host"]), ("GAMING-PC", "pc"))
        saved = PlayniteBackend(self.backend.runtime_dir).get_active_profile()
        self.assertEqual((saved.token, saved.host_id, saved.deck_id), (TOKEN, HOST_ID, second["deckId"]))
        self.assertNotIn("deckId", result["profile"])
        self.assertEqual((await self.backend.check_pairing())["state"], "none")

    async def test_denied_pairing_saves_nothing(self):
        request = self.enterContext(patch.object(self.backend, "_request", AsyncMock()))
        request.side_effect = [{"requestId": "abc", "nonce": "22" * 32, "hostId": HOST_ID, "apiVersion": 5}, {}]
        await self.backend.start_pairing("pc", 19821)
        request.side_effect = [{"state": "denied", "token": None}]
        self.assertEqual((await self.backend.check_pairing())["state"], "denied")
        self.assertEqual(self.backend.get_profiles(), [])
        self.assertEqual(self.backend.get_pairing(), {"state": "none"})

    async def test_pairing_with_an_old_extension_says_to_update_and_takes_its_prompt_away(self):
        request = self.enterContext(patch.object(self.backend, "_request", AsyncMock()))
        request.side_effect = [{"requestId": "abc", "code": "0421", "hostName": "PC"}, {}]
        with self.assertRaisesRegex(RuntimeError, "Update the Playnite extension"):
            await self.backend.start_pairing("pc", 19821)
        self.assertEqual(request.call_args.args[2], "/pair/cancel")
        request.side_effect = AddressError("no", "refused")
        with self.assertRaisesRegex(RuntimeError, "Update the Playnite extension"):
            await self.backend.start_pairing("pc", 19821)
        for bad in ({"nonce": "2"}, {"nonce": 5}, {"hostId": "x"}, {"requestId": "a\nb"}):
            request.side_effect = [{"requestId": "abc", "nonce": "22" * 32, "hostId": HOST_ID, "apiVersion": 5, **bad}]
            with self.assertRaisesRegex(RuntimeError, "unexpected pairing reply"):
                await self.backend.start_pairing("pc", 19821)
        self.assertEqual(self.backend.get_pairing(), {"state": "none"})


# Made for these tests only, and used nowhere else.
CERTIFICATE = """-----BEGIN PRIVATE KEY-----
MIGHAgEAMBMGByqGSM49AgEGCCqGSM49AwEHBG0wawIBAQQgIGPksr7/whXchAhZ
OH64JPyYRzzMXeEoEGy7Mw8rbTOhRANCAASlz1qCqf2I8DO3H50cO33XFwITVOQi
arKgYrOOXgtxCkHjIgJXLmmOKg1Wb6HfklcqV0EAcuVFhAR+YEhRyOIA
-----END PRIVATE KEY-----
-----BEGIN CERTIFICATE-----
MIIBcDCCARagAwIBAgIUAOTdcVgPW5dygh8tct8A2/jHFacwCgYIKoZIzj0EAwIw
HTEbMBkGA1UEAwwSUGxheW5pdGVEZWNreSB0ZXN0MCAXDTI2MTIzMDAxMjA1NloY
DzIxMjYxMjA2MDEyMDU2WjAdMRswGQYDVQQDDBJQbGF5bml0ZURlY2t5IHRlc3Qw
WTATBgcqhkjOPQIBBggqhkjOPQMBBwNCAASlz1qCqf2I8DO3H50cO33XFwITVOQi
arKgYrOOXgtxCkHjIgJXLmmOKg1Wb6HfklcqV0EAcuVFhAR+YEhRyOIAozIwMDAd
BgNVHQ4EFgQU5LqxL5a239NYD9Ff/TtsYCrk9FIwDwYDVR0TAQH/BAUwAwEB/zAK
BggqhkjOPQQDAgNIADBFAiEAhizNdX/TlxehbQmkPjWfSqsmZ+4qBrhcXWHCX6b0
NvICIEPIvzfVADkK/unLZONQmNfdaEqmVj0x0kXllqg2YDR3
-----END CERTIFICATE-----
"""
OTHER_CERTIFICATE = """-----BEGIN PRIVATE KEY-----
MIGHAgEAMBMGByqGSM49AgEGCCqGSM49AwEHBG0wawIBAQQgIpeXmTo7xZ9mshCO
QLHuTw8TGLIoaVqJJusyLq8q9f2hRANCAARfaruEYvSDNlx6bilFJUhUfmw9Ylat
8gRIsJLwc3Ax4M2iVPdgVhoee3LDHJ/EK3dq1+j3qjyKamSNoYLMHZM7
-----END PRIVATE KEY-----
-----BEGIN CERTIFICATE-----
MIIBcDCCARagAwIBAgIUBpueC9TZ/Dxc4O5XQkMVybnrL94wCgYIKoZIzj0EAwIw
HTEbMBkGA1UEAwwSUGxheW5pdGVEZWNreSB0ZXN0MCAXDTI2MTIzMDAxMjA1NloY
DzIxMjYxMjA2MDEyMDU2WjAdMRswGQYDVQQDDBJQbGF5bml0ZURlY2t5IHRlc3Qw
WTATBgcqhkjOPQIBBggqhkjOPQMBBwNCAARfaruEYvSDNlx6bilFJUhUfmw9Ylat
8gRIsJLwc3Ax4M2iVPdgVhoee3LDHJ/EK3dq1+j3qjyKamSNoYLMHZM7ozIwMDAd
BgNVHQ4EFgQUhygbxP15jLOxIDuVwOiz6K0CK54wDwYDVR0TAQH/BAUwAwEB/zAK
BggqhkjOPQQDAgNIADBFAiBlbjDClrWhxd9t/vVSSXQrkfQeXz6nx0A68WYkwJcT
FQIhANlfaE6IuYWejcYqwjOsL1G735sd9Ig4QHaUsb7pEFJT
-----END CERTIFICATE-----
"""


class FakePC:
    """The extension's side, on a real port. seen holds everything that reached it in the clear."""

    def __init__(self, certificate="", token=TOKEN, host_id=HOST_ID, version=5):
        self.certificate, self.token, self.host_id, self.version = certificate, token, host_id, version
        self.seen = b""
        self.deck_id = DECK_ID
        self.pairing = {}
        self.fingerprint = hashlib.sha256(ssl.PEM_cert_to_DER_cert(
            certificate[certificate.index("-----BEGIN CERT"):])).hexdigest() if certificate else ""

    async def start(self, port=0):
        context = None
        if self.certificate:
            context = ssl.SSLContext(ssl.PROTOCOL_TLS_SERVER)
            with TemporaryDirectory() as directory:
                file = Path(directory, "certificate.pem")
                file.write_text(self.certificate)
                context.load_cert_chain(file)
        self.server = await asyncio.start_server(self.serve, "127.0.0.1", port, ssl=context)
        self.port = self.server.sockets[0].getsockname()[1]
        return self

    async def stop(self):
        self.server.close()
        await self.server.wait_closed()

    @property
    def found(self):
        return {"name": "PC", "host": "127.0.0.1", "port": self.port, "use_ssl": bool(self.certificate), "host_id": self.host_id}

    async def serve(self, reader, writer):
        try:
            head = await reader.readuntil(b"\r\n\r\n")
            self.seen += head
            lines = head.decode().split("\r\n")
            headers = {name.lower(): value for name, _, value in (line.partition(": ") for line in lines[1:])}
            body = await reader.readexactly(int(headers.get("content-length", 0)))
            self.seen += body
            method, target, _ = lines[0].split(" ")
            status, answer = self.answer(target.partition("?")[0], headers.get("authorization"), json.loads(body or b"{}"))
            if headers.get("authorization") and headers.get("x-playnite-deck-id") != self.deck_id:
                status, answer = 401, {"error": "Unknown Deck"}
            data = json.dumps(answer).encode()
            writer.write(f"HTTP/1.1 {status} X\r\nContent-Type: application/json\r\nContent-Length: {len(data)}\r\n"
                         "Connection: close\r\n\r\n".encode() + data)
            await writer.drain()
        except (asyncio.IncompleteReadError, OSError, ValueError):
            pass
        finally:
            writer.close()

    def answer(self, path, authorization, body):
        path = path.removeprefix("/api/v1")
        if path == "/identify":
            if body.get("deckId") != self.deck_id:
                return 401, {"error": "Pair with this PC again."}
            return 200, {"hostId": self.host_id, "hostName": "PC",
                         "proof": identity_proof(self.token, self.deck_id, body["nonce"], self.host_id, self.fingerprint)}
        if path == "/pair/request":
            self.pairing = {"commitment": body["commitment"]}
            return 200, {"requestId": "ABC", "nonce": "22" * 32, "hostName": "PC", "hostId": self.host_id, "apiVersion": self.version}
        if path == "/pair/confirm":
            if hashlib.sha256(body["nonce"].encode()).hexdigest() != self.pairing["commitment"]:
                return 400, {"error": "The codes do not belong together"}
            self.pairing["code"] = pairing_code("ABC", body["nonce"], "22" * 32, self.fingerprint)
            self.pairing["deck_id"] = body["deckId"]
            return 200, {}
        if path == "/pair/status":
            self.deck_id = self.pairing["deck_id"]
            return 200, {"state": "approved", "token": self.token, "deckId": self.deck_id}
        if path == "/pair/cancel":
            return 200, {}
        if authorization != f"Bearer {self.token}":
            return 401, {"error": "Invalid token"}
        return 200, {"status": "ok", "apiVersion": self.version, "hostId": self.host_id,
                     "wake": [{"mac": "10:FF:E0:3A:00:01", "broadcast": "192.168.1.255"}]}


class TestContract(unittest.TestCase):
    """The numbers that the extension must give too."""

    def test_pairing_code(self):
        deck, pc = "11" * 32, "22" * 32
        self.assertEqual(pairing_code("00112233445566778899AABBCCDDEEFF", deck, pc, FINGERPRINT), "9242")
        self.assertEqual(pairing_code("00112233445566778899AABBCCDDEEFF", deck, pc, ""), "1482")
        self.assertEqual(hashlib.sha256(deck.encode()).hexdigest(), "3138bb9bc78df27c473ecfd1410f7bd45ebac1f59cf3ff9cfe4db77aab7aedd3")

    def test_identity_proof(self):
        self.assertEqual(identity_proof("token", DECK_ID, "11" * 32, HOST_ID, FINGERPRINT),
                         "0ef02e2eb61e56047fb6fc2e86d2963413b0001fdfd02606308fa044bbfcc064")


@unittest.skipIf(aiohttp is None, "needs aiohttp")
class TestSecureConnection(unittest.IsolatedAsyncioTestCase):
    def setUp(self):
        # The servers here get requests that they cannot make sense of, on purpose.
        self.enterContext(patch("asyncio.log.logger.error"))
        self.directory = self.enterContext(TemporaryDirectory())
        self.backend = PlayniteBackend(self.directory)
        self.discover = self.enterContext(patch("backend.src.main.discover_hosts", return_value=[]))

    async def pc(self, *arguments, port=0, **options):
        pc = await FakePC(*arguments, **options).start(port)
        self.addAsyncCleanup(pc.stop)
        return pc

    async def closed_port(self):
        pc = await FakePC().start()
        await pc.stop()
        return pc.port

    def save(self, port, token=TOKEN, **options):
        options.setdefault("fingerprint", FakePC(CERTIFICATE).fingerprint)
        return save_profile(self.backend, "PC", "127.0.0.1", port, token, **options)

    async def test_the_certificate_is_read_without_blocking_or_waiting_long(self):
        pc = await self.pc(CERTIFICATE)
        self.assertEqual(await read_fingerprint("127.0.0.1", pc.port), pc.fingerprint)
        self.assertEqual(pc.seen, b"")
        async def ignore(reader, writer):
            await reader.read()
            writer.close()
            await writer.wait_closed()

        async with await asyncio.start_server(ignore, "127.0.0.1", 0) as mute:
            with self.assertRaisesRegex(AddressError, "timed out"):
                await read_fingerprint("127.0.0.1", mute.sockets[0].getsockname()[1], timeout=0.2)

    async def test_another_certificate_never_gets_the_token(self):
        impostor = await self.pc(OTHER_CERTIFICATE)
        self.save(impostor.port, host_id=HOST_ID, fingerprint=FakePC(CERTIFICATE).fingerprint)
        with self.assertRaisesRegex(RuntimeError, "certificate of PC has changed. Pair"):
            await self.backend.fetch_status()
        self.assertEqual(impostor.seen, b"")
        self.assertFalse(self.backend.can_wake())
        # Not over plain http either, whatever it says about itself.
        plain = await self.pc()
        self.discover.return_value = [impostor.found, plain.found, {**plain.found, "use_ssl": True}]
        with self.assertRaisesRegex(RuntimeError, "certificate of PC has changed"):
            await self.backend.fetch_status()
        self.assertEqual((impostor.seen, plain.seen), (b"", b""))
        # The right one works, whatever its name and issuer.
        right = await self.pc(CERTIFICATE)
        self.save(right.port, fingerprint=right.fingerprint)
        self.assertEqual((await self.backend.fetch_status())["status"], "ok")

    async def test_unpinned_profile_never_connects_even_if_the_token_matches(self):
        pc = await self.pc(CERTIFICATE)
        for use_ssl in (True, False):
            self.save(pc.port, fingerprint="", use_ssl=use_ssl)
            for call in (self.backend.fetch_status, self.backend.fetch_presets, self.backend.get_play):
                with self.assertRaisesRegex(RuntimeError, "Pair with PC again"):
                    await call()
        self.assertEqual(pc.seen, b"")

    async def test_manually_entered_plain_http_address_is_never_used_for_pairing(self):
        plain = await self.pc()
        with self.assertRaisesRegex(AddressError, "Set up Windows"):
            await self.backend.start_pairing("127.0.0.1", plain.port)
        self.assertNotIn(b"/api/v1", plain.seen)
        self.assertEqual(self.backend.get_profiles(), [])

    async def test_revoked_deck_is_told_to_pair_again_and_identify_never_sends_a_token(self):
        pc = await self.pc(CERTIFICATE)
        saved = self.save(pc.port, host_id=HOST_ID)
        pc.deck_id = OTHER_ID
        with self.assertRaisesRegex(AddressError, "Pair with it again"):
            await self.backend._identify(saved)
        self.assertIn(DECK_ID.encode(), pc.seen)
        self.assertNotIn(TOKEN.encode(), pc.seen)
        self.assertNotIn(b"authorization", pc.seen.lower())
        with self.assertRaisesRegex(AddressError, "Pair with it again"):
            await self.backend.fetch_status()
        self.discover.assert_not_called()

    async def test_a_known_pc_is_not_saved_again_with_every_status(self):
        pc = await self.pc(CERTIFICATE)
        saved = self.save(pc.port, host_id=HOST_ID)
        await self.backend.fetch_status()
        self.assertIs(self.backend.get_active_profile(), saved)

    async def test_a_slow_connection_does_not_undo_a_later_choice(self):
        pc = await self.pc(CERTIFICATE)
        first = self.save(pc.port, host_id=HOST_ID)
        second = save_profile(self.backend, "B", "b", 1, "t")
        self.backend.set_active_profile(first.id)
        check = self.backend._check_status

        async def slow(profile):
            status = await check(profile)
            self.backend.set_active_profile(second.id)
            return status

        with patch.object(self.backend, "_check_status", slow), self.assertRaisesRegex(RuntimeError, "Another PC was selected"):
            await self.backend.connect_saved_profile(first.id)
        self.assertEqual(self.backend.active_profile_id, second.id)

    async def test_pairing_pins_the_certificate(self):
        pc = await self.pc(CERTIFICATE)
        shown = await self.backend.start_pairing("127.0.0.1", pc.port)
        self.assertEqual(shown["code"], pc.pairing["code"])
        self.assertEqual((await self.backend.check_pairing())["profile"]["secure"], True)
        reloaded = PlayniteBackend(self.directory).get_active_profile()
        self.assertEqual((reloaded.fingerprint, reloaded.host_id, reloaded.use_ssl), (pc.fingerprint, HOST_ID, True))
        self.assertNotIn(b"authorization", pc.seen.lower())
        # Changed between the first request and the rest.
        await self.backend.start_pairing("127.0.0.1", pc.port)
        await pc.stop()
        impostor = await self.pc(OTHER_CERTIFICATE, port=pc.port)
        with self.assertRaisesRegex(RuntimeError, "has changed"):
            await self.backend.check_pairing()
        self.assertEqual(impostor.seen, b"")

    async def test_a_pc_with_a_new_address_is_found_and_keeps_what_was_saved_for_it(self):
        pc = await self.pc(CERTIFICATE)
        saved = self.save(await self.closed_port(), host_id=HOST_ID)
        kept = self.backend.save_filter({"name": "RPGs"})
        impostor = await self.pc(OTHER_CERTIFICATE, token="guess")
        other = await self.pc(CERTIFICATE, host_id=OTHER_ID)
        self.discover.return_value = [impostor.found, other.found, pc.found]
        connected = await self.backend.connect_saved_profile(saved.id)
        self.assertEqual((connected["id"], connected["port"], connected["active"]), (saved.id, pc.port, True))
        self.assertEqual(self.backend.get_saved_filters(), [kept])
        self.assertEqual(PlayniteBackend(self.directory).get_active_profile().port, pc.port)
        self.assertFalse(self.backend.unreachable)
        self.assertEqual((impostor.seen, other.seen), (b"", b""))
        proof_request = pc.seen.split(b"GET /api/v1/status", 1)[0]
        self.assertIn(b"/identify", proof_request)
        self.assertNotIn(TOKEN.encode(), proof_request)

    async def test_another_pc_at_the_saved_address_becomes_a_second_pc_if_paired(self):
        other = await self.pc(OTHER_CERTIFICATE, host_id=OTHER_ID)
        pc = await self.pc(CERTIFICATE)
        saved = self.save(other.port, host_id=HOST_ID)
        with self.assertRaisesRegex(RuntimeError, "certificate of PC has changed"):
            await self.backend.fetch_status()
        await self.backend.start_pairing("127.0.0.1", other.port)
        self.assertNotEqual((await self.backend.check_pairing())["profile"]["id"], saved.id)
        self.assertEqual(self.backend.profiles[saved.id].token, TOKEN)
        self.discover.return_value = [pc.found]
        self.assertEqual((await self.backend.connect_saved_profile(saved.id))["port"], pc.port)
        self.assertEqual(len(self.backend.profiles), 2)

    async def test_legacy_http_profile_keeps_settings_and_id_when_paired_again(self):
        pc = await self.pc(CERTIFICATE)
        saved = self.save(pc.port)
        kept = self.backend.save_filter({"name": "RPGs"})
        self.backend.set_stream_settings({"width": 1920, "height": 1080, "fps": 90})
        self.backend.profiles_file.write_text(json.dumps({"active_profile_id": saved.id, "profiles": [
            {"id": saved.id, "name": "PC", "host": "127.0.0.1", "port": pc.port, "token": "legacy", "use_ssl": False}]}))
        self.backend = PlayniteBackend(self.directory)
        self.assertEqual(self.backend.get_active_profile().id, saved.id)
        self.assertFalse(self.backend.get_profiles()[0]["secure"])
        self.assertEqual(json.loads(self.backend.profiles_file.read_text())["profiles"][0]["token"], "")
        with self.assertRaisesRegex(RuntimeError, "Pair with PC again"):
            await self.backend.fetch_status()
        self.assertEqual(pc.seen, b"")
        await self.backend.start_pairing("127.0.0.1", pc.port)
        result = await self.backend.check_pairing()
        self.assertEqual(result["profile"]["id"], saved.id)
        self.assertTrue(result["profile"]["secure"])
        self.assertNotIn(b"legacy", pc.seen)
        self.assertEqual(self.backend.get_saved_filters(), [kept])
        self.assertEqual(self.backend.get_stream_settings()["fps"], 90)
        reloaded = PlayniteBackend(self.directory).get_active_profile()
        self.assertEqual((reloaded.token, reloaded.fingerprint, reloaded.deck_id), (TOKEN, pc.fingerprint, pc.deck_id))

    async def test_pairing_retry_after_reload_reuses_the_id_for_only_that_pc(self):
        pc = await self.pc(CERTIFICATE)
        await self.backend.start_pairing("127.0.0.1", pc.port)
        expected = pc.pairing["deck_id"]
        self.backend = PlayniteBackend(self.directory)
        await self.backend.start_pairing("127.0.0.1", pc.port)
        self.assertEqual(pc.pairing["deck_id"], expected)
        await self.backend.check_pairing()
        self.assertEqual(self.backend.get_active_profile().deck_id, expected)
        self.assertNotEqual(self.backend._pairing_deck_id(OTHER_ID), expected)

    async def test_a_sleeping_pc_is_searched_for_once_and_can_be_woken(self):
        saved = self.save(await self.closed_port(), host_id=HOST_ID)
        self.backend._remember_wake(saved, [TestWake.TARGET])
        check = self.backend._check_status
        attempted = asyncio.Barrier(3)

        async def check_together(profile):
            try:
                return await check(profile)
            except AddressError:
                # A mocked discovery can finish before another socket reports its failure.
                await attempted.wait()
                raise

        with patch.object(self.backend, "_check_status", check_together):
            results = await asyncio.gather(*(self.backend.fetch_status() for _ in range(3)), return_exceptions=True)
        self.assertTrue(all("Could not reach 127.0.0.1" in str(result) for result in results), results)
        self.assertEqual(self.discover.call_count, 1)
        self.assertTrue(self.backend.can_wake())
        self.assertEqual(self.backend._searches, {})
        with self.assertRaises(RuntimeError):
            await self.backend.start_pairing("127.0.0.1", saved.port)
        self.assertTrue(self.backend.can_wake())

    async def test_a_profile_that_is_deleted_or_changed_during_the_search_stays_so(self):
        pc = await self.pc(CERTIFICATE)
        for change in (lambda saved: self.backend.delete_profile(saved.id),
                       lambda saved: self.backend._remember(saved.changed(token="new", port=1))):
            saved = self.save(await self.closed_port(), host_id=HOST_ID)
            loop = asyncio.get_running_loop()

            def discover():
                asyncio.run_coroutine_threadsafe(asyncio.to_thread(lambda: None), loop).result()
                loop.call_soon_threadsafe(change, saved)
                return [pc.found]

            self.discover.side_effect = discover
            with self.assertRaises(Exception):
                await self.backend.connect_saved_profile(saved.id)
            now = self.backend.profiles.get(saved.id)
            self.assertIn((now and (now.token, now.port)), (None, ("new", 1)))
            self.assertEqual(json.loads(self.backend.profiles_file.read_text())["profiles"],
                             [] if now is None else [{"id": saved.id, "name": "PC", "host": "127.0.0.1", "port": 1, "token": "new",
                                                      "use_ssl": True, "host_id": HOST_ID, "fingerprint": pc.fingerprint, "deck_id": DECK_ID}])

    async def test_a_stranger_cannot_send_an_endless_answer(self):
        pc = await self.pc(CERTIFICATE)
        pc.answer = lambda *arguments: (200, {"hostId": HOST_ID, "proof": "x" * 100000})
        with self.assertRaisesRegex(RuntimeError, "unexpected reply"):
            await self.backend.start_pairing("127.0.0.1", pc.port)
        with self.assertRaisesRegex(RuntimeError, "unexpected reply"):
            await self.backend._identify(self.save(pc.port))


class TestDelete(unittest.IsolatedAsyncioTestCase):
    def setUp(self):
        self.directory = self.enterContext(TemporaryDirectory())
        self.backend = PlayniteBackend(self.directory)

    def fill(self, name):
        profile = save_profile(self.backend, name, "same-host", 1, "t")
        self.backend.save_filter({"name": name})
        self.backend.set_game_settings(GAME, {"fps": 30})
        self.backend.set_stream_settings({**DEFAULTS, "screenMode": "leave"})
        self.backend._remember_wake(profile, [TestWake.TARGET])
        self.backend.set_stream_session(name)
        return profile

    async def test_everything_of_that_pc_goes_and_nothing_of_another(self):
        first, second = self.fill("A"), self.fill("B")
        self.backend.pairing = {"profile": first, "request_id": "x", "code": "1234"}
        self.backend.set_shortcut(7, False, "/usr/bin/flatpak")
        self.assertEqual([item["id"] for item in self.backend.delete_profile(first.id)], [second.id])
        self.assertEqual(self.backend.active_profile_id, second.id)
        self.assertEqual(self.backend.get_shortcut()["sessionId"], "B")
        self.assertEqual(self.backend.get_saved_filters()[0]["name"], "B")
        self.assertEqual(self.backend.get_pairing()["state"], "pending")
        self.assertFalse(any(first.id in file.read_text() for file in Path(self.directory).glob("*.json")))
        self.backend.unreachable = True
        self.assertEqual(self.backend.delete_profile(second.id), [])
        self.assertEqual(self.backend.delete_profile(second.id), [])
        reloaded = PlayniteBackend(self.directory)
        self.assertIsNone(reloaded.get_active_profile())
        self.assertFalse(self.backend.can_wake())
        self.assertEqual(reloaded.get_shortcut()["appId"], 7)
        self.assertEqual(reloaded.get_stream_settings()["screenMode"], "resize")
        self.assertFalse(any(second.id in file.read_text() for file in Path(self.directory).glob("*.json")))

    async def test_an_answer_that_was_on_its_way_does_not_bring_it_back(self):
        profile = self.fill("A")

        async def answer(*arguments, **options):
            self.backend.delete_profile(profile.id)
            return {"status": "ok", "apiVersion": 5, "hostId": HOST_ID, "wake": [TestWake.TARGET]}

        with patch.object(self.backend, "_request", answer), self.assertRaisesRegex(ValueError, "not found"):
            await self.backend.connect_saved_profile(profile.id)
        self.assertEqual(self.backend.get_profiles(), [])
        self.assertFalse(any(profile.id in file.read_text() for file in Path(self.directory).glob("*.json")))


class TestQuery(unittest.TestCase):
    def test_nothing_empty_is_sent(self):
        self.assertEqual(library_params({"presetId": "", "q": "  ", "conditions": [], "sort": "", "sortAscending": True,
                                         "installed": False}), {"page": "1", "pageSize": "60"})

    def test_filters_sort_and_installed(self):
        condition = {"field": "genres", "operator": "any", "value": ["RPG", "Action"]}
        params = library_params({"installed": True, "conditions": [condition], "sort": "Playtime", "sortAscending": False})
        self.assertEqual(params["installed"], "true")
        self.assertEqual(params["filter"], '{"filters":[{"field":"genres","operator":"any","value":["RPG","Action"]}]}')
        self.assertEqual((params["sort"], params["sortAscending"]), ("Playtime", "false"))


class TestMoonlight(unittest.TestCase):
    def test_launch_options(self):
        self.assertEqual(moonlight_launch_options("192.168.1.5", "Desktop"),
                         'run com.moonlight_stream.Moonlight --quit-after stream 192.168.1.5 "Desktop" --resolution 1920x1080'
                         ' --fps 60 --game-optimization')
        self.assertIn('--resolution 2560x1440 --fps 120', moonlight_launch_options(
            "pc", "Desktop", {"width": 2560, "height": 1440, "fps": 120}))
        self.assertIn(' stream fe80::1 "My Desktop"', moonlight_launch_options("[fe80::1]", "My Desktop"))
        self.assertEqual(moonlight_launch_options(""), "run com.moonlight_stream.Moonlight")

    def test_launch_options_reject_anything_a_shell_or_steam_would_interpret(self):
        for app in ("", "%command%", "a %COMMAND% b", 'x" ; rm -rf ~ "', "$(reboot)", "`id`", "a\\", "a\nb", "-x"):
            with self.assertRaises(ValueError, msg=repr(app)):
                moonlight_launch_options("pc", app)
        for host in ("", "-pc", "pc;reboot", "a b", "%command%", "$(x)"):
            with self.assertRaises(ValueError, msg=host):
                moonlight_launch_options(host, "Desktop")

    def test_pairing_is_read_from_moonlights_hosts(self):
        config = """[General]
width=1280
[hosts]
1\\hostname=GAMING-PC
1\\localaddress=192.168.1.5
1\\srvcert=@ByteArray(x)
2\\hostname=OTHER
size=2
"""
        self.assertIs(paired_in_moonlight(config, "192.168.1.5"), True)
        self.assertIs(paired_in_moonlight(config, "gaming-pc"), True)
        self.assertIs(paired_in_moonlight(config, "other"), False)
        self.assertIsNone(paired_in_moonlight(config, "10.0.0.9"))
        self.assertIs(paired_in_moonlight("[General]\n", "pc"), False)

    def test_installed_flatpak_and_shortcut_id(self):
        home = Path(self.enterContext(TemporaryDirectory()))
        backend = PlayniteBackend(self.enterContext(TemporaryDirectory()), user_home=str(home))
        save_profile(backend, "PC", "pc", 19821, "t")
        if not Path("/var/lib/flatpak/app/com.moonlight_stream.Moonlight").is_dir():
            self.assertEqual(backend.get_moonlight(), {"installed": False, "paired": None, "path": ""})
        (home / ".local/share/flatpak/app/com.moonlight_stream.Moonlight").mkdir(parents=True)
        self.assertEqual(backend.get_moonlight(), {"installed": True, "paired": False, "path": ""})
        self.assertEqual(backend.get_shortcut(), {"appId": 0, "pending": False, "sessionId": "", "executable": "/usr/bin/flatpak"})
        backend.set_shortcut(3123456789, True)
        backend.set_stream_session("session-1")
        backend.set_shortcut(3123456789, False)
        reloaded = PlayniteBackend(str(backend.runtime_dir))
        self.assertEqual(reloaded.get_shortcut(), {
            "appId": 3123456789, "pending": False, "sessionId": "session-1", "executable": "/usr/bin/flatpak"})
        # Another PC's session says nothing about the stream.
        save_profile(reloaded, "Other", "other", 19821, "t")
        self.assertEqual(reloaded.get_shortcut()["sessionId"], "")


    def test_stream_settings_are_kept_and_checked(self):
        directory = self.enterContext(TemporaryDirectory())
        backend = PlayniteBackend(directory)
        save_profile(backend, "A", "pc", 1, "t")
        self.assertEqual(backend.get_stream_settings(), DEFAULTS)
        backend.set_stream_settings({"width": 1280, "height": 800, "fps": 90, "other": 1})
        for bad in (None, {"width": "1920; reboot", "height": 1080, "fps": 60}, {"width": 1920, "height": 1080, "fps": 0},
                    {"width": True, "height": 1080, "fps": 60}, {**DISPLAY, "hdr": "yes"}, {**DISPLAY, "bitrate": 499},
                    {**DISPLAY, "audio": "stereo; reboot"}, {**DISPLAY, "audioOnPc": 1}, {**DISPLAY, "screenMode": "x"}):
            with self.assertRaises(ValueError):
                backend.set_stream_settings(bad)
        self.assertIn("--resolution 1280x800 --fps 90", PlayniteBackend(directory).get_launch_options("Desktop")["options"])
        full = {"width": 1280, "height": 800, "fps": 90, "hdr": False, "bitrate": 20000, "audio": "5.1-surround",
                "audioOnPc": True, "screenMode": "virtual"}
        self.assertEqual(backend.set_stream_settings(full), full)
        first = backend.active_profile_id
        # The screen mode belongs to one PC.
        save_profile(backend, "B", "other", 1, "t")
        self.assertEqual(backend.get_stream_settings(), {**full, "screenMode": "resize"})
        backend.set_active_profile(first)
        self.assertEqual(PlayniteBackend(directory).get_stream_settings(), full)
        # Written by an older version.
        backend.stream_file.write_text('{"width": 1280, "height": 800, "fps": 90}')
        self.assertEqual(backend.get_stream_settings(), {**DEFAULTS, "width": 1280, "height": 800, "fps": 90, "screenMode": "virtual"})
        backend.stream_file.write_text('{"width": 1}')
        self.assertEqual(backend.get_stream_settings()["width"], 1920)

    def test_only_moonlight_itself_and_only_our_stream_is_found(self):
        proc = Path(self.enterContext(TemporaryDirectory()))
        mode = ["--resolution", "1920x1080", "--fps", "60", "--game-optimization"]
        stream = ["--quit-after", "stream", "fe80::1", "My Desktop", *mode]
        for number, command in ((10, ["/usr/bin/flatpak", "run", "com.moonlight_stream.Moonlight", *stream]),
                                (11, ["bwrap", "--args", "3", "moonlight", *stream]), (12, ["moonlight", *stream]),
                                (13, ["/app/bin/moonlight"]), (14, [""]),
                                (16, ["moonlight", "--quit-after", "stream", "other", "Desktop", *mode]),
                                (17, ["moonlight", "stream", "fe80::1", "Desktop", "--quit-after"])):
            (proc / str(number)).mkdir()
            (proc / str(number) / "cmdline").write_bytes("\0".join([*command, ""]).encode())
        (proc / "15").mkdir()
        (proc / "self").mkdir()
        self.assertEqual(find_streams(["pc", "[fe80::1]"], proc), [12])
        # What the shortcut is given must be what is looked for.
        for number, settings in enumerate((None, {**DEFAULTS, "screenMode": "leave", "hdr": True},
                                           {**DEFAULTS, "hdr": False, "bitrate": 150000, "audio": "7.1-surround", "audioOnPc": False},
                                           {**DEFAULTS, "audioOnPc": True, "audio": "stereo"}), 20):
            options = shlex.split(moonlight_launch_options("pc", "My Desktop", settings))[2:]
            self.assertEqual(self.find(["/app/bin/moonlight", *options]), [1], options)
            self.assertEqual(self.find(["/app/bin/moonlight", *options, "--vsync"]), [], options)
        for extra in (["--bitrate", "x"], ["--audio-config", "other"], ["--bitrate"], ["--vsync"], ["--bitrate", "5000", "--hdr"], [""]):
            self.assertEqual(self.find(["moonlight", *stream, *extra], hosts=["fe80::1"]), [], extra)

    def find(self, command, exe="", hosts=("pc",), programs=()):
        proc = Path(self.enterContext(TemporaryDirectory()))
        commands = command if isinstance(command[0], list) else [command]
        exes = {}
        for number, item in enumerate(commands, 1):
            (proc / str(number)).mkdir()
            (proc / str(number) / "cmdline").write_bytes("\0".join([*item, ""]).encode())
            if exe:
                exes[str(number)] = exe[number - 1]

        def readlink(path):
            if Path(path).parent.name not in exes:
                raise OSError
            return exes[Path(path).parent.name]

        with patch("backend.src.main.os.readlink", readlink), patch("backend.src.main.os.path.realpath", lambda path: path):
            return sorted(find_streams(list(hosts), proc, programs))

    def test_a_custom_moonlight_is_found_whatever_its_name(self):
        stream = shlex.split(moonlight_launch_options("pc", "Desktop", custom=True))
        path = "/home/deck/Apps/Game Stream.AppImage"
        inside = "/tmp/.mount_GameSxyz/usr/bin/moonlight"
        self.assertEqual(self.find([path, *stream]), [])
        self.assertEqual(self.find([path, *stream], programs=[path]), [1])
        # The AppImage's own process serves its files and must be left alone, even with the same arguments.
        self.assertEqual(self.find([[path, *stream], [path, *stream]], [path, inside], programs=[path]), [2])
        self.assertEqual(self.find([[path, *stream], [inside, *stream]], [path + " (deleted)", inside], programs=[path]), [2])
        self.assertEqual(self.find(["/tmp/.mount_x/AppRun", *stream], programs=[path]), [1])
        # A script, someone else's Moonlight, and one that the user opened.
        self.assertEqual(self.find([["/bin/bash", path, *stream], [path], ["/usr/bin/other", *stream],
                                    [path, "stream", "pc", "Desktop"]], programs=[path]), [])
        self.assertEqual(self.find([path, *stream], hosts=["elsewhere"], programs=[path]), [])

    def test_new_settings_become_arguments_only_when_set(self):
        base = moonlight_launch_options("pc", "Desktop")
        self.assertEqual(moonlight_launch_options("pc", "Desktop", DEFAULTS), base)
        self.assertEqual(
            moonlight_launch_options("pc", "Desktop", {**DEFAULTS, "hdr": True, "bitrate": 500, "audio": "stereo", "audioOnPc": False}),
            base + " --hdr --bitrate 500 --audio-config stereo --no-audio-on-host")
        # Sunshine would otherwise change the resolution by itself.
        self.assertIn(" --no-game-optimization", moonlight_launch_options("pc", "Desktop", {**DEFAULTS, "screenMode": "leave"}))
        self.assertTrue(moonlight_launch_options("pc", "Desktop", custom=True).startswith("--quit-after stream pc "))
        self.assertEqual(moonlight_launch_options("", custom=True), "")

    def test_a_custom_location(self):
        home = Path(self.enterContext(TemporaryDirectory(dir=Path(__file__).parent if os.name == "nt" else None)))
        backend = PlayniteBackend(self.enterContext(TemporaryDirectory()), user_home=str(home))
        save_profile(backend, "PC", "pc", 19821, "t")
        file = home / "My Moonlight.AppImage"
        file.write_text("x")
        file.chmod(0o755)
        # Without the drive letter this also names the file on Windows.
        path = file.as_posix()[len(file.drive):]
        for bad in ("Moonlight", "~/Moonlight", path + "x", home.as_posix()[len(home.drive):], "/a\"b", "/a'b", "/$(id)", "/`id`", "/a\\b",
                    "/a\nb", "/%Command%", "relative/x"):
            with self.assertRaises(ValueError, msg=bad):
                backend.set_moonlight_path(bad)
        self.assertEqual(backend.get_moonlight()["path"], "")
        backend.set_shortcut(7, False, "/usr/bin/flatpak")
        self.assertEqual(backend.set_moonlight_path(f" {path} "), {"installed": True, "paired": False, "path": path})
        config = home / ".config/Moonlight Game Streaming Project"
        config.mkdir(parents=True)
        (config / "Moonlight.conf").write_text("[hosts]\n1\\hostname=pc\n1\\srvcert=x\n")
        self.assertTrue(backend.get_moonlight()["paired"])
        self.assertEqual(backend.get_launch_options(), {"executable": path, "options": ""})
        self.assertEqual(backend.get_launch_options("Desktop")["options"], moonlight_launch_options("pc", "Desktop", custom=True))
        self.assertEqual(backend.get_shortcut()["executable"], "/usr/bin/flatpak")
        backend.set_shortcut(7, False, path)
        with self.assertRaises(ValueError):
            backend.set_shortcut(7, False, 'x" ; reboot')
        self.assertEqual(backend.get_shortcut()["executable"], path)
        if os.name == "posix":
            file.chmod(0o644)
            self.assertFalse(backend.get_moonlight()["installed"])
        file.unlink()
        self.assertEqual(backend.get_moonlight(), {"installed": False, "paired": None, "path": path})
        self.assertEqual(backend.set_moonlight_path("")["path"], "")
        self.assertEqual(backend.get_launch_options()["executable"], "/usr/bin/flatpak")

    def test_a_stream_is_still_found_after_the_pc_got_another_address(self):
        directory = self.enterContext(TemporaryDirectory())
        backend = PlayniteBackend(directory)
        profile = save_profile(backend, "PC", "192.168.1.5", 19821, "t")
        backend.get_launch_options("Desktop")
        backend.set_stream_session("session")
        backend._replace(profile, profile.changed(host="192.168.1.9"))
        with patch("backend.src.main.find_streams", return_value=[]) as find:
            PlayniteBackend(directory).quit_stream()
        self.assertEqual(set(find.call_args.args[0]), {"192.168.1.5", "192.168.1.9"})


class TestWake(unittest.IsolatedAsyncioTestCase):
    TARGET = {"mac": "10:FF:E0:3A:00:01", "broadcast": "192.168.1.255"}

    def setUp(self):
        self.directory = self.enterContext(TemporaryDirectory())
        self.backend = PlayniteBackend(self.directory)
        self.profile = save_profile(self.backend, "A", "pc", 1, "t")

    def test_only_sensible_addresses_on_the_home_network_are_kept(self):
        self.assertEqual(clean_wake_targets([
            {**self.TARGET, "mac": "10:ff:e0:3a:00:01"}, {**self.TARGET, "broadcast": "8.8.8.8"}, {**self.TARGET, "mac": "1:2"},
            {**self.TARGET, "broadcast": "x"}, {"mac": 5, "broadcast": "192.168.1.255"}, {}, None, "x"]), [self.TARGET])
        self.assertEqual(clean_wake_targets("x"), [])

    def test_the_packet(self):
        with patch("backend.src.main.socket.socket") as factory:
            sock = factory.return_value.__enter__.return_value
            send_wake([self.TARGET])
            packet, address = sock.sendto.call_args_list[0].args
            self.assertEqual(packet, b"\xff" * 6 + bytes.fromhex("10FFE03A0001") * 16)
            self.assertEqual({call.args[1] for call in sock.sendto.call_args_list}, {("192.168.1.255", 9), ("255.255.255.255", 9)})
            sock.sendto.side_effect = OSError("no network")
            with self.assertRaisesRegex(RuntimeError, "no network"):
                send_wake([self.TARGET])

    async def test_offered_only_without_an_answer_and_with_a_known_address(self):
        with self.assertRaisesRegex(RuntimeError, "Connect to this PC once"):
            await self.backend.wake_pc()
        self.backend.unreachable = True
        self.assertFalse(self.backend.can_wake())
        with patch.object(self.backend, "_request", AsyncMock(return_value={"status": "ok", "apiVersion": 5, "wake": [self.TARGET]})):
            await self.backend.fetch_status()
        self.assertTrue(self.backend.can_wake())
        self.backend.unreachable = False
        self.assertFalse(self.backend.can_wake())
        reloaded = PlayniteBackend(self.directory)
        with patch("backend.src.main.send_wake") as send:
            await reloaded.wake_pc()
        send.assert_called_once_with([self.TARGET])
        save_profile(reloaded, "B", "other", 1, "t")
        reloaded.unreachable = True
        self.assertFalse(reloaded.can_wake())


class TestGames(unittest.IsolatedAsyncioTestCase):
    def setUp(self):
        self.directory = self.enterContext(TemporaryDirectory())
        self.backend = PlayniteBackend(self.directory, self.enterContext(TemporaryDirectory()))
        save_profile(self.backend, "A", "secret-pc", 1, "secret-token")

    async def test_a_game_with_its_own_settings_starts_and_streams_with_them(self):
        own = {"width": 1280, "height": 800, "fps": 90}
        self.assertEqual(self.backend.get_game_settings(GAME), {})
        self.backend.set_game_settings(GAME, own)
        with self.assertRaises(ValueError):
            self.backend.set_game_settings(GAME, {"width": 1})
        backend = PlayniteBackend(self.directory)
        with patch.object(backend, "_request", AsyncMock(return_value={})) as request:
            await backend.start_play(GAME.upper())
            self.assertEqual(request.call_args.kwargs["json"]["display"], own)
            # A change between the start and the stream must not make the two differ.
            backend.set_game_settings(GAME, {**own, "fps": 60})
            self.assertIn("--fps 90", backend.get_launch_options("Desktop", GAME, own)["options"])
            self.assertIn("--fps 60", backend.get_launch_options("Desktop", GAME, None)["options"])
            backend.set_game_settings(GAME, own)
            await backend.start_play(PRESET)
            self.assertEqual(request.call_args.kwargs["json"]["display"]["width"], 1920)
        self.assertIn("--resolution 1280x800 --fps 90", backend.get_launch_options("Desktop", GAME)["options"])
        self.assertIn("--resolution 1920x1080 --fps 60", backend.get_launch_options("Desktop")["options"])
        backend.set_game_settings(GAME, None)
        self.assertEqual(PlayniteBackend(self.directory).get_game_settings(GAME), {})

    async def test_a_game_only_changes_the_settings_that_it_has(self):
        self.backend.set_stream_settings({**DEFAULTS, "fps": 90, "bitrate": 30000, "hdr": True, "screenMode": "leave"})
        self.assertEqual(self.backend.set_game_settings(GAME, {"hdr": None, "bitrate": 0}), {"hdr": None, "bitrate": 0})
        self.assertEqual(self.backend.get_game_settings(GAME.upper()), {"hdr": None, "bitrate": 0})
        self.assertEqual(self.backend.stream_settings_for(GAME), {**DEFAULTS, "fps": 90, "screenMode": "leave"})
        for bad in ({"width": 1280}, {"height": 800}, {"bitrate": 1}, {"screenMode": None}, []):
            with self.assertRaises(ValueError, msg=bad):
                self.backend.set_game_settings(GAME, bad)
        self.assertEqual(self.backend.set_game_settings(GAME, {"screenMode": "virtual", "fps": 30}), {"fps": 30, "screenMode": "virtual"})
        with patch.object(self.backend, "_request", AsyncMock(return_value={})) as request:
            await self.backend.start_play(GAME)
        self.assertEqual(request.call_args.kwargs["json"], {"gameId": GAME, "display": {**DISPLAY, "fps": 30}, "screenMode": "virtual"})
        # The mode comes from what the PC was asked for, the rest from the settings.
        options = self.backend.get_launch_options("Desktop", GAME, {"width": 1280, "height": 800, "fps": 60})["options"]
        self.assertIn("--resolution 1280x800 --fps 60 --game-optimization --hdr --bitrate 30000", options)
        self.assertEqual(self.backend.set_game_settings(GAME, {}), {})

    async def test_a_save_leaves_what_it_does_not_name(self):
        self.backend.set_stream_settings({"bitrate": 30000})
        self.backend.set_stream_settings({"screenMode": "leave", "height": 1200})
        self.assertEqual(self.backend.get_stream_settings(), {**DEFAULTS, "bitrate": 30000, "screenMode": "leave", "height": 1200})

    async def test_a_late_save_goes_to_the_pc_it_was_made_for(self):
        first = self.backend.get_active_profile()
        second = save_profile(self.backend, "B", "b", 1, "t")
        self.backend.set_stream_settings({**DEFAULTS, "screenMode": "leave"}, first.id)
        self.backend.set_game_settings(GAME, {"fps": 30}, first.id)
        self.assertEqual((self.backend.get_stream_settings()["screenMode"], self.backend.get_game_settings(GAME)), ("resize", {}))
        self.backend.set_active_profile(first.id)
        self.assertEqual((self.backend.get_stream_settings()["screenMode"], self.backend.get_game_settings(GAME)), ("leave", {"fps": 30}))
        # Nor does it bring back what was kept for a PC that is gone.
        self.backend.delete_profile(second.id)
        self.backend.set_stream_settings({**DEFAULTS, "screenMode": "leave"}, second.id)
        with self.assertRaisesRegex(ValueError, "not found"):
            self.backend.set_game_settings(GAME, {"fps": 30}, second.id)
        self.assertFalse(any(second.id in file.read_text() for file in self.backend.runtime_dir.glob("*.json")))

    async def test_a_running_game_keeps_the_screen_mode_it_started_with(self):
        self.assertIn("--no-game-optimization", self.backend.get_launch_options("Desktop", GAME, DISPLAY, "leave")["options"])
        self.assertIn(" --game-optimization", self.backend.get_launch_options("Desktop", GAME, DISPLAY, None)["options"])

    async def test_a_game_chosen_on_another_pc_does_not_start(self):
        chosen_on = self.backend.get_active_profile().id
        with patch.object(self.backend, "_request", AsyncMock(return_value={})) as request:
            await self.backend.start_play(GAME, None, PRESET, chosen_on)
            self.assertEqual(request.await_count, 1)
            save_profile(self.backend, "B", "other-pc", 1, "other-token")
            with self.assertRaisesRegex(RuntimeError, "Another PC"):
                await self.backend.start_play(GAME, None, PRESET, chosen_on)
            self.assertEqual(request.await_count, 1)

    async def test_what_the_pc_is_asked(self):
        with patch.object(self.backend, "_request", AsyncMock(return_value={})) as request:
            await self.backend.quit_game(GAME, "run", False)
            self.assertEqual((request.call_args.args[1:], request.call_args.kwargs), (("POST", f"/games/{GAME}/quit"), {"json": {"runId": "run", "force": False}}))
            await self.backend.install_game(GAME)
            await self.backend.choose_window(GAME, None)
            self.assertEqual(request.call_args.kwargs, {"json": {"program": None}})
            for call in (self.backend.quit_game("../play", "run", True), self.backend.install_game("x"), self.backend.fetch_windows("x")):
                with self.assertRaises(ValueError):
                    await call

    async def test_diagnostics_hold_no_token_or_address(self):
        with patch.object(self.backend, "_request", AsyncMock(return_value={"text": "From the PC"})):
            path = Path(await self.backend.save_diagnostics())
        self.assertEqual(path.parent, self.backend.user_home)
        self.assertIn("From the PC", path.read_text(encoding="utf-8"))
        with patch.object(self.backend, "_request", AsyncMock(side_effect=RuntimeError("Could not reach secret-pc:1"))):
            text = Path(await self.backend.save_diagnostics()).read_text(encoding="utf-8")
        self.assertIn("did not send its part", text)
        self.assertNotIn("secret", text)
        profile = self.backend.get_active_profile()
        self.backend._replace(profile, profile.changed(host_id=HOST_ID, fingerprint=FINGERPRINT))
        self.backend.moonlight_file.write_text('{"path": "/home/somebody/Moonlight"}')
        with patch.object(self.backend, "_request", AsyncMock(return_value={"text": "From the PC"})):
            text = Path(await self.backend.save_diagnostics()).read_text(encoding="utf-8")
        self.assertIn("Moonlight: custom location", text)
        self.assertIn("Secure connection: True", text)
        for private in ("secret", HOST_ID, FINGERPRINT, "somebody", str(self.backend.user_home)):
            self.assertNotIn(private, text)


class TestSavedFilters(unittest.TestCase):
    def setUp(self):
        self.directory = self.enterContext(TemporaryDirectory())
        self.backend = PlayniteBackend(self.directory)
        self.first = save_profile(self.backend, "A", "a", 1, "t")

    def test_saved_per_pc_edited_and_deleted(self):
        saved = self.backend.save_filter({"name": " RPGs ", "presetId": PRESET, "installed": True,
                                          "conditions": [{"field": "genres", "operator": "any", "value": ["RPG"]}],
                                          "sort": "Playtime", "sortAscending": False})
        self.assertEqual((saved["name"], saved["presetId"]), ("RPGs", PRESET))
        self.backend.save_filter({**saved, "name": "Role playing"})
        reloaded = PlayniteBackend(self.directory)
        self.assertEqual([item["name"] for item in reloaded.get_saved_filters()], ["Role playing"])
        save_profile(self.backend, "B", "b", 1, "t")
        self.assertEqual(self.backend.get_saved_filters(), [])
        self.backend.set_active_profile(self.first.id)
        self.assertEqual(self.backend.delete_filter(saved["id"]), [])

    def test_rejects_a_nameless_or_malformed_filter(self):
        for value in ({"name": "  "}, {"name": "x", "conditions": [{"field": 1}]}, {"name": "x", "presetId": "all"}):
            with self.assertRaises(ValueError):
                self.backend.save_filter(value)

    def test_a_damaged_file_is_kept_aside(self):
        self.backend.filters_file.write_text("{oops", encoding="utf-8")
        self.assertEqual(self.backend.get_saved_filters(), [])
        self.assertEqual(Path(self.directory, "filters.json.bad").read_text(encoding="utf-8"), "{oops")


class TestImageCache(unittest.TestCase):
    def test_removes_the_longest_unused_past_the_cap(self):
        cache = ImageCache(Path(self.enterContext(TemporaryDirectory())), limit=250)
        for age, key in enumerate("ab"):
            cache.put(key, b"x" * 100)
            os.utime(cache._path(key), (1000 + age, 1000 + age))
        self.assertIsNotNone(cache.get("a"))  # now the most recently used
        cache.put("c", b"x" * 100)
        self.assertIsNone(cache.get("b"))
        self.assertIsNotNone(cache.get("a"))
        self.assertIsNotNone(cache.get("c"))


if __name__ == "__main__":
    unittest.main()
