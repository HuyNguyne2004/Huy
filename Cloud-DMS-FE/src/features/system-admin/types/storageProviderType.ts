/** Nhan hien thi cho ma kieu storage provider tra ve tu DMS API. */
export function storageProviderTypeName(type: number): string {
  switch (type) {
    case 0:
      return 'Local Storage';
    case 1:
      return 'Google Drive';
    case 2:
      return 'OneDrive';
    case 3:
      return 'Amazon S3';
    default:
      return 'Không xác định';
  }
}
