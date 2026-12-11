const ONE_DRIVE_TYPE = 'OneDrive';
const STALE_DAYS = 60;
const MS_PER_DAY = 24 * 60 * 60 * 1000;

export type OneDriveHealth = 'ok' | 'stale' | 'reconnect';

/** Chỉ áp dụng cảnh báo cho OneDrive (type numeric 2 hoặc chuỗi 'OneDrive'). */
function isOneDrive(type: string | number): boolean {
  return type === ONE_DRIVE_TYPE || type === 2;
}

export function getOneDriveHealth(
  p: { type: string | number; isActive?: boolean; status?: string; lastSyncAt?: string },
  now: Date = new Date(),
): OneDriveHealth {
  if (!isOneDrive(p.type)) return 'ok';

  if (p.status === 'ReconnectRequired') return 'reconnect';

  if (p.isActive && p.lastSyncAt) {
    const ageDays = (now.getTime() - new Date(p.lastSyncAt).getTime()) / MS_PER_DAY;
    if (ageDays > STALE_DAYS) return 'stale';
  }

  return 'ok';
}
