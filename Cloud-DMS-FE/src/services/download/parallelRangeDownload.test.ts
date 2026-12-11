import { describe, expect, it, vi } from 'vitest';
import {
  downloadRangesParallel,
  ParallelDownloadError,
  type ParallelRangeOptions,
} from './parallelRangeDownload';

const makeSource = (size: number) => Uint8Array.from({ length: size }, (_, i) => (i * 7 + 3) % 251);

function setup(size: number, handler?: (n: number, range: [number, number], url: string) => Response | undefined) {
  const source = makeSource(size);
  const out = new Uint8Array(size);
  let writes = 0;
  let active = 0;
  let maxActive = 0;
  const ranges: string[] = [];
  const calls: Array<{ url: string; range: string }> = [];
  const fetchFn = vi.fn(async (url: RequestInfo | URL, init?: RequestInit) => {
    const range = (init?.headers as Record<string, string>).Range;
    ranges.push(range);
    calls.push({ url: String(url), range });
    const [a, b] = range.replace('bytes=', '').split('-').map(Number);
    active++;
    maxActive = Math.max(maxActive, active);
    for (let i = 0; i < 5; i++) await Promise.resolve();
    active--;
    const custom = handler?.(calls.length, [a, b], String(url));
    if (custom) return custom;
    return new Response(source.slice(a, b + 1), { status: 206, headers: { 'Content-Range': `bytes ${a}-${b}/${size}` } });
  }) as unknown as typeof fetch;
  const opts: ParallelRangeOptions = {
    sizeBytes: size,
    partSizeBytes: 8,
    concurrency: 3,
    retryDelayMs: 0,
    getUrl: vi.fn(async (force: boolean) => (force ? 'https://s3/new' : 'https://s3/old')),
    sink: { write: async (pos, data) => { writes++; out.set(data, pos); } },
    fetchFn,
  };
  return { source, out, opts, ranges, calls, fetchFn, writes: () => writes, maxActive: () => maxActive };
}

const codeOf = async (p: Promise<void>) => {
  try { await p; } catch (e) { return (e as ParallelDownloadError).code; }
  return 'NO_ERROR';
};

