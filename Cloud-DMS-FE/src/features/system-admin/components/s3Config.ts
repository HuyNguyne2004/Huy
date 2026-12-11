export interface S3FormInput {
  endpoint: string;
  bucket: string;
  region: string;
  accessKey: string;
  secretKey: string;
  capacityGb: string;
  forcePathStyle?: boolean;
}

export const S3_STORAGE_USD_PER_GB_MONTH = 0.025;
export const S3_MAX_CAPACITY_GB = 1_000_000;

const GB = 1024 ** 3;
const ENDPOINT_MESSAGE = 'Endpoint phải bắt đầu bằng https:// (hoặc http:// khi chạy MinIO trên máy).';

function parseEndpoint(endpoint: string): URL | null {
  try {
    const url = new URL(endpoint);
    return url.protocol === 'http:' || url.protocol === 'https:' ? url : null;
  } catch {
    return null;
  }
}

function parseCapacityGb(capacityGb: string): number | null {
  const trimmed = capacityGb.trim();
  if (!/^\d+$/.test(trimmed)) return null;
  const value = Number(trimmed);
  return value > 0 ? value : null;
}

export function deriveForcePathStyle(endpoint: string): boolean {
  const url = parseEndpoint(endpoint.trim());
  if (!url) return true;
  return !url.hostname.endsWith('amazonaws.com');
}

export function validateS3Form(input: S3FormInput): string | null {
  const endpoint = input.endpoint.trim();
  const url = parseEndpoint(endpoint);
  if (!url) return ENDPOINT_MESSAGE;

  const bucket = input.bucket.trim();
  const forcePathStyle = input.forcePathStyle ?? deriveForcePathStyle(endpoint);
  if (bucket.length < 3 || bucket.length > 63) {
    return 'Tên bucket phải dài từ 3 đến 63 ký tự.';
  }
  if (/[A-Z]/.test(bucket)) {
    return 'Tên bucket không được có chữ hoa. Hãy đổi sang chữ thường.';
  }
  if (!/^[a-z0-9][a-z0-9.-]*[a-z0-9]$/.test(bucket)) {
    return 'Tên bucket chỉ gồm chữ thường, số, dấu gạch ngang (-) và dấu chấm (.), và phải bắt đầu, kết thúc bằng chữ hoặc số.';
  }
  if (!forcePathStyle && bucket.includes('.')) {
    return 'Tên bucket có dấu chấm không dùng được với endpoint AWS (virtual-hosted). Hãy bỏ dấu chấm khỏi tên bucket.';
  }

  if (parseCapacityGb(input.capacityGb) === null) {
    return 'Dung lượng phải là số nguyên GB lớn hơn 0 (ví dụ: 50).';
  }
  if (Number(input.capacityGb.trim()) > S3_MAX_CAPACITY_GB) {
    return 'Dung lượng tối đa là 1.000.000 GB.';
  }

  if (!input.region.trim()) return 'Region không được để trống.';
  if (!input.accessKey.trim()) return 'Access Key không được để trống.';
  if (!input.secretKey.trim()) return 'Secret Key không được để trống.';
  return null;
}

export function buildS3ConfigJson(input: S3FormInput): string {
  const endpoint = input.endpoint.trim();
  return JSON.stringify({
    endpoint,
    bucket: input.bucket.trim(),
    region: input.region.trim(),
    accessKey: input.accessKey.trim(),
    secretKey: input.secretKey.trim(),
    capacityBytes: Number(input.capacityGb.trim()) * GB,
    forcePathStyle: input.forcePathStyle ?? deriveForcePathStyle(endpoint),
  });
}

export function isPathStyleMismatchError(message: string): boolean {
  const lower = message.toLowerCase();
  return lower.includes('permanentredirect') || lower.includes('must be addressed using the specified endpoint');
}

export function estimateMonthlyCostUsd(capacityGb: string): number | null {
  const gb = parseCapacityGb(capacityGb);
  return gb === null ? null : gb * S3_STORAGE_USD_PER_GB_MONTH;
}
