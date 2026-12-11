import { describe, it, expect, vi, afterEach } from 'vitest';
import { aiChatApi } from './aiChatApi';
import apiClient from '@/api/axiosClient';

vi.mock('@/api/authClient', () => ({
  getAuthClient: () => ({
    accessToken: () => 'test-jwt-token',
    refresh: vi.fn().mockResolvedValue(false),
  }),
}));

describe('aiChatApi', () => {
  afterEach(() => {
    vi.restoreAllMocks();
  });

  it('unwraps axiosClient interceptor payload directly without destructuring data', async () => {
    const sample = [{ id: 'nb1', name: 'Notebook 1', createdAt: '2026-12-02', sourceCount: 1 }];
    vi.spyOn(apiClient, 'get').mockResolvedValueOnce(sample as any);

    const list = await aiChatApi.getNotebooks();
    expect(list).toEqual(sample);
  });

  it('coerces malformed non-array response to empty array instead of crashing UI', async () => {
    vi.spyOn(apiClient, 'get').mockResolvedValueOnce(undefined as any);
    const list = await aiChatApi.getNotebooks();
    expect(list).toEqual([]);
  });

  it('parses meta, token, and done SSE frames in order', async () => {
    const encoder = new TextEncoder();
    const chunks = [
      'data: {"type":"meta","threadId":"t1","citations":[{"fileId":"f1","fileName":"doc.pdf","location":"page:1","chunkOrdinal":0,"excerpt":"hello"}]}\n\n',
      'data: {"type":"token","text":"Xin "}\n\n',
      'data: {"type":"token","text":"chào"}\n\n',
      'data: {"type":"done","threadId":"t1","messageId":"m1"}\n\n',
    ];

    const stream = new ReadableStream({
      start(controller) {
        for (const chunk of chunks) {
          controller.enqueue(encoder.encode(chunk));
        }
        controller.close();
      },
    });

    vi.stubGlobal(
      'fetch',
      vi.fn().mockResolvedValue(new Response(stream, { status: 200 })),
    );

    const events: string[] = [];
    await aiChatApi.streamChat('nb1', { message: 'Tóm tắt' }, (evt) => {
      events.push(evt.type === 'token' ? `token:${evt.text}` : evt.type);
    });

    expect(events).toEqual(['meta', 'token:Xin ', 'token:chào', 'done']);
  });

  it('emits structured error event when backend returns 429 or ProblemDetails', async () => {
    vi.stubGlobal(
      'fetch',
      vi.fn().mockResolvedValue(
        new Response(
          JSON.stringify({ code: 'AI_FILE_INDEX_NOT_READY', detail: 'Tệp đang được lập chỉ mục.' }),
          { status: 409, headers: { 'Content-Type': 'application/problem+json' } },
        ),
      ),
    );

    const received: Array<{ type: string; code?: string; message?: string }> = [];
    await aiChatApi.streamChat('nb1', { message: 'Hỏi' }, (evt) => received.push(evt));

    expect(received).toEqual([
      {
        type: 'error',
        code: 'AI_FILE_INDEX_NOT_READY',
        message: 'Tệp đang được lập chỉ mục.',
      },
    ]);
  });
});
