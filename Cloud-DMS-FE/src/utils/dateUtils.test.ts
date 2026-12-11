import { describe, it, expect } from 'vitest';
import { normalizeUtcTimestamp, parseUtcDate, formatRelativeTime } from './dateUtils';

describe('dateUtils', () => {
  describe('normalizeUtcTimestamp', () => {
    it('appends Z when timestamp has no timezone offset', () => {
      expect(normalizeUtcTimestamp('2026-11-29T18:03:38')).toBe('2026-11-29T18:03:38Z');
      expect(normalizeUtcTimestamp('2026-11-29T18:03:38.123456')).toBe('2026-11-29T18:03:38.123456Z');
    });

    it('keeps existing Z or timezone offset intact', () => {
      expect(normalizeUtcTimestamp('2026-11-29T18:03:38Z')).toBe('2026-11-29T18:03:38Z');
      expect(normalizeUtcTimestamp('2026-11-29T18:03:38+07:00')).toBe('2026-11-29T18:03:38+07:00');
    });

    it('handles null and empty input safely', () => {
      expect(normalizeUtcTimestamp(null)).toBeNull();
      expect(normalizeUtcTimestamp(undefined)).toBeNull();
      expect(normalizeUtcTimestamp('')).toBe('');
    });
  });

  describe('parseUtcDate', () => {
    it('parses raw UTC string without Z as true UTC', () => {
      const date = parseUtcDate('2026-11-29T18:03:38');
      expect(date).not.toBeNull();
      expect(date!.toISOString()).toBe('2026-11-29T18:03:38.000Z');
    });

    it('returns null on invalid date strings', () => {
      expect(parseUtcDate('invalid-date')).toBeNull();
      expect(parseUtcDate(null)).toBeNull();
      expect(parseUtcDate('')).toBeNull();
    });
  });

  describe('formatRelativeTime', () => {
    const rawUtcString = '2026-11-29T18:03:38'; // Raw UTC time serialized without 'Z'

    it('returns "Vừa xong" when timestamp is just uploaded (even without Z)', () => {
      // Reference now is 5 seconds later in UTC
      const now = new Date('2026-11-29T18:03:43Z');
      expect(formatRelativeTime(rawUtcString, now)).toBe('Vừa xong');
    });

    it('returns "Vừa xong" when clock skew makes now slightly earlier than server time', () => {
      const now = new Date('2026-11-29T18:03:35Z');
      expect(formatRelativeTime(rawUtcString, now)).toBe('Vừa xong');
    });

    it('returns minutes ago accurately', () => {
      const now = new Date('2026-11-29T18:18:38Z'); // 15 mins later
      expect(formatRelativeTime(rawUtcString, now)).toBe('15 phút trước');
    });

    it('returns hours ago accurately without false 7-hour timezone offset', () => {
      const now = new Date('2026-11-29T20:03:38Z'); // 2 hours later
      expect(formatRelativeTime(rawUtcString, now)).toBe('2 giờ trước');
    });

    it('returns "Hôm qua" for 1 day difference', () => {
      const now = new Date('2026-11-30T19:03:38Z'); // 25 hours later
      expect(formatRelativeTime(rawUtcString, now)).toBe('Hôm qua');
    });

    it('returns days ago for multiple days difference', () => {
      const now = new Date('2026-12-02T19:03:38Z'); // 3 days later
      expect(formatRelativeTime(rawUtcString, now)).toBe('3 ngày trước');
    });

    it('falls back to input string if parsing fails', () => {
      expect(formatRelativeTime('not-a-valid-date')).toBe('not-a-valid-date');
    });
  });
});
