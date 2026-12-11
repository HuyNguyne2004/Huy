import { describe, it, expect, vi } from 'vitest';
import { tryParallelS3Download, type S3ParallelDeps } from './s3ParallelDownload';

const mkWritable = () => ({
  write: vi.fn(async (_c: { type: 'write'; position: number; data: Uint8Array }) => {}),
  close: vi.fn(async () => {}),
  abort: vi.fn(async () => {}),
});

const rangeFetch = (bytes: Uint8Array, status = 206) =>
  vi.fn(async (_url: any, init: any) => {
    const m = /bytes=(\d+)-(\d+)/.exec(init.headers.Range)!;
    return new Response(bytes.slice(+m[1], +m[2] + 1), { status, headers: { 'Content-Range': `bytes ${m[1]}-${m[2]}/${bytes.length}` } });
  }) as unknown as typeof fetch;

function setup(over: Partial<S3ParallelDeps> = {}, size = 10) {
  const bytes = Uint8Array.from({ length: size }, (_, i) => i + 1);
  const writable = mkWritable();
  const getReadAccess = vi.fn(async () => ({ url: 'https://s3/u1', sizeBytes: size, supportsRange: true, documentVersion: 7 }));
  const showSaveFilePicker = vi.fn(async () => ({ createWritable: async () => writable }));
  const fetchFn = rangeFetch(bytes);
  const deps: S3ParallelDeps = { getReadAccess, showSaveFilePicker, fetchFn, ...over };
  return { bytes, writable, getReadAccess, showSaveFilePicker, fetchFn, deps };
}

