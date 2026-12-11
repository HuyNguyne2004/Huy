import React, { useEffect, useRef, useState } from 'react';
import { FolderUp, Upload } from 'lucide-react';
import { driveApi, ArchiveConflict, ArchiveUploadContext, ArchiveUpdateStatus } from '../api/driveApi';
import { pickDirectory } from '../api/pickDirectory';

const failures: Record<string, string> = {
  VERSION_CONFLICT: 'Thư mục đã thay đổi. Làm mới trước khi tải lại.',
  QUOTA_EXCEEDED: 'Không đủ dung lượng để cập nhật thư mục.',
  SCAN_FAILED: 'Không thể xác minh an toàn gói ZIP. Nội dung cũ được giữ nguyên.',
  ACCESS_CHANGED: 'Quyền truy cập đã thay đổi.', SECURITY_UNAVAILABLE: 'Dịch vụ bảo mật chưa sẵn sàng.',
  INVALID_PACKAGE: 'Đường dẫn, cấu trúc hoặc kích thước gói không hợp lệ.',
  EXPIRED: 'Phiên tải lên đã hết hạn.',
};

export function useArchiveUpload(fileId: string, path: string, revision: number, onComplete: () => void) {
  const [context, setContext] = useState<ArchiveUploadContext | null>(null);
  const [job, setJob] = useState<ArchiveUpdateStatus | null>(null);
  const [busy, setBusy] = useState(false);
  const [message, setMessage] = useState('');
  const [error, setError] = useState('');
  const [conflict, setConflict] = useState<ArchiveConflict>('keepBoth');
  const [retryable, setRetryable] = useState(false);
  const fileInput = useRef<HTMLInputElement>(null), folderInput = useRef<HTMLInputElement>(null);
  const inFlight = useRef(false), mounted = useRef(true);
  const completion = useRef(onComplete); completion.current = onComplete;
  const pending = useRef<{ files: File[]; directories: string[]; path: string; version: number; conflict: ArchiveConflict; key: string } | null>(null);
  const storageKey = `archive-update:${fileId}`;
  useEffect(() => { mounted.current = true; return () => { mounted.current = false; }; }, []);
  useEffect(() => {
    let active = true; setContext(null);
    driveApi.getArchiveUploadContext(fileId).then(value => { if (active) setContext(value); })
      .catch(() => { if (active) setContext(null); });
    return () => { active = false; };
  }, [fileId, revision]);
  useEffect(() => {
    const id = sessionStorage.getItem(storageKey);
    if (id) { setJob({ id, status: 'Queued' }); setBusy(true); inFlight.current = true; }
  }, [storageKey]);
  useEffect(() => {
    if (!job || ['Completed', 'Failed', 'Cancelled'].includes(job.status)) return;
    let active = true;
    let timer: ReturnType<typeof setTimeout>;
    const poll = async () => {
      try {
        const next = await driveApi.getArchiveUpdate(job.id);
        if (!active) return;
        if (next.status === 'Completed' || next.status === 'Failed' || next.status === 'Cancelled') {
          setJob(next); setBusy(false); inFlight.current = false; pending.current = null;
          sessionStorage.removeItem(storageKey);
          if (next.status === 'Completed') { setMessage('Đã thêm tệp vào thư mục.'); completion.current(); }
          else { setMessage(''); setError(next.status === 'Cancelled' ? 'Đã hủy cập nhật.' : failures[next.failureCode ?? ''] ?? 'Cập nhật thất bại. Nội dung cũ được giữ nguyên.'); }
          return;
        }
        setMessage(next.status === 'Preparing' ? 'Đang chuẩn bị tệp…' : 'Đang cập nhật thư mục… Bạn có thể tiếp tục duyệt nội dung cũ.');
      } catch {
        if (!active) return;
        setMessage('Chưa lấy được trạng thái cập nhật. Đang thử lại…');
      }
      if (active) timer = setTimeout(() => { void poll(); }, 2000);
    };
    void poll();
    return () => { active = false; clearTimeout(timer); };
  }, [job?.id, job?.status, storageKey]);

  const send = async () => {
    const upload = pending.current;
    if (!upload || inFlight.current) return;
    inFlight.current = true; setBusy(true); setRetryable(false); setError('');
    try {
      const next = await driveApi.addArchiveFiles(fileId, upload.files, upload.directories, upload.path,
        upload.version, upload.conflict, upload.key, percent => { if (mounted.current) setMessage(`Đang tải tệp lên: ${percent}%`); });
      sessionStorage.setItem(storageKey, next.id);
      if (!mounted.current) return;
      // Poll even terminal replays so all completion/failure cleanup follows one path.
      setJob({ ...next, status: 'Queued' });
      setMessage('Đang cập nhật thư mục…');
    } catch (cause) {
      if (!mounted.current) return;
      inFlight.current = false; setBusy(false); setMessage(''); setRetryable(true);
      setError(cause instanceof Error ? cause.message : 'Không thể tải tệp. Thử lại để kiểm tra cùng yêu cầu.');
    }
  };
  const select = (files: FileList, directories: string[] = []) => {
    if (!context?.canUpload || inFlight.current || (!files.length && !directories.length)) return;
    const selected = Array.from(files);
    if (selected.length > 1000 || selected.reduce((sum, item) => sum + item.size, 0) > context.maxBytes) {
      setError('Lựa chọn vượt giới hạn tải lên.'); return;
    }
    pending.current = { files: selected, directories, path, version: context.documentVersion, conflict, key: crypto.randomUUID() };
    void send();
  };
  const actions = context?.canUpload ? <div className="flex flex-wrap items-center gap-2">
    <input ref={fileInput} type="file" multiple className="hidden" aria-label="Chọn tệp thêm vào thư mục" disabled={busy}
      onChange={event => { if (event.target.files) select(event.target.files); event.target.value = ''; }} />
    <input ref={folderInput} type="file" multiple className="hidden" aria-label="Chọn thư mục để thêm" disabled={busy}
      {...({ webkitdirectory: '', directory: '' } as Record<string, string>)}
      onChange={event => { if (event.target.files) select(event.target.files); event.target.value = ''; }} />
    <button type="button" disabled={busy} onClick={() => fileInput.current?.click()}
      className="inline-flex items-center gap-2 px-4 py-2 rounded-full border border-slate-200 text-sm font-semibold hover:bg-slate-50 disabled:opacity-40">
      <Upload className="w-4 h-4 text-blue-600" />Tải tệp lên</button>
    <button type="button" disabled={busy} onClick={() => { void pickDirectory(() => folderInput.current?.click(), select, setError, context.maxBytes); }}
      className="inline-flex items-center gap-2 px-4 py-2 rounded-full border border-slate-200 text-sm font-semibold hover:bg-slate-50 disabled:opacity-40">
      <FolderUp className="w-4 h-4 text-blue-600" />Tải thư mục lên</button>
    <label className="text-xs text-slate-600">Tệp trùng tên
      <select aria-label="Xử lý tệp trùng tên" value={conflict} disabled={busy} onChange={event => setConflict(event.target.value as ArchiveConflict)}
        className="ml-2 rounded-lg border border-slate-200 px-2 py-1.5 bg-white">
        <option value="keepBoth">Giữ cả hai</option><option value="skip">Bỏ qua</option><option value="replace">Thay thế</option>
      </select>
    </label>
  </div> : null;
  const feedback = <>
    {message && <p role="status" className="text-sm text-slate-600">{message}</p>}
    {error && <p role="alert" className="text-sm text-rose-600">{error}</p>}
    {retryable && <button type="button" onClick={() => { void send(); }} className="text-sm text-blue-600">Thử lại tải lên</button>}
    {busy && job && <button type="button" className="text-sm text-slate-600" onClick={async () => {
      try { await driveApi.cancelArchiveUpdate(job.id); }
      catch { setError('Không thể hủy lúc này. Vui lòng thử lại.'); }
    }}>Hủy cập nhật</button>}
  </>;
  return { actions, feedback, onUploadFile: context?.canUpload && !busy ? select : undefined };
}
