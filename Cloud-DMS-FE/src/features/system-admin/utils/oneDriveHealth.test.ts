import { describe, it, expect } from 'vitest';
import { getOneDriveHealth } from './oneDriveHealth';

describe('getOneDriveHealth', () => {
  it('Reconnect_When_Status_ReconnectRequired', () => {
    const result = getOneDriveHealth({ type: 'OneDrive', isActive: true, status: 'ReconnectRequired' });
    expect(result).toBe('reconnect');
  });

  it('Stale_At_61_Days_But_Ok_At_59', () => {
    const now = new Date('2026-12-09T00:00:00Z');
    const days = (n: number) => new Date(now.getTime() - n * 24 * 60 * 60 * 1000).toISOString();

    const stale = getOneDriveHealth({ type: 'OneDrive', isActive: true, lastSyncAt: days(61) }, now);
    expect(stale).toBe('stale');

    const ok = getOneDriveHealth({ type: 'OneDrive', isActive: true, lastSyncAt: days(59) }, now);
    expect(ok).toBe('ok');
  });

  it('Ok_For_Google_Even_If_Old', () => {
    const now = new Date('2026-12-09T00:00:00Z');
    const veryOld = new Date(now.getTime() - 400 * 24 * 60 * 60 * 1000).toISOString();
    const result = getOneDriveHealth({ type: 'Google Drive', isActive: true, lastSyncAt: veryOld }, now);
    expect(result).toBe('ok');
  });
});
