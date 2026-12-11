import React, { useCallback, useEffect, useRef, useState } from 'react';
import {
  Bot,
  BookOpen,
  Plus,
  Trash2,
  Send,
  Square,
  FileText,
  MessageSquare,
  AlertCircle,
  CheckCircle2,
  Clock,
  Sparkles,
  Loader2,
} from 'lucide-react';
import { aiChatApi } from '../api/aiChatApi';
import {
  AiCitationDto,
  AiMessageDto,
  AiNotebookDto,
  AiNotebookSourceDto,
  AiNotebookSourceInput,
  AiThreadDto,
} from '../types/aiChat.types';
import { SelectDriveFilesModal } from '../components/SelectDriveFilesModal';

interface AiNotebookViewProps {
  onShowToast?: (message: string, type?: 'success' | 'error' | 'info') => void;
}

/** Badge trạng thái lập chỉ mục AI — dùng indexStatus (T005+), fallback về isIndexReady cũ. */
function IndexStatusBadge({ src }: { src: AiNotebookSourceDto }) {
  const status = src.indexStatus;

  if (status === 'Ready' || (!status && src.isIndexReady)) {
    return (
      <span className="inline-flex items-center gap-1 text-emerald-700">
        <CheckCircle2 className="w-3 h-3" /> Sẵn sàng
      </span>
    );
  }
  if (status === 'Partial') {
    return (
      <span className="inline-flex items-center gap-1 text-blue-600">
        <CheckCircle2 className="w-3 h-3" /> Một phần
      </span>
    );
  }
  if (status === 'Indexing') {
    return (
      <span className="inline-flex items-center gap-1 text-indigo-600">
        <Loader2 className="w-3 h-3 animate-spin" /> Đang lập chỉ mục…
      </span>
    );
  }
  if (status === 'Queued') {
    return (
      <span className="inline-flex items-center gap-1 text-amber-700">
        <Clock className="w-3 h-3" /> Đang chờ lập chỉ mục…
      </span>
    );
  }
  if (status === 'NoText') {
    return (
      <span className="inline-flex items-center gap-1 text-gray-500">
        <FileText className="w-3 h-3" /> Không có văn bản
      </span>
    );
  }
  if (status === 'TooLarge') {
    return (
      <span className="inline-flex items-center gap-1 text-orange-600">
        <AlertCircle className="w-3 h-3" /> Quá 25 MB
      </span>
    );
  }
  if (status === 'Failed') {
    return (
      <span className="inline-flex items-center gap-1 text-red-600">
        <AlertCircle className="w-3 h-3" /> Lỗi lập chỉ mục
      </span>
    );
  }
  if (status === 'NotClean' || src.indexStatusCode === 'AI_FILE_NOT_CLEAN') {
    return (
      <span className="inline-flex items-center gap-1 text-gray-500">
        <AlertCircle className="w-3 h-3" /> Chưa Clean
      </span>
    );
  }
  // fallback: hiện "Đang index" như trước
  return (
    <span className="inline-flex items-center gap-1 text-amber-700">
      <Clock className="w-3 h-3" /> Đang index
    </span>
  );
}

