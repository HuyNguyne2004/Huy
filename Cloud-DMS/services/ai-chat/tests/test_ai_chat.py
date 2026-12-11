import json
import os
import sys
import unittest
from pathlib import Path
from unittest.mock import patch

from fastapi.testclient import TestClient

SERVICE_DIR = Path(__file__).resolve().parents[1]
if str(SERVICE_DIR) not in sys.path:
    sys.path.insert(0, str(SERVICE_DIR))

TEST_SECRET = "a" * 32
os.environ["INTERNAL_SHARED_SECRET"] = TEST_SECRET

import app as ai_app  # noqa: E402
from prompt_builder import build_llm_messages  # noqa: E402


class _FakeChunk:
    def __init__(self, content: str):
        self.content = content


class _FakeLlm:
    async def astream(self, _messages):
        for part in ["Xin chào ", "[HopDong.pdf | page:1]."]:
            yield _FakeChunk(part)


class AiChatSidecarTests(unittest.TestCase):
    def setUp(self):
        self.client = TestClient(ai_app.app)

    def test_health_endpoint_ok(self):
        res = self.client.get("/health")
        self.assertEqual(res.status_code, 200)
        self.assertEqual(res.json()["status"], "ok")

    def test_rejects_missing_or_invalid_secret(self):
        payload = {
            "query": "Tóm tắt",
            "history": [],
            "chunks": [{"fileName": "a.pdf", "location": "page:1", "chunkOrdinal": 0, "content": "Nội dung"}],
        }
        res_missing = self.client.post("/internal/chat/stream", json=payload)
        self.assertEqual(res_missing.status_code, 401)

        res_bad = self.client.post(
            "/internal/chat/stream",
            json=payload,
            headers={"X-Internal-Secret": "wrong-secret"},
        )
        self.assertEqual(res_bad.status_code, 401)

    def test_prompt_builder_separates_system_and_untrusted_context(self):
        msgs = build_llm_messages(
            query="Thời hạn là mấy ngày?",
            chunks=[{"fileName": "SLA.pdf", "location": "page:2", "chunkOrdinal": 1, "content": "30 ngày."}],
            history=[{"role": "user", "content": "Chào"}, {"role": "assistant", "content": "Chào bạn"}],
        )
        self.assertEqual(msgs[0].type, "system")
        self.assertIn("CHỈ DÙNG NGỮ CẢNH", msgs[0].content)
        self.assertEqual(msgs[-1].type, "human")
        self.assertIn("SLA.pdf", msgs[-1].content)
        self.assertIn("30 ngày.", msgs[-1].content)

    def test_streams_sse_chunks_with_valid_secret(self):
        payload = {
            "query": "Thời hạn là gì?",
            "history": [],
            "chunks": [{"fileName": "HopDong.pdf", "location": "page:1", "chunkOrdinal": 0, "content": "30 ngày"}],
        }
        with patch.object(ai_app, "get_llm", return_value=_FakeLlm()):
            res = self.client.post(
                "/internal/chat/stream",
                json=payload,
                headers={"X-Internal-Secret": TEST_SECRET},
            )
        self.assertEqual(res.status_code, 200)
        events = [
            json.loads(line[6:])
            for line in res.text.splitlines()
            if line.startswith("data: ")
        ]
        chunk_texts = "".join(e["text"] for e in events if e["type"] in ("token", "chunk"))
        self.assertEqual(chunk_texts, "Xin chào [HopDong.pdf | page:1].")
        self.assertTrue(any(e["type"] == "done" for e in events))


if __name__ == "__main__":
    unittest.main()
