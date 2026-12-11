export const PARALLEL_DOWNLOAD_CONCURRENCY = 3;
export const PARALLEL_DOWNLOAD_PART_BYTES = 8 * 1024 * 1024;

export interface RangeSink {
  write(position: number, data: Uint8Array): Promise<void>;
}

export type ParallelDownloadErrorCode = 'RANGE_UNSUPPORTED' | 'PART_FAILED' | 'ABORTED';

export class ParallelDownloadError extends Error {
  code: ParallelDownloadErrorCode;
  constructor(code: ParallelDownloadErrorCode, message?: string) {
    super(message ?? code);
    this.name = 'ParallelDownloadError';
    this.code = code;
  }
}

export interface ParallelRangeOptions {
  sizeBytes: number;
  partSizeBytes?: number;
  concurrency?: number;
  getUrl(forceRefresh: boolean): Promise<string>;
  sink: RangeSink;
  fetchFn?: typeof fetch;
  signal?: AbortSignal;
  maxRetries?: number;
  retryDelayMs?: number;
  onProgress?(doneBytes: number): void;
}

const sleep = (ms: number, signal: AbortSignal) =>
  new Promise<void>((resolve) => {
    if (ms <= 0 || signal.aborted) return resolve();
    const t = setTimeout(done, ms);
    function done() { clearTimeout(t); signal.removeEventListener('abort', done); resolve(); }
    signal.addEventListener('abort', done);
  });

export async function downloadRangesParallel(opts: ParallelRangeOptions): Promise<void> {
  const {
    sizeBytes, getUrl, sink, signal: external, onProgress,
    partSizeBytes = PARALLEL_DOWNLOAD_PART_BYTES,
    concurrency = PARALLEL_DOWNLOAD_CONCURRENCY,
    maxRetries = 3,
    retryDelayMs = 500,
  } = opts;
  if (!Number.isSafeInteger(sizeBytes) || sizeBytes < 0) {
    throw new ParallelDownloadError('PART_FAILED', `sizeBytes khong hop le: ${sizeBytes}`);
  }
  if (!Number.isSafeInteger(partSizeBytes) || partSizeBytes < 1) {
    throw new ParallelDownloadError('PART_FAILED', `partSizeBytes khong hop le: ${partSizeBytes}`);
  }
  if (!Number.isSafeInteger(concurrency) || concurrency < 1) {
    throw new ParallelDownloadError('PART_FAILED', `concurrency khong hop le: ${concurrency}`);
  }
  if (sizeBytes === 0) {
    onProgress?.(0);
    return;
  }
  const fetchFn = opts.fetchFn ?? fetch;
  const partCount = Math.ceil(sizeBytes / partSizeBytes);

  const ctrl = new AbortController();
  let firstError: ParallelDownloadError | undefined;
  const fail = (e: unknown) => {
    if (!firstError) {
      firstError = e instanceof ParallelDownloadError ? e : new ParallelDownloadError('PART_FAILED', String(e));
      ctrl.abort();
    }
  };
  const onExternalAbort = () => fail(new ParallelDownloadError('ABORTED'));
  if (external?.aborted) onExternalAbort();
  external?.addEventListener('abort', onExternalAbort);

  // Single-flight: workers that saw the same expired URL share one refresh.
  let urlP: Promise<string> | undefined;
  // A rejected shared promise is dropped so the next attempt calls getUrl again.
  const track = (p: Promise<string>) => {
    p.catch(() => { if (urlP === p) urlP = undefined; });
    return p;
  };
  const currentUrl = () => (urlP ??= track(getUrl(false)));
  const refreshUrl = (used: Promise<string>) => {
    if (urlP === used) urlP = track(getUrl(true));
    return urlP!;
  };

  let done = 0;
  const fetchPart = async (index: number) => {
    const start = index * partSizeBytes;
    const end = Math.min(start + partSizeBytes, sizeBytes) - 1;
    const expected = end - start + 1;
    let lastReason = '';
    for (let attempt = 0; attempt <= maxRetries; attempt++) {
      if (ctrl.signal.aborted) return;
      if (attempt > 0) await sleep(retryDelayMs * 2 ** (attempt - 1), ctrl.signal);
      if (ctrl.signal.aborted) return;
      const used = currentUrl();
      try {
        const res = await fetchFn(await used, { headers: { Range: `bytes=${start}-${end}` }, signal: ctrl.signal });
        if (res.status === 200) throw new ParallelDownloadError('RANGE_UNSUPPORTED', 'Server khong ho tro Range');
        if (res.status === 403) {
          lastReason = 'HTTP 403';
          await refreshUrl(used);
          continue;
        }
        if (res.status !== 206) { lastReason = `HTTP ${res.status}`; continue; }
        const total = /\/(\d+)\s*$/.exec(res.headers.get('Content-Range') ?? '')?.[1];
        if (total === undefined || Number(total) !== sizeBytes) {
          throw new ParallelDownloadError('PART_FAILED', `Content-Range tong khong khop: ${total ?? 'thieu'}/${sizeBytes}`);
        }
        const data = new Uint8Array(await res.arrayBuffer());
        if (data.byteLength !== expected) { lastReason = `thieu byte ${data.byteLength}/${expected}`; continue; }
        if (ctrl.signal.aborted) return;
        await sink.write(start, data);
        done += expected;
        onProgress?.(done);
        return;
      } catch (e) {
        if (e instanceof ParallelDownloadError) throw e;
        if (ctrl.signal.aborted) return;
        lastReason = String(e);
      }
    }
    throw new ParallelDownloadError('PART_FAILED', `Part ${index} that bai: ${lastReason}`);
  };

  let next = 0;
  const worker = async () => {
    while (!ctrl.signal.aborted && next < partCount) {
      try { await fetchPart(next++); } catch (e) { fail(e); }
    }
  };

  try {
    await Promise.all(Array.from({ length: Math.min(concurrency, partCount) }, worker));
  } finally {
    external?.removeEventListener('abort', onExternalAbort);
  }
  if (firstError) throw firstError;
}