describe('downloadRangesParallel', () => {
  it('ghep dung noi dung khi tai 3 part song song', async () => {
    const t = setup(20);
    const progress: number[] = [];
    await downloadRangesParallel({ ...t.opts, onProgress: (n) => progress.push(n) });
    expect(Array.from(t.out)).toEqual(Array.from(t.source));
    expect(t.maxActive()).toBe(3);
    expect(progress[progress.length - 1]).toBe(20);
  });

  it('part cuoi ngan hon part size', async () => {
    const t = setup(17);
    await downloadRangesParallel(t.opts);
    expect(t.ranges).toContain('bytes=16-16');
    expect(Array.from(t.out)).toEqual(Array.from(t.source));
  });

  it('403 thi xin URL moi mot lan roi tiep tuc', async () => {
    let denied = false;
    const t = setup(20, (_n, [a]) => {
      if (a === 8 && !denied) { denied = true; return new Response('', { status: 403 }); }
    });
    await downloadRangesParallel(t.opts);
    expect(t.opts.getUrl).toHaveBeenCalledWith(true);
    expect((t.opts.getUrl as ReturnType<typeof vi.fn>).mock.calls.filter((c) => c[0] === true)).toHaveLength(1);
    expect(Array.from(t.out)).toEqual(Array.from(t.source));
  });

  it('server tra 200 thay vi 206 thi nem RANGE_UNSUPPORTED', async () => {
    const t = setup(20, () => new Response(new Uint8Array(20), { status: 200 }));
    expect(await codeOf(downloadRangesParallel(t.opts))).toBe('RANGE_UNSUPPORTED');
    expect(t.writes()).toBe(0);
    expect(t.fetchFn).toHaveBeenCalledTimes(3);
  });

  it('part tra thieu byte thi coi la loi PART_FAILED', async () => {
    const t = setup(8, () => new Response(new Uint8Array(3), { status: 206, headers: { 'Content-Range': 'bytes 0-7/8' } }));
    expect(await codeOf(downloadRangesParallel({ ...t.opts, maxRetries: 2 }))).toBe('PART_FAILED');
    expect(t.fetchFn).toHaveBeenCalledTimes(3);
    expect(t.writes()).toBe(0);
  });

  it('Content-Range co tong khac sizeBytes thi PART_FAILED, khong ghi, khong retry', async () => {
    const t = setup(8, (_n, [a, b]) => new Response(new Uint8Array(b - a + 1), { status: 206, headers: { 'Content-Range': `bytes ${a}-${b}/999` } }));
    expect(await codeOf(downloadRangesParallel(t.opts))).toBe('PART_FAILED');
    expect(t.writes()).toBe(0);
    expect(t.fetchFn).toHaveBeenCalledTimes(1);
  });

  it('thieu Content-Range thi PART_FAILED va khong ghi', async () => {
    const t = setup(8, (_n, [a, b]) => new Response(new Uint8Array(b - a + 1), { status: 206 }));
    expect(await codeOf(downloadRangesParallel(t.opts))).toBe('PART_FAILED');
    expect(t.writes()).toBe(0);
  });

  it('getUrl(true) reject mot lan thi lan thu sau goi lai getUrl va hoan tat', async () => {
    const t = setup(8, (_n, _r, url) => (url === 'https://s3/old' ? new Response('', { status: 403 }) : undefined));
    let refreshes = 0;
    const getUrl = vi.fn(async (force: boolean) => {
      if (!force) return 'https://s3/old';
      if (refreshes++ === 0) throw new Error('read-access down');
      return 'https://s3/new';
    });
    await downloadRangesParallel({ ...t.opts, getUrl, maxRetries: 3 });
    expect(refreshes).toBe(2);
    expect(Array.from(t.out)).toEqual(Array.from(t.source));
  });

  it('loi mang thoang qua duoc thu lai roi thanh cong', async () => {
    let failed = false;
    const t = setup(8);
    const real = t.opts.fetchFn!;
    const fetchFn = vi.fn(async (u: RequestInfo | URL, i?: RequestInit) => {
      if (!failed) { failed = true; throw new TypeError('network'); }
      return real(u, i);
    }) as unknown as typeof fetch;
    await downloadRangesParallel({ ...t.opts, fetchFn });
    expect(fetchFn).toHaveBeenCalledTimes(2);
    expect(Array.from(t.out)).toEqual(Array.from(t.source));
  });

  it('abort signal thi nem ABORTED', async () => {
    const t = setup(20);
    const ac = new AbortController();
    ac.abort();
    expect(await codeOf(downloadRangesParallel({ ...t.opts, signal: ac.signal }))).toBe('ABORTED');
    expect(t.writes()).toBe(0);
  });

  describe('tham so dau vao', () => {
    const cases: Array<[string, Partial<ParallelRangeOptions>]> = [
      ['sizeBytes NaN', { sizeBytes: NaN }],
      ['sizeBytes am', { sizeBytes: -1 }],
      ['sizeBytes khong nguyen', { sizeBytes: 1.5 }],
      ['partSizeBytes = 0', { partSizeBytes: 0 }],
      ['concurrency = 0', { concurrency: 0 }],
    ];
    it.each(cases)('%s thi nem PART_FAILED truoc khi fetch/ghi', async (_n, override) => {
      const t = setup(20);
      expect(await codeOf(downloadRangesParallel({ ...t.opts, ...override }))).toBe('PART_FAILED');
      expect(t.fetchFn).not.toHaveBeenCalled();
      expect(t.writes()).toBe(0);
    });

    it('sizeBytes = 0 la no-op hop le va goi onProgress(0) mot lan', async () => {
      const t = setup(0);
      const onProgress = vi.fn();
      await downloadRangesParallel({ ...t.opts, onProgress });
      expect(onProgress.mock.calls).toEqual([[0]]);
      expect(t.fetchFn).not.toHaveBeenCalled();
      expect(t.opts.getUrl).not.toHaveBeenCalled();
    });
  });

  describe('URL ky het han giua chung', () => {
    const OLD = 'https://s3/old';
    it('3 part dong thoi cung 403 thi chi xin URL moi dung 1 lan va retry dung URL moi', async () => {
      const t = setup(24, (_n, _r, url) => (url === OLD ? new Response('', { status: 403 }) : undefined));
      await downloadRangesParallel(t.opts);
      const forced = (t.opts.getUrl as ReturnType<typeof vi.fn>).mock.calls.filter((c) => c[0] === true);
      expect(forced).toHaveLength(1);
      expect(t.calls.filter((c) => c.url === OLD)).toHaveLength(3);
      const after = t.calls.filter((c) => c.url !== OLD);
      expect(after).toHaveLength(3);
      expect(after.every((c) => c.url === 'https://s3/new')).toBe(true);
      expect(Array.from(t.out)).toEqual(Array.from(t.source));
    });

    it('403 lien tuc thi tieu hao luot thu va ket thuc PART_FAILED', async () => {
      const t = setup(8, () => new Response('', { status: 403 }));
      expect(await codeOf(downloadRangesParallel({ ...t.opts, maxRetries: 2 }))).toBe('PART_FAILED');
      expect(t.fetchFn).toHaveBeenCalledTimes(3);
      expect(t.writes()).toBe(0);
    });
  });

  describe('loi va huy', () => {
    const flush = async () => { for (let i = 0; i < 50; i++) await Promise.resolve(); };

    it('part loi vinh vien thi huy worker khac va khong ghi sau khi da reject', async () => {
      const t = setup(24);
      const signals: AbortSignal[] = [];
      const real = t.opts.fetchFn!;
      const fetchFn = vi.fn(async (u: RequestInfo | URL, i?: RequestInit) => {
        const range = (i?.headers as Record<string, string>).Range;
        if (range === 'bytes=0-7') return new Response('', { status: 500 });
        signals.push(i!.signal!);
        for (let k = 0; k < 20; k++) await Promise.resolve(); // bo qua abort de thu guard truoc khi ghi
        return real(u, i);
      }) as unknown as typeof fetch;
      let rejected = false;
      let writesAtReject = -1;
      await downloadRangesParallel({ ...t.opts, fetchFn, maxRetries: 0 }).catch((e) => {
        rejected = true;
        writesAtReject = t.writes();
        expect((e as ParallelDownloadError).code).toBe('PART_FAILED');
      });
      expect(rejected).toBe(true);
      await flush();
      expect(t.writes()).toBe(writesAtReject);
      expect(t.writes()).toBe(0);
      expect(signals.length).toBeGreaterThan(0);
      expect(signals.every((s) => s.aborted)).toBe(true);
    });

    it('nguoi dung abort giua chung thi nem ABORTED', async () => {
      const t = setup(24);
      const ac = new AbortController();
      let started = 0;
      const fetchFn = vi.fn((_u: RequestInfo | URL, i?: RequestInit) => {
        started++;
        return new Promise<Response>((_res, rej) => {
          i!.signal!.addEventListener('abort', () => rej(new DOMException('aborted', 'AbortError')));
        });
      }) as unknown as typeof fetch;
      const p = downloadRangesParallel({ ...t.opts, fetchFn, signal: ac.signal });
      await flush();
      expect(started).toBe(3);
      ac.abort();
      expect(await codeOf(p)).toBe('ABORTED');
      expect(t.writes()).toBe(0);
    });
  });
});
