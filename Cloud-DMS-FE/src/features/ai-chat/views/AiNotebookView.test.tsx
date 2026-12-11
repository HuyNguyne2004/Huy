import React from 'react';
import { render, screen, waitFor } from '@testing-library/react';
import { describe, it, expect, vi, beforeEach } from 'vitest';
import { AiNotebookView } from './AiNotebookView';
import { aiChatApi } from '../api/aiChatApi';

vi.mock('@/context/AuthContext', () => ({
  useAuth: () => ({ user: { id: 'u1', departmentId: 'd1' } }),
}));

describe('AiNotebookView', () => {
  beforeEach(() => {
    vi.restoreAllMocks();
  });

  it('renders cleanly with notebooks, sources, threads, and messages', async () => {
    vi.spyOn(aiChatApi, 'getNotebooks').mockResolvedValue([
      { id: 'nb1', name: 'Sổ tay Kiến trúc', createdAt: '2026-12-02', sourceCount: 1 },
    ]);
    vi.spyOn(aiChatApi, 'getSources').mockResolvedValue([
      {
        id: 'src1',
        fileId: 'f1',
        displayName: 'kien_truc_du_an.txt',
        fileName: 'kien_truc_du_an.txt',
        scanStatus: 'Clean',
        isIndexReady: true,
        addedAt: '2026-12-02',
      },
    ]);
    vi.spyOn(aiChatApi, 'getThreads').mockResolvedValue([
      { id: 't1', notebookId: 'nb1', title: 'Hỏi đáp kiến trúc', createdAt: '2026-12-02' },
    ]);
    vi.spyOn(aiChatApi, 'getMessages').mockResolvedValue([
      { id: 'm1', threadId: 't1', role: 'user', content: 'Tóm tắt?', citations: [], isAborted: false, createdAt: '2026-12-02' },
      {
        id: 'm2',
        threadId: 't1',
        role: 'assistant',
        content: 'Hệ thống dùng Clean Architecture.',
        citations: [{ fileId: 'f1', fileName: 'kien_truc_du_an.txt', location: 'chunk:0', chunkOrdinal: 0, excerpt: 'Clean Architecture...' }],
        isAborted: false,
        createdAt: '2026-12-02',
      },
    ]);

    render(<AiNotebookView />);

    await waitFor(() => {
      expect(screen.getAllByText('Sổ tay Kiến trúc').length).toBeGreaterThan(0);
    });
    expect(await screen.findByText('kien_truc_du_an.txt')).toBeInTheDocument();
    expect(await screen.findByText('Hệ thống dùng Clean Architecture.')).toBeInTheDocument();
    expect(await screen.findByText('Trích dẫn nguồn (1)')).toBeInTheDocument();
  });

  it('does not crash when API returns empty lists', async () => {
    vi.spyOn(aiChatApi, 'getNotebooks').mockResolvedValue([]);
    render(<AiNotebookView />);
    await waitFor(() => {
      expect(screen.getByText(/Chưa có Notebook nào/i)).toBeInTheDocument();
    });
  });
});
