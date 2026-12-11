// A trailing Z, or a +hh:mm / -hh:mm (or +hhmm) offset.
const HAS_ZONE = /(Z|[+-]\d{2}:?\d{2})$/i;

/**
 * The backend serialises some DateTime values without a zone designator even
 * though they are UTC; `new Date()` would then read them as local time.
 * Appends `Z` when no designator is present; otherwise returns the value as is.
 */
export function normalizeUtcTimestamp(value: string | null | undefined): string | null {
  if (value === null || value === undefined || value === '') return value ?? null;
  return HAS_ZONE.test(value) ? value : `${value}Z`;
}

/**
 * Safely parse a date string that may be UTC without a trailing Z.
 */
export function parseUtcDate(value: string | null | undefined): Date | null {
  const normalized = normalizeUtcTimestamp(value);
  if (!normalized) return null;
  const date = new Date(normalized);
  return Number.isNaN(date.getTime()) ? null : date;
}

/**
 * Formats a timestamp into relative human-readable time (Vietnamese),
 * handling raw UTC strings without 'Z' accurately against local time.
 */
export function formatRelativeTime(dateString: string, referenceNow = new Date()): string {
  try {
    const date = parseUtcDate(dateString);
    if (!date) return dateString;

    const diffMs = referenceNow.getTime() - date.getTime();
    if (diffMs < 0) return 'Vừa xong';

    const diffSec = Math.floor(diffMs / 1000);
    const diffMin = Math.floor(diffSec / 60);
    const diffHours = Math.floor(diffMin / 60);
    const diffDays = Math.floor(diffHours / 24);

    if (diffSec < 60) return 'Vừa xong';
    if (diffMin < 60) return `${diffMin} phút trước`;
    if (diffHours < 24) return `${diffHours} giờ trước`;
    if (diffDays === 1) return 'Hôm qua';
    if (diffDays < 7) return `${diffDays} ngày trước`;

    return date.toLocaleDateString('vi-VN', {
      day: '2-digit',
      month: '2-digit',
      hour: '2-digit',
      minute: '2-digit',
    });
  } catch {
    return dateString;
  }
}