export const AiNotebookView: React.FC<AiNotebookViewProps> = ({ onShowToast }) => {
  const [notebooks, setNotebooks] = useState<AiNotebookDto[]>([]);
  const [activeNotebook, setActiveNotebook] = useState<AiNotebookDto | null>(null);
  const [sources, setSources] = useState<AiNotebookSourceDto[]>([]);
  const [threads, setThreads] = useState<AiThreadDto[]>([]);
  const [activeThread, setActiveThread] = useState<AiThreadDto | null>(null);
  const [messages, setMessages] = useState<AiMessageDto[]>([]);
  const [activeCitations, setActiveCitations] = useState<AiCitationDto[]>([]);

  const [newNotebookName, setNewNotebookName] = useState('');
  const [inputMessage, setInputMessage] = useState('');
  const [streamingText, setStreamingText] = useState('');
  const [isStreaming, setIsStreaming] = useState(false);
  const [streamError, setStreamError] = useState<string | null>(null);
  const [skippedWarning, setSkippedWarning] = useState<string | null>(null);
  const [isSelectModalOpen, setIsSelectModalOpen] = useState(false);

  const toastRef = useRef(onShowToast);
  toastRef.current = onShowToast;

  const abortRef = useRef<AbortController | null>(null);
  const messagesEndRef = useRef<HTMLDivElement | null>(null);

  // Ref lưu timer polling; dùng ref để cleanup không tạo dependency loop
  const pollTimerRef = useRef<ReturnType<typeof setTimeout> | null>(null);

  const stopPolling = useCallback(() => {
    if (pollTimerRef.current !== null) {
      clearTimeout(pollTimerRef.current);
      pollTimerRef.current = null;
    }
  }, []);

  const loadNotebooks = useCallback(async () => {
    try {
      const list = await aiChatApi.getNotebooks();
      const safeList = Array.isArray(list) ? list : [];
      setNotebooks(safeList);
      setActiveNotebook((prev) => {
        if (prev && safeList.some((n) => n.id === prev.id)) return prev;
        return safeList[0] ?? null;
      });
    } catch (err: any) {
      toastRef.current?.(err?.message || 'Không thể tải danh sách Notebook AI.', 'error');
    }
  }, []);

  useEffect(() => {
    void loadNotebooks();
  }, [loadNotebooks]);

  const loadNotebookDetails = useCallback(async (notebookId: string) => {
    try {
      const [srcList, threadList] = await Promise.all([
        aiChatApi.getSources(notebookId),
        aiChatApi.getThreads(notebookId),
      ]);
      const safeSources = Array.isArray(srcList) ? srcList : [];
      const safeThreads = Array.isArray(threadList) ? threadList : [];
      setSources(safeSources);
      setThreads(safeThreads);
      if (safeThreads.length > 0) {
        setActiveThread(safeThreads[0]);
      } else {
        setActiveThread(null);
        setMessages([]);
        setActiveCitations([]);
      }
    } catch (err: any) {
      toastRef.current?.(err?.message || 'Không thể tải dữ liệu Notebook.', 'error');
    }
  }, []);

  useEffect(() => {
    setStreamError(null);
    setSkippedWarning(null);
    stopPolling();
    if (activeNotebook) {
      void loadNotebookDetails(activeNotebook.id);
    } else {
      setSources([]);
      setThreads([]);
      setActiveThread(null);
      setMessages([]);
      setActiveCitations([]);
    }
  }, [activeNotebook?.id, loadNotebookDetails, stopPolling]);

  // Polling 3s khi có nguồn Queued/Indexing (REQ-AIM-21)
  useEffect(() => {
    stopPolling();
    if (!activeNotebook) return;

    const needsPoll = sources.some(
      (s) => s.indexStatus === 'Queued' || s.indexStatus === 'Indexing',
    );
    if (!needsPoll) return;

    pollTimerRef.current = setTimeout(async () => {
      try {
        const updated = await aiChatApi.getSources(activeNotebook.id);
        setSources(Array.isArray(updated) ? updated : []);
      } catch {
        // lỗi mạng tạm thời: bỏ qua, lần tiếp theo sẽ thử lại
      }
    }, 3000);

    return () => stopPolling();
  }, [sources, activeNotebook?.id, stopPolling]);

  // Dọn timer khi unmount
  useEffect(() => () => stopPolling(), [stopPolling]);

  useEffect(() => {
    setStreamError(null);
    setSkippedWarning(null);
    if (!activeNotebook || !activeThread) {
      setMessages([]);
      return;
    }
    aiChatApi
      .getMessages(activeNotebook.id, activeThread.id)
      .then((msgs) => {
        const safeMsgs = Array.isArray(msgs) ? msgs : [];
        setMessages(safeMsgs);
        const lastAssistant = [...safeMsgs]
          .reverse()
          .find((m) => m.role === 'assistant' && Array.isArray(m.citations) && m.citations.length > 0);
        setActiveCitations(lastAssistant?.citations ?? []);
      })
      .catch((err: any) => toastRef.current?.(err?.message || 'Không thể tải lịch sử chat.', 'error'));
  }, [activeNotebook?.id, activeThread?.id]);

  useEffect(() => {
    messagesEndRef.current?.scrollIntoView?.({ behavior: 'smooth' });
  }, [messages.length, streamingText]);

  const handleCreateNotebook = async (e: React.FormEvent) => {
    e.preventDefault();
    const name = newNotebookName.trim();
    if (!name) return;
    try {
      const created = await aiChatApi.createNotebook(name);
      if (!created?.id) {
        throw new Error('Phản hồi tạo Notebook không hợp lệ.');
      }
      setNewNotebookName('');
      setNotebooks((prev) => [created, ...prev]);
      setActiveNotebook(created);
      toastRef.current?.('Đã tạo Notebook AI mới.', 'success');
    } catch (err: any) {
      toastRef.current?.(err?.message || 'Tạo Notebook thất bại.', 'error');
    }
  };

  const handleDeleteNotebook = async (notebookId: string) => {
    try {
      await aiChatApi.deleteNotebook(notebookId);
      setNotebooks((prev) => {
        const remaining = prev.filter((n) => n.id !== notebookId);
        if (activeNotebook?.id === notebookId) {
          setActiveNotebook(remaining[0] ?? null);
        }
        return remaining;
      });
      toastRef.current?.('Đã xóa Notebook.', 'success');
    } catch (err: any) {
      toastRef.current?.(err?.message || 'Không thể xóa Notebook.', 'error');
    }
  };

  const handleAddSources = async (inputs: AiNotebookSourceInput[]) => {
    if (!activeNotebook) return;
    const updated = await aiChatApi.addSources(activeNotebook.id, inputs);
    const safeUpdated = Array.isArray(updated) ? updated : [];
    setSources(safeUpdated);
    setNotebooks((prev) =>
      prev.map((n) => (n.id === activeNotebook.id ? { ...n, sourceCount: safeUpdated.length } : n)),
    );
    toastRef.current?.('Đã gắn tài liệu vào Notebook.', 'success');
  };

  const handleRemoveSource = async (sourceId: string) => {
    if (!activeNotebook) return;
    try {
      await aiChatApi.removeSource(activeNotebook.id, sourceId);
      const updated = sources.filter((s) => s.id !== sourceId);
      setSources(updated);
      setNotebooks((prev) =>
        prev.map((n) => (n.id === activeNotebook.id ? { ...n, sourceCount: updated.length } : n)),
      );
    } catch (err: any) {
      toastRef.current?.(err?.message || 'Không thể gỡ tài liệu khỏi Notebook.', 'error');
    }
  };

  const handleNewThread = async () => {
    if (!activeNotebook) return;
    try {
      const created = await aiChatApi.createThread(activeNotebook.id);
      if (!created?.id) return;
      setThreads((prev) => [created, ...prev]);
      setActiveThread(created);
      setMessages([]);
      setActiveCitations([]);
    } catch (err: any) {
      toastRef.current?.(err?.message || 'Không thể tạo đoạn chat mới.', 'error');
    }
  };

  const handleDeleteThread = async (threadId: string) => {
    if (!activeNotebook) return;
    try {
      await aiChatApi.deleteThread(activeNotebook.id, threadId);
      setThreads((prev) => {
        const remaining = prev.filter((t) => t.id !== threadId);
        if (activeThread?.id === threadId) {
          setActiveThread(remaining[0] ?? null);
        }
        return remaining;
      });
    } catch (err: any) {
      toastRef.current?.(err?.message || 'Không thể xóa đoạn chat.', 'error');
    }
  };

  const handleSendMessage = async (e: React.FormEvent) => {
    e.preventDefault();
    if (!activeNotebook || isStreaming) return;
    const text = inputMessage.trim();
    if (!text) return;

    setStreamError(null);
    setSkippedWarning(null);
    setInputMessage('');
    setStreamingText('');
    setIsStreaming(true);

    const optimisticUserMsg: AiMessageDto = {
      id: `temp-${Date.now()}`,
      threadId: activeThread?.id ?? '',
      role: 'user',
      content: text,
      citations: [],
      isAborted: false,
      createdAt: new Date().toISOString(),
    };
    setMessages((prev) => [...prev, optimisticUserMsg]);

    const controller = new AbortController();
    abortRef.current = controller;
    let resolvedThreadId = activeThread?.id ?? null;

    try {
      await aiChatApi.streamChat(
        activeNotebook.id,
        { threadId: resolvedThreadId, message: text },
        (evt) => {
          if (evt.type === 'meta') {
            if (evt.threadId) {
              resolvedThreadId = evt.threadId;
            }
            if (Array.isArray(evt.citations)) {
              setActiveCitations(evt.citations);
            }
            if (Array.isArray(evt.skippedSources) && evt.skippedSources.length > 0) {
              setSkippedWarning(
                `Có ${evt.skippedSources.length} tài liệu bị bỏ qua (chưa bóc được văn bản hoặc chưa index xong).`,
              );
            }
          } else if ((evt.type === 'token' || (evt.type as string) === 'chunk') && evt.text) {
            setStreamingText((prev) => prev + evt.text);
          } else if (evt.type === 'error') {
            setStreamError(evt.message || 'AI không thể xử lý yêu cầu.');
          } else if (evt.type === 'done' && evt.threadId) {
            resolvedThreadId = evt.threadId;
          }
        },
        controller.signal,
      );

      if (resolvedThreadId) {
        const [threadList, reloadedMsgs] = await Promise.all([
          aiChatApi.getThreads(activeNotebook.id),
          aiChatApi.getMessages(activeNotebook.id, resolvedThreadId),
        ]);
        const safeThreads = Array.isArray(threadList) ? threadList : [];
        const safeMsgs = Array.isArray(reloadedMsgs) ? reloadedMsgs : [];
        setThreads(safeThreads);
        const found = safeThreads.find((t) => t.id === resolvedThreadId) ?? null;
        if (found) setActiveThread(found);
        setMessages(safeMsgs);
      }
    } catch (err: any) {
      if (err?.name !== 'AbortError') {
        setStreamError('Mất kết nối luồng phản hồi AI.');
      }
    } finally {
      setIsStreaming(false);
      setStreamingText('');
      abortRef.current = null;
    }
  };

  const handleStopStream = () => {
    abortRef.current?.abort();
  };

  return (
    <div className="h-[calc(100vh-8rem)] grid grid-cols-1 lg:grid-cols-12 gap-4">
      {/* Left column: Notebooks & Sources */}
      <aside className="lg:col-span-3 bg-white border rounded-xl flex flex-col overflow-hidden">
        <div className="p-3.5 border-b">
          <div className="flex items-center gap-2 font-semibold text-gray-900 text-sm mb-2.5">
            <BookOpen className="w-4 h-4 text-indigo-600" />
            <span>Sổ tay AI (Notebooks)</span>
          </div>
          <form onSubmit={handleCreateNotebook} className="flex gap-1.5">
            <input
              type="text"
              value={newNotebookName}
              onChange={(e) => setNewNotebookName(e.target.value)}
              placeholder="Tên Notebook mới..."
              className="flex-1 px-2.5 py-1.5 text-xs border rounded-lg focus:outline-none focus:ring-2 focus:ring-indigo-500"
            />
            <button
              type="submit"
              className="px-2.5 py-1.5 rounded-lg bg-indigo-600 text-white hover:bg-indigo-700"
              title="Tạo Notebook"
            >
              <Plus className="w-4 h-4" />
            </button>
          </form>
        </div>

        <div className="max-h-44 overflow-y-auto border-b divide-y">
          {notebooks.length === 0 ? (
            <p className="text-xs text-gray-500 p-4 text-center">Chưa có Notebook nào. Hãy tạo mới ở trên.</p>
          ) : (
            notebooks.map((nb) => (
              <div
                key={nb.id}
                onClick={() => setActiveNotebook(nb)}
                className={`px-3.5 py-2.5 flex items-center justify-between cursor-pointer text-xs ${
                  activeNotebook?.id === nb.id ? 'bg-indigo-50 text-indigo-800 font-medium' : 'hover:bg-gray-50 text-gray-700'
                }`}
              >
                <div className="truncate pr-2">
                  <div className="truncate">{nb.name}</div>
                  <div className="text-[11px] text-gray-400">{nb.sourceCount ?? 0} tài liệu</div>
                </div>
                <button
                  type="button"
                  onClick={(e) => {
                    e.stopPropagation();
                    void handleDeleteNotebook(nb.id);
                  }}
                  className="p-1 text-gray-400 hover:text-red-600"
                  title="Xóa Notebook"
                >
                  <Trash2 className="w-3.5 h-3.5" />
                </button>
              </div>
            ))
          )}
        </div>

        {/* Sources in Active Notebook */}
        <div className="flex-1 flex flex-col min-h-0">
          <div className="px-3.5 py-2.5 border-b flex items-center justify-between bg-gray-50">
            <span className="text-xs font-semibold text-gray-700">Tài liệu nguồn ({sources.length}/20)</span>
            <button
              type="button"
              disabled={!activeNotebook || sources.length >= 20}
              onClick={() => setIsSelectModalOpen(true)}
              className="inline-flex items-center gap-1 px-2 py-1 text-xs font-medium rounded-md bg-white border hover:bg-gray-100 text-indigo-700 disabled:opacity-50"
            >
              <Plus className="w-3.5 h-3.5" />
              <span>Thêm</span>
            </button>
          </div>

          <div className="flex-1 overflow-y-auto p-2.5 space-y-2">
            {sources.length === 0 ? (
              <p className="text-xs text-gray-500 text-center py-6">
                Gắn tài liệu đã quét Clean từ Drive để AI trả lời dựa trên nguồn.
              </p>
            ) : (
              sources.map((src) => (
                <div key={src.id} className="p-2.5 rounded-lg border bg-gray-50/70 flex items-start justify-between gap-2">
                  <div className="min-w-0">
                    <div className="flex items-center gap-1.5 text-xs font-medium text-gray-800">
                      <FileText className="w-3.5 h-3.5 text-indigo-600 shrink-0" />
                      <span className="truncate">{src.displayName}</span>
                    </div>
                    <div className="mt-1 flex items-center gap-1.5 text-[11px]">
                      <IndexStatusBadge src={src} />
                    </div>
                  </div>
                  <button
                    type="button"
                    onClick={() => void handleRemoveSource(src.id)}
                    className="p-1 text-gray-400 hover:text-red-600 shrink-0"
                    title="Gỡ khỏi Notebook"
                  >
                    <Trash2 className="w-3.5 h-3.5" />
                  </button>
                </div>
              ))
            )}
          </div>
        </div>
      </aside>

      {/* Center column: Chat Stream */}
      <section className="lg:col-span-6 bg-white border rounded-xl flex flex-col overflow-hidden">
        <div className="px-4 py-3 border-b flex items-center justify-between bg-gray-50">
          <div className="flex items-center gap-2">
            <Sparkles className="w-4 h-4 text-indigo-600" />
            <span className="text-sm font-semibold text-gray-900">
              {activeNotebook ? activeNotebook.name : 'Chọn hoặc tạo Notebook'}
            </span>
          </div>
          <span className="text-[11px] px-2 py-0.5 rounded-full bg-indigo-100 text-indigo-700 font-medium">
            Ollama · qwen2.5:3b
          </span>
        </div>

        <div className="flex-1 overflow-y-auto p-4 space-y-4">
          {!activeNotebook ? (
            <div className="h-full flex flex-col items-center justify-center text-gray-400 text-sm">
              <Bot className="w-10 h-10 mb-2 text-indigo-300" />
              <p>Tạo một Notebook AI và gắn tài liệu để bắt đầu hỏi đáp.</p>
            </div>
          ) : messages.length === 0 && !streamingText ? (
            <div className="h-full flex flex-col items-center justify-center text-gray-400 text-sm text-center px-6">
              <Bot className="w-10 h-10 mb-2 text-indigo-300" />
              <p className="text-gray-600 font-medium">Hỏi đáp trên {sources.length} tài liệu đã gắn</p>
              <p className="text-xs mt-1">
                AI chỉ đọc các đoạn văn bản đã được bóc tách và lập chỉ mục từ các tệp bạn chọn.
              </p>
            </div>
          ) : (
            <>
              {messages.map((msg) => {
                const msgCitations = Array.isArray(msg.citations) ? msg.citations : [];
                return (
                  <div
                    key={msg.id}
                    className={`flex ${msg.role === 'user' ? 'justify-end' : 'justify-start'}`}
                  >
                    <div
                      onClick={() => msgCitations.length > 0 && setActiveCitations(msgCitations)}
                      className={`max-w-[85%] rounded-xl px-3.5 py-2.5 text-sm whitespace-pre-wrap break-words ${
                        msg.role === 'user'
                          ? 'bg-indigo-600 text-white'
                          : 'bg-gray-100 text-gray-800 border border-gray-200 cursor-pointer'
                      }`}
                    >
                      <div>{msg.content}</div>
                      {msg.role === 'assistant' && msgCitations.length > 0 && (
                        <div className="mt-2 pt-2 border-t border-gray-200 flex flex-wrap gap-1.5">
                          {msgCitations.map((c, idx) => (
                            <span
                              key={`${c.fileId}-${c.chunkOrdinal}-${idx}`}
                              className="text-[11px] px-2 py-0.5 rounded bg-white border text-indigo-700"
                            >
                              [{idx + 1}] {c.fileName}
                            </span>
                          ))}
                        </div>
                      )}
                    </div>
                  </div>
                );
              })}

              {streamingText && (
                <div className="flex justify-start">
                  <div className="max-w-[85%] rounded-xl px-3.5 py-2.5 text-sm whitespace-pre-wrap break-words bg-gray-100 text-gray-800 border border-indigo-200">
                    {streamingText}
                  </div>
                </div>
              )}
              <div ref={messagesEndRef} />
            </>
          )}
        </div>

        {skippedWarning && (
          <div className="mx-4 mb-2 px-3 py-2 rounded-lg bg-amber-50 border border-amber-200 text-xs text-amber-800 flex items-center gap-2">
            <AlertCircle className="w-4 h-4 shrink-0" />
            <span>{skippedWarning}</span>
          </div>
        )}

        {streamError && (
          <div className="mx-4 mb-2 px-3 py-2 rounded-lg bg-red-50 border border-red-200 text-xs text-red-700 flex items-center gap-2">
            <AlertCircle className="w-4 h-4 shrink-0" />
            <span>{streamError}</span>
          </div>
        )}

        <form onSubmit={handleSendMessage} className="p-3 border-t bg-gray-50 flex items-center gap-2">
          <input
            type="text"
            value={inputMessage}
            onChange={(e) => setInputMessage(e.target.value)}
            disabled={!activeNotebook || sources.length === 0 || isStreaming}
            placeholder={
              sources.length === 0
                ? 'Hãy gắn ít nhất 1 tài liệu Clean vào Notebook...'
                : 'Đặt câu hỏi về các tài liệu đã chọn...'
            }
            className="flex-1 px-3.5 py-2 text-sm border rounded-lg bg-white focus:outline-none focus:ring-2 focus:ring-indigo-500 disabled:bg-gray-100"
          />
          {isStreaming ? (
            <button
              type="button"
              onClick={handleStopStream}
              className="inline-flex items-center gap-1.5 px-3.5 py-2 rounded-lg bg-red-600 text-white text-sm font-medium hover:bg-red-700"
            >
              <Square className="w-3.5 h-3.5" />
              <span>Dừng</span>
            </button>
          ) : (
            <button
              type="submit"
              disabled={!activeNotebook || sources.length === 0 || !inputMessage.trim()}
              className="inline-flex items-center gap-1.5 px-4 py-2 rounded-lg bg-indigo-600 text-white text-sm font-medium hover:bg-indigo-700 disabled:opacity-50"
            >
              <Send className="w-4 h-4" />
              <span>Gửi</span>
            </button>
          )}
        </form>
      </section>

      {/* Right column: Threads & Citations */}
      <aside className="lg:col-span-3 bg-white border rounded-xl flex flex-col overflow-hidden">
        <div className="px-3.5 py-2.5 border-b flex items-center justify-between bg-gray-50">
          <div className="flex items-center gap-1.5 text-xs font-semibold text-gray-700">
            <MessageSquare className="w-3.5 h-3.5 text-indigo-600" />
            <span>Lịch sử hội thoại</span>
          </div>
          <button
            type="button"
            disabled={!activeNotebook}
            onClick={() => void handleNewThread()}
            className="text-xs px-2 py-1 rounded border bg-white hover:bg-gray-100 text-indigo-700 disabled:opacity-50"
          >
            + Mới
          </button>
        </div>

        <div className="max-h-48 overflow-y-auto border-b divide-y">
          {threads.length === 0 ? (
            <p className="text-xs text-gray-400 p-3 text-center">Chưa có đoạn chat.</p>
          ) : (
            threads.map((th) => (
              <div
                key={th.id}
                onClick={() => setActiveThread(th)}
                className={`px-3 py-2 flex items-center justify-between cursor-pointer text-xs ${
                  activeThread?.id === th.id ? 'bg-indigo-50 text-indigo-800 font-medium' : 'hover:bg-gray-50 text-gray-700'
                }`}
              >
                <span className="truncate pr-2">{th.title}</span>
                <button
                  type="button"
                  onClick={(e) => {
                    e.stopPropagation();
                    void handleDeleteThread(th.id);
                  }}
                  className="p-1 text-gray-400 hover:text-red-600"
                >
                  <Trash2 className="w-3.5 h-3.5" />
                </button>
              </div>
            ))
          )}
        </div>

        <div className="px-3.5 py-2.5 border-b bg-gray-50 text-xs font-semibold text-gray-700">
          Trích dẫn nguồn ({activeCitations.length})
        </div>
        <div className="flex-1 overflow-y-auto p-3 space-y-2.5">
          {activeCitations.length === 0 ? (
            <p className="text-xs text-gray-400 text-center py-6">
              Trích dẫn từ tài liệu sẽ hiển thị tại đây khi AI trả lời.
            </p>
          ) : (
            activeCitations.map((cit, idx) => (
              <div key={`${cit.fileId}-${cit.chunkOrdinal}-${idx}`} className="p-2.5 rounded-lg border bg-gray-50 text-xs space-y-1">
                <div className="font-semibold text-indigo-700">
                  [{idx + 1}] {cit.fileName}
                </div>
                <div className="text-[11px] text-gray-500">
                  Vị trí: {cit.location} · Chunk #{cit.chunkOrdinal}
                </div>
                <p className="text-gray-700 leading-relaxed">{cit.excerpt}</p>
              </div>
            ))
          )}
        </div>
      </aside>

      <SelectDriveFilesModal
        isOpen={isSelectModalOpen}
        onClose={() => setIsSelectModalOpen(false)}
        onConfirm={handleAddSources}
        maxRemaining={Math.max(0, 20 - sources.length)}
      />
    </div>
  );
};