describe('tryParallelS3Download', () => {
  it('khong co showSaveFilePicker thi unsupported va khong goi getReadAccess', async () => {
    const s = setup({ showSaveFilePicker: undefined });
    expect(await tryParallelS3Download('f', 'a.zip', s.deps)).toBe('unsupported');
    expect(s.getReadAccess).not.toHaveBeenCalled();
  });

  it('getReadAccess nem loi thi unsupported va khong mo picker', async () => {
    const s = setup({ getReadAccess: vi.fn(async () => { throw new Error('403'); }) });
    expect(await tryParallelS3Download('f', 'a.zip', s.deps)).toBe('unsupported');
    expect(s.showSaveFilePicker).not.toHaveBeenCalled();
  });

  it('supportsRange=false thi unsupported va khong mo picker', async () => {
    const s = setup({ getReadAccess: vi.fn(async () => ({ url: 'u', sizeBytes: 10, supportsRange: false, documentVersion: 7 })) });
    expect(await tryParallelS3Download('f', 'a.zip', s.deps)).toBe('unsupported');
    expect(s.showSaveFilePicker).not.toHaveBeenCalled();
  });

  it('picker nem AbortError thi cancelled va khong fetch', async () => {
    const s = setup({ showSaveFilePicker: vi.fn(async () => { throw new DOMException('x', 'AbortError'); }) });
    expect(await tryParallelS3Download('f', 'a.zip', s.deps)).toBe('cancelled');
    expect(s.fetchFn).not.toHaveBeenCalled();
  });

  it('thanh cong thi done, writable.close duoc goi, du lieu dung vi tri', async () => {
    const s = setup();
    expect(await tryParallelS3Download('f', 'a.zip', s.deps)).toBe('done');
    expect(s.showSaveFilePicker).toHaveBeenCalledWith({ suggestedName: 'a.zip' });
    expect(s.writable.close).toHaveBeenCalledTimes(1);
    expect(s.writable.abort).not.toHaveBeenCalled();
    const out = new Uint8Array(10);
    for (const [c] of s.writable.write.mock.calls) out.set(c.data, c.position);
    expect(Array.from(out)).toEqual(Array.from(s.bytes));
  });

  it('RANGE_UNSUPPORTED truoc khi ghi byte nao thi abort writable va tra unsupported', async () => {
    const s = setup({ fetchFn: rangeFetch(new Uint8Array(10), 200) });
    expect(await tryParallelS3Download('f', 'a.zip', s.deps)).toBe('unsupported');
    expect(s.writable.abort).toHaveBeenCalledTimes(1);
    expect(s.writable.close).not.toHaveBeenCalled();
  });

  it('loi sau khi da ghi byte thi abort writable va nem loi (khong tra unsupported)', async () => {
    const size = 8 * 1024 * 1024 + 1; // 2 part
    const s = setup({}, size);
    const fetchFn = vi.fn(async (_u: any, init: any) => {
      const m = /bytes=(\d+)-(\d+)/.exec(init.headers.Range)!;
      if (+m[1] === 0) return new Response(s.bytes.slice(0, +m[2] + 1), { status: 206, headers: { 'Content-Range': `bytes 0-${m[2]}/${size}` } });
      // part 2 chi phan hoi sau khi part 1 da ghi xong
      while (s.writable.write.mock.calls.length === 0) await new Promise((r) => setTimeout(r, 5));
      return new Response('', { status: 200 });
    }) as unknown as typeof fetch;
    await expect(tryParallelS3Download('f', 'a.zip', { ...s.deps, fetchFn })).rejects.toMatchObject({ code: 'RANGE_UNSUPPORTED' });
    expect(s.writable.write).toHaveBeenCalledTimes(1);
    expect(s.writable.abort).toHaveBeenCalledTimes(1);
    expect(s.writable.close).not.toHaveBeenCalled();
  });

  it('close that bai sau khi da ghi byte thi abort writable va nem loi', async () => {
    const s = setup();
    s.writable.close.mockRejectedValueOnce(new Error('close failed'));
    await expect(tryParallelS3Download('f', 'a.zip', s.deps)).rejects.toThrow('close failed');
    expect(s.writable.abort).toHaveBeenCalledTimes(1);
  });

  it('lam moi URL: getReadAccess duoc goi lai khi part nhan 403', async () => {
    const s = setup();
    const getReadAccess = vi
      .fn()
      .mockResolvedValueOnce({ url: 'https://s3/old', sizeBytes: 10, supportsRange: true, documentVersion: 7 })
      .mockResolvedValueOnce({ url: 'https://s3/new', sizeBytes: 10, supportsRange: true, documentVersion: 7 });
    const seen: string[] = [];
    const fetchFn = vi.fn(async (url: any, init: any) => {
      seen.push(String(url));
      if (String(url).endsWith('/old')) return new Response('', { status: 403 });
      const m = /bytes=(\d+)-(\d+)/.exec(init.headers.Range)!;
      return new Response(s.bytes.slice(+m[1], +m[2] + 1), { status: 206, headers: { 'Content-Range': `bytes ${m[1]}-${m[2]}/10` } });
    }) as unknown as typeof fetch;
    const r = await tryParallelS3Download('f', 'a.zip', { ...s.deps, getReadAccess, fetchFn });
    expect(r).toBe('done');
    expect(getReadAccess).toHaveBeenCalledTimes(2);
    expect(seen).toEqual(['https://s3/old', 'https://s3/new']);
  });

  it('lam moi URL tra documentVersion khac thi abort writable, khong bao gio done', async () => {
    const s = setup();
    const getReadAccess = vi
      .fn()
      .mockResolvedValueOnce({ url: 'https://s3/old', sizeBytes: 10, supportsRange: true, documentVersion: 7 })
      .mockResolvedValue({ url: 'https://s3/new', sizeBytes: 10, supportsRange: true, documentVersion: 8 });
    const fetchFn = vi.fn(async (url: any, init: any) => {
      if (String(url).endsWith('/old')) return new Response('', { status: 403 });
      const m = /bytes=(\d+)-(\d+)/.exec(init.headers.Range)!;
      return new Response(s.bytes.slice(+m[1], +m[2] + 1), { status: 206, headers: { 'Content-Range': `bytes ${m[1]}-${m[2]}/10` } });
    }) as unknown as typeof fetch;
    const r = await tryParallelS3Download('f', 'a.zip', { ...s.deps, getReadAccess, fetchFn }).catch((e) => e);
    expect(r).not.toBe('done');
    expect(s.writable.close).not.toHaveBeenCalled();
    expect(s.writable.abort).toHaveBeenCalledTimes(1);
    expect(s.writable.write).not.toHaveBeenCalled();
  });

  it('lam moi URL tra sizeBytes khac thi khong ghi va khong done', async () => {
    const s = setup();
    const getReadAccess = vi
      .fn()
      .mockResolvedValueOnce({ url: 'https://s3/old', sizeBytes: 10, supportsRange: true, documentVersion: 7 })
      .mockResolvedValue({ url: 'https://s3/new', sizeBytes: 12, supportsRange: true, documentVersion: 7 });
    const fetchFn = vi.fn(async (url: any, init: any) => {
      if (String(url).endsWith('/old')) return new Response('', { status: 403 });
      const m = /bytes=(\d+)-(\d+)/.exec(init.headers.Range)!;
      return new Response(s.bytes.slice(+m[1], +m[2] + 1), { status: 206, headers: { 'Content-Range': `bytes ${m[1]}-${m[2]}/10` } });
    }) as unknown as typeof fetch;
    const r = await tryParallelS3Download('f', 'a.zip', { ...s.deps, getReadAccess, fetchFn }).catch((e) => e);
    expect(r).not.toBe('done');
    expect(s.writable.close).not.toHaveBeenCalled();
  });

  it('picker nem loi khac AbortError (SecurityError) thi unsupported va khong fetch', async () => {
    const s = setup({ showSaveFilePicker: vi.fn(async () => { throw new DOMException('x', 'SecurityError'); }) });
    expect(await tryParallelS3Download('f', 'a.zip', s.deps)).toBe('unsupported');
    expect(s.fetchFn).not.toHaveBeenCalled();
  });

  it('createWritable nem loi thi unsupported va khong fetch', async () => {
    const s = setup({ showSaveFilePicker: vi.fn(async () => ({ createWritable: async () => { throw new Error('denied'); } })) });
    expect(await tryParallelS3Download('f', 'a.zip', s.deps)).toBe('unsupported');
    expect(s.fetchFn).not.toHaveBeenCalled();
  });
});
