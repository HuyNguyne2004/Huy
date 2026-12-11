import apiClient, { BASE_URL } from '@/api/axiosClient';
import { getAuthClient } from '@/api/authClient';
import { API_ENDPOINTS } from '@/api/endpoints';
import {
  AiMessageDto,
  AiNotebookDto,
  AiNotebookSourceDto,
  AiNotebookSourceInput,
  AiStreamClientEvent,
  AiThreadDto,
} from '../types/aiChat.types';

function unwrap<T>(res: any): T {
  return (res?.value ?? res) as T;
}

function unwrapArray<T>(res: any): T[] {
  const payload = unwrap<unknown>(res);
  return Array.isArray(payload) ? (payload as T[]) : [];
}

export const aiChatApi = {
  async getNotebooks(): Promise<AiNotebookDto[]> {
    const res = await apiClient.get<AiNotebookDto[]>(API_ENDPOINTS.AI.NOTEBOOKS);
    return unwrapArray<AiNotebookDto>(res);
  },

  async createNotebook(name: string, initialSources?: AiNotebookSourceInput[]): Promise<AiNotebookDto> {
    const res = await apiClient.post<AiNotebookDto>(API_ENDPOINTS.AI.NOTEBOOKS, { name, initialSources });
    return unwrap<AiNotebookDto>(res);
  },

  async renameNotebook(notebookId: string, name: string): Promise<AiNotebookDto> {
    const res = await apiClient.patch<AiNotebookDto>(API_ENDPOINTS.AI.NOTEBOOK(notebookId), { name });
    return unwrap<AiNotebookDto>(res);
  },

  async deleteNotebook(notebookId: string): Promise<void> {
    await apiClient.delete(API_ENDPOINTS.AI.NOTEBOOK(notebookId));
  },

  async getSources(notebookId: string): Promise<AiNotebookSourceDto[]> {
    const res = await apiClient.get<AiNotebookSourceDto[]>(API_ENDPOINTS.AI.SOURCES(notebookId));
    return unwrapArray<AiNotebookSourceDto>(res);
  },

  async addSources(notebookId: string, sources: AiNotebookSourceInput[]): Promise<AiNotebookSourceDto[]> {
    const res = await apiClient.post<AiNotebookSourceDto[]>(API_ENDPOINTS.AI.SOURCES(notebookId), { sources });
    return unwrapArray<AiNotebookSourceDto>(res);
  },

  async removeSource(notebookId: string, sourceId: string): Promise<void> {
    await apiClient.delete(API_ENDPOINTS.AI.SOURCE(notebookId, sourceId));
  },

  async getThreads(notebookId: string): Promise<AiThreadDto[]> {
    const res = await apiClient.get<AiThreadDto[]>(API_ENDPOINTS.AI.THREADS(notebookId));
    return unwrapArray<AiThreadDto>(res);
  },

  async createThread(notebookId: string, title?: string): Promise<AiThreadDto> {
    const res = await apiClient.post<AiThreadDto>(API_ENDPOINTS.AI.THREADS(notebookId), { title });
    return unwrap<AiThreadDto>(res);
  },

  async deleteThread(notebookId: string, threadId: string): Promise<void> {
    await apiClient.delete(API_ENDPOINTS.AI.THREAD(notebookId, threadId));
  },

  async getMessages(notebookId: string, threadId: string): Promise<AiMessageDto[]> {
    const res = await apiClient.get<AiMessageDto[]>(API_ENDPOINTS.AI.MESSAGES(notebookId, threadId));
    return unwrapArray<AiMessageDto>(res);
  },

  async streamChat(
    notebookId: string,
    payload: { threadId?: string | null; message: string },
    onEvent: (event: AiStreamClientEvent) => void,
    signal?: AbortSignal,
  ): Promise<void> {
    const executeFetch = async (token: string | null) => {
      const headers: Record<string, string> = {
        'Content-Type': 'application/json',
        Accept: 'text/event-stream',
      };
      if (token) {
        headers.Authorization = `Bearer ${token}`;
      }
      return fetch(`${BASE_URL}${API_ENDPOINTS.AI.CHAT_STREAM(notebookId)}`, {
        method: 'POST',
        headers,
        body: JSON.stringify({
          threadId: payload.threadId ?? null,
          message: payload.message,
        }),
        signal,
      });
    };

    const initialToken = getAuthClient().accessToken();
    let response = await executeFetch(initialToken);

    if (response.status === 401) {
      const refreshed = await getAuthClient().refresh(initialToken);
      if (refreshed) {
        response = await executeFetch(getAuthClient().accessToken());
      }
    }

    if (!response.ok) {
      let errorCode = `HTTP_${response.status}`;
      let detail = response.status === 429
        ? 'Bạn đã gửi quá nhiều câu hỏi. Vui lòng đợi 1 phút rồi thử lại.'
        : response.status === 401
          ? 'Phiên đăng nhập đã hết hạn. Vui lòng tải lại trang hoặc đăng nhập lại.'
          : `Không thể gửi câu hỏi tới AI (HTTP ${response.status}).`;
      try {
        const problem = await response.json();
        if (problem?.code) errorCode = problem.code;
        const msg = problem?.detail || problem?.message || problem?.title;
        if (msg && response.status !== 401) detail = msg;
      } catch {
        // ignore non-JSON body
      }
      onEvent({ type: 'error', code: errorCode, message: detail });
      return;
    }

    const reader = response.body?.getReader();
    if (!reader) {
      onEvent({ type: 'error', code: 'AI_EMPTY_STREAM', message: 'Không nhận được luồng phản hồi.' });
      return;
    }

    const decoder = new TextDecoder('utf-8');
    let buffer = '';

    while (true) {
      const { value, done } = await reader.read();
      if (done) break;

      buffer += decoder.decode(value, { stream: true });
      const frames = buffer.split(/\r?\n\r?\n/);
      buffer = frames.pop() ?? '';

      for (const frame of frames) {
        const lines = frame.split(/\r?\n/);
        for (const line of lines) {
          if (!line.startsWith('data:')) continue;
          const jsonText = line.slice(5).trim();
          if (!jsonText) continue;
          try {
            const evt = JSON.parse(jsonText) as AiStreamClientEvent;
            onEvent(evt);
          } catch {
            // ignore malformed frame
          }
        }
      }
    }
  },
};
