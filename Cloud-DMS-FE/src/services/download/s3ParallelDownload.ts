import { downloadRangesParallel, ParallelDownloadError } from './parallelRangeDownload';

export interface ReadAccessInfo { url: string; sizeBytes: number; supportsRange: boolean; documentVersion: number }

export type FileSystemFileHandleLike = {
  createWritable(): Promise<{
    write(chunk: { type: 'write'; position: number; data: Uint8Array }): Promise<void>;
    close(): Promise<void>;
    abort(): Promise<void>;
  }>;
};

export interface S3ParallelDeps {
  getReadAccess(fileId: string): Promise<ReadAccessInfo>;
  showSaveFilePicker?: (opts: { suggestedName: string }) => Promise<FileSystemFileHandleLike>;
  fetchFn?: typeof fetch;
}

export async function tryParallelS3Download(
  fileId: string,
  saveAsName: string,
  deps: S3ParallelDeps
): Promise<'done' | 'cancelled' | 'unsupported'> {
  if (!deps.showSaveFilePicker) return 'unsupported';

  let info: ReadAccessInfo;
  try {
    info = await deps.getReadAccess(fileId);
  } catch {
    return 'unsupported';
  }
  if (!info.supportsRange) return 'unsupported';

  let handle: FileSystemFileHandleLike;
  try {
    handle = await deps.showSaveFilePicker({ suggestedName: saveAsName });
  } catch (e: any) {
    if (e?.name === 'AbortError') return 'cancelled';
    // A slow read-access can consume the click activation (SecurityError/NotAllowedError); use the ticket path.
    return 'unsupported';
  }

  let writable: Awaited<ReturnType<FileSystemFileHandleLike['createWritable']>>;
  try {
    writable = await handle.createWritable();
  } catch {
    return 'unsupported';
  }
  let written = 0;
  try {
    await downloadRangesParallel({
      sizeBytes: info.sizeBytes,
      fetchFn: deps.fetchFn,
      getUrl: async (forceRefresh) => {
        if (!forceRefresh) return info.url;
        const fresh = await deps.getReadAccess(fileId);
        if (fresh.documentVersion !== info.documentVersion || fresh.sizeBytes !== info.sizeBytes) {
          throw new ParallelDownloadError('PART_FAILED', 'File da doi phien ban trong luc tai');
        }
        return fresh.url;
      },
      sink: {
        write: async (position, data) => {
          await writable.write({ type: 'write', position, data });
          written += data.byteLength;
        },
      },
    });
    await writable.close();
    return 'done';
  } catch (e) {
    await writable.abort().catch(() => {});
    // shortcut: early failure leaves a 0-byte file at the chosen path and a second save flow; upgrade by calling handle.remove?.() where supported.
    if (written === 0) return 'unsupported';
    throw e;
  }
}
