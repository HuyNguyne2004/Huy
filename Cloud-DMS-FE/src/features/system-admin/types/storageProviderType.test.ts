import { describe, it, expect } from 'vitest';
import { storageProviderTypeName } from './storageProviderType';

describe('storageProviderTypeName', () => {
  it('maps known provider type numbers to labels', () => {
    expect(storageProviderTypeName(0)).toBe('Local Storage');
    expect(storageProviderTypeName(1)).toBe('Google Drive');
    expect(storageProviderTypeName(2)).toBe('OneDrive');
    expect(storageProviderTypeName(3)).toBe('Amazon S3');
  });

  it('falls back to unknown for unrecognized type numbers', () => {
    expect(storageProviderTypeName(99)).toBe('Không xác định');
  });
});
