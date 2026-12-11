"""
app.py - Internal Stateless AI Generation Sidecar for Cloud-DMS.
Không lưu credentials Google Drive, không log nội dung tài liệu/prompt,
bắt buộc xác thực X-Internal-Secret qua mạng nội bộ.
"""

import asyncio
import hmac
import json
import os
from typing import List, Optional

from fastapi import FastAPI, Header, HTTPException
from fastapi.responses import StreamingResponse
from langchain_ollama import ChatOllama
from pydantic import BaseModel, Field

from prompt_builder import build_llm_messages


def _load_shared_secret() -> str:
    secret = os.environ.get("INTERNAL_SHARED_SECRET", "")
    if len(secret) < 32:
        raise RuntimeError("INTERNAL_SHARED_SECRET must be set (min 32 chars)")
    return secret


INTERNAL_SHARED_SECRET = _load_shared_secret()
OLLAMA_BASE_URL = os.environ.get("OLLAMA_BASE_URL", "http://127.0.0.1:11434").rstrip("/")
OLLAMA_MODEL = os.environ.get("OLLAMA_MODEL", "qwen2.5:3b")
OLLAMA_TEMPERATURE = float(os.environ.get("OLLAMA_TEMPERATURE", "0.1"))
# kích thước context tối đa (token) truyền cho Ollama; mặc định 8192 để chứa đủ prompt AI chat
OLLAMA_NUM_CTX = int(os.environ.get("OLLAMA_NUM_CTX", "8192"))
MAX_CONCURRENCY = max(1, min(8, int(os.environ.get("AI_CHAT_MAX_CONCURRENCY", "2"))))

_semaphore = asyncio.Semaphore(MAX_CONCURRENCY)
_llm: Optional[ChatOllama] = None


def get_llm(model_name: Optional[str] = None) -> ChatOllama:
    global _llm
    target = model_name or OLLAMA_MODEL
    if _llm is None or getattr(_llm, "model", None) != target:
        _llm = ChatOllama(
            model=target,
            base_url=OLLAMA_BASE_URL,
            temperature=OLLAMA_TEMPERATURE,
            num_ctx=OLLAMA_NUM_CTX,  # tránh Ollama cắt ngầm prompt khi vượt mặc định ~2048 token
        )
    return _llm


def verify_internal_secret(x_internal_secret: Optional[str]) -> None:
    if not x_internal_secret or not hmac.compare_digest(x_internal_secret, INTERNAL_SHARED_SECRET):
        raise HTTPException(status_code=401, detail="UNAUTHORIZED_INTERNAL_CALLER")


class ContextChunkInput(BaseModel):
    fileName: str = Field(..., min_length=1, max_length=255)
    location: Optional[str] = Field(default=None, max_length=512)
    chunkOrdinal: int = Field(default=0, ge=0)
    content: str = Field(..., min_length=1, max_length=16384)


class HistoryTurnInput(BaseModel):
    role: str = Field(..., pattern="^(user|assistant)$")
    content: str = Field(..., min_length=1, max_length=16384)


class InternalChatStreamRequest(BaseModel):
    model: Optional[str] = Field(default=None, max_length=128)
    query: str = Field(..., min_length=1, max_length=4000)
    history: List[HistoryTurnInput] = Field(default_factory=list, max_length=12)
    chunks: List[ContextChunkInput] = Field(..., min_length=1, max_length=20)


app = FastAPI(
    title="Cloud-DMS Internal AI Chat Sidecar",
    version="1.0.0",
    docs_url=None,
    redoc_url=None,
    openapi_url=None,
)


@app.get("/health")
def health():
    return {"status": "ok", "model": OLLAMA_MODEL}


@app.post("/internal/chat/stream")
async def internal_chat_stream(
    req: InternalChatStreamRequest,
    x_internal_secret: Optional[str] = Header(default=None, alias="X-Internal-Secret"),
):
    verify_internal_secret(x_internal_secret)

    query = req.query.strip()
    if not query:
        raise HTTPException(status_code=400, detail="INVALID_AI_QUERY")

    chunks_dicts = [c.model_dump() for c in req.chunks]
    history_dicts = [h.model_dump() for h in req.history]
    messages = build_llm_messages(query=query, chunks=chunks_dicts, history=history_dicts)
    llm = get_llm(req.model)

    async def event_stream():
        full_response = ""
        async with _semaphore:
            try:
                async for chunk in llm.astream(messages):
                    token = chunk.content if isinstance(chunk.content, str) else ""
                    if not token:
                        continue
                    full_response += token
                    yield f"data: {json.dumps({'type': 'token', 'text': token}, ensure_ascii=False)}\n\n"
                yield f"data: {json.dumps({'type': 'done', 'full_response': full_response}, ensure_ascii=False)}\n\n"
            except asyncio.CancelledError:
                raise
            except Exception:
                err_payload = {
                    "type": "error",
                    "code": "AI_SERVICE_UNAVAILABLE",
                    "message": "Không thể kết nối hoặc suy luận từ mô hình AI nội bộ.",
                }
                yield f"data: {json.dumps(err_payload, ensure_ascii=False)}\n\n"

    return StreamingResponse(
        event_stream(),
        media_type="text/event-stream",
        headers={
            "Cache-Control": "no-store",
            "X-Content-Type-Options": "nosniff",
            "X-Accel-Buffering": "no",
        },
    )
