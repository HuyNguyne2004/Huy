import { describe, expect, it } from 'vitest';
import {
  buildS3ConfigJson,
  deriveForcePathStyle,
  estimateMonthlyCostUsd,
  isPathStyleMismatchError,
  validateS3Form,
  type S3FormInput,
} from './s3Config';

const baseInput: S3FormInput = {
  endpoint: 'https://s3.ap-southeast-2.amazonaws.com',
  bucket: 'clouddms-test',
  region: 'ap-southeast-2',
  accessKey: 'AKIAEXAMPLE',
  secretKey: 'secret-example',
  capacityGb: '50',
};

describe('deriveForcePathStyle', () => {
  it('returns false for AWS virtual-hosted endpoints', () => {
    expect(deriveForcePathStyle('https://s3.ap-southeast-2.amazonaws.com')).toBe(false);
    expect(deriveForcePathStyle('https://S3.AP-SOUTHEAST-2.AMAZONAWS.COM')).toBe(false);
  });

  it('returns true for MinIO / self-hosted endpoints', () => {
    expect(deriveForcePathStyle('http://localhost:9000')).toBe(true);
    expect(deriveForcePathStyle('https://minio.noi-bo.vn')).toBe(true);
  });

  it('returns true when the endpoint is not a valid URL', () => {
    expect(deriveForcePathStyle('s3.ap-southeast-2.amazonaws.com')).toBe(true);
  });
});

describe('validateS3Form', () => {
  it('returns null for a valid input', () => {
    expect(validateS3Form(baseInput)).toBeNull();
  });

  it('rejects an endpoint without scheme', () => {
    expect(validateS3Form({ ...baseInput, endpoint: 's3.ap-southeast-2.amazonaws.com' })).toMatch(/Endpoint/);
  });

  it('rejects an endpoint with a non-http scheme', () => {
    expect(validateS3Form({ ...baseInput, endpoint: 'ftp://s3.amazonaws.com' })).toMatch(/Endpoint/);
  });

  it('rejects a dotted bucket when virtual-hosted', () => {
    expect(validateS3Form({ ...baseInput, bucket: 'kho.cua.toi' })).toMatch(/dấu chấm/);
  });

  it('accepts a dotted bucket when path-style (MinIO)', () => {
    expect(validateS3Form({ ...baseInput, endpoint: 'http://localhost:9000', bucket: 'kho.cua.toi' })).toBeNull();
  });

  it('rejects a bucket shorter than 3 or longer than 63 characters', () => {
    expect(validateS3Form({ ...baseInput, bucket: 'ab' })).toMatch(/bucket/);
    expect(validateS3Form({ ...baseInput, bucket: 'A'.repeat(64) })).toMatch(/bucket/);
  });

  it('rejects a bucket with uppercase letters', () => {
    expect(validateS3Form({ ...baseInput, bucket: 'Kho-Test' })).toMatch(/chữ hoa/);
  });

  it('rejects an invalid capacity', () => {
    expect(validateS3Form({ ...baseInput, capacityGb: '' })).toMatch(/Dung lượng/);
    expect(validateS3Form({ ...baseInput, capacityGb: '0' })).toMatch(/Dung lượng/);
    expect(validateS3Form({ ...baseInput, capacityGb: 'abc' })).toMatch(/Dung lượng/);
  });

  it('rejects a capacity above the maximum', () => {
    expect(validateS3Form({ ...baseInput, capacityGb: '2000000' })).toMatch(/1.000.000/);
  });

  it('rejects a missing access key or secret key', () => {
    expect(validateS3Form({ ...baseInput, accessKey: '  ' })).toMatch(/Access Key/);
    expect(validateS3Form({ ...baseInput, secretKey: '' })).toMatch(/Secret Key/);
  });
});

describe('buildS3ConfigJson', () => {
  it('builds the expected config with capacity in bytes', () => {
    expect(JSON.parse(buildS3ConfigJson(baseInput))).toEqual({
      endpoint: 'https://s3.ap-southeast-2.amazonaws.com',
      bucket: 'clouddms-test',
      region: 'ap-southeast-2',
      accessKey: 'AKIAEXAMPLE',
      secretKey: 'secret-example',
      capacityBytes: 53687091200,
      forcePathStyle: false,
    });
  });

  it('trims every string field', () => {
    const parsed = JSON.parse(
      buildS3ConfigJson({
        ...baseInput,
        endpoint: '  https://s3.ap-southeast-2.amazonaws.com  ',
        bucket: ' clouddms-test ',
        region: ' ap-southeast-2 ',
        accessKey: '  AKIAEXAMPLE  ',
        secretKey: '  secret-example  ',
        capacityGb: ' 50 ',
      }),
    );
    expect(parsed.endpoint).toBe('https://s3.ap-southeast-2.amazonaws.com');
    expect(parsed.bucket).toBe('clouddms-test');
    expect(parsed.region).toBe('ap-southeast-2');
    expect(parsed.accessKey).toBe('AKIAEXAMPLE');
    expect(parsed.secretKey).toBe('secret-example');
    expect(parsed.capacityBytes).toBe(53687091200);
  });

  it('lets an explicit forcePathStyle win over the derived value', () => {
    expect(JSON.parse(buildS3ConfigJson({ ...baseInput, forcePathStyle: true })).forcePathStyle).toBe(true);
  });
});

describe('isPathStyleMismatchError', () => {
  it('detects a PermanentRedirect / endpoint mismatch message', () => {
    expect(
      isPathStyleMismatchError(
        'Lỗi kiểm tra kết nối: The bucket you are attempting to access must be addressed using the specified endpoint. (PermanentRedirect)',
      ),
    ).toBe(true);
  });

  it('returns false for unrelated errors', () => {
    expect(isPathStyleMismatchError('Lỗi kiểm tra kết nối: SignatureDoesNotMatch')).toBe(false);
    expect(isPathStyleMismatchError('')).toBe(false);
  });
});

describe('estimateMonthlyCostUsd', () => {
  it('estimates the monthly storage cost', () => {
    expect(estimateMonthlyCostUsd('50')).toBe(1.25);
  });

  it('returns null for invalid capacity', () => {
    expect(estimateMonthlyCostUsd('0')).toBeNull();
    expect(estimateMonthlyCostUsd('abc')).toBeNull();
    expect(estimateMonthlyCostUsd('')).toBeNull();
  });
});
