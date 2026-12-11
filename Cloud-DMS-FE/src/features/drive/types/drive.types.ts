import { DocumentMetadataDto } from '@/features/document-submission';

export interface DriveCurrentUser {
  id: string;
  fullName: string;
  email: string;
}

export type FileType = 'pdf' | 'docx' | 'sheet' | 'slide' | 'image' | 'archive' | 'folder' | 'code' | 'other';

export interface DriveItem {
  archiveKind?: 'file' | 'folder' | 'batch' | null;
  originalSizeBytes?: number | null;
  id: string;
  name: string;
  type: 'folder' | 'file';
  fileType?: FileType;
  extension?: string;
  size: number; // in bytes
  sizeFormatted: string;
  updatedAt: string;
  createdAt: string;
  deletedAt?: string;
  deletedBy?: string;
  storageProvider?: string;
  owner: {
    name: string;
    email: string;
    avatar?: string;
  };
  parentId: string | null; // null for root "My Drive"
  starred: boolean;
  trashed: boolean;
  sharedWith: string[];
  tags: string[];
  department?: string;
  contentSnippet?: string;
  authorName?: string;
  isPendingHandover?: boolean;
  metadata?: DocumentMetadataDto | null;
  expiresAt?: string | null;
  scanStatus?: 'Pending' | 'Clean' | 'Infected' | 'Failed' | 'TooLargeToScan' | null;
}

export type DriveViewMode = 'grid' | 'list';
export type DriveSortField = 'name' | 'updatedAt' | 'size';
export type DriveSortOrder = 'asc' | 'desc';
export type DriveFilter = 'all' | 'mine' | 'shared' | 'recent' | 'starred' | 'trash';

export interface TrashFileListResponse {
  items: DriveItem[];
  totalCount: number;
  pageNumber: number;
  pageSize: number;
  totalSizeBytes: number;
  hasMore?: boolean;
}

export interface SharedFileItem {
  archiveKind?: 'file' | 'folder' | 'batch' | null;
  originalSizeBytes?: number | null;
  id: string;
  name: string;
  type: 'file';
  fileType: FileType;
  extension: string;
  size: number;
  sizeFormatted: string;
  ownerId: string;
  owner: {
    name: string;
    email: string;
  };
  sharedAt: string;
  sharedAtFormatted: string;
  expiresAt?: string;
  expiresAtFormatted?: string;
  permissionLevel: 'Viewer' | 'Editor' | 'Owner' | string;
  canRead: boolean;
  canWrite: boolean;
  canDelete: boolean;
  storageProvider?: string;
  storageProviderType?: string;
  department?: string;
  createdAt: string;
  scanStatus?: string;
  metadata?: DocumentMetadataDto | null;
}

export interface SharedFileListResponse {
  items: SharedFileItem[];
  totalCount: number;
  pageNumber: number;
  pageSize: number;
  hasMore?: boolean;
}

export interface SharedByMeRecipient {
  principalKind?: 'User' | 'Team';
  recipientId: string;
  name: string;
  email: string;
  role: 'Viewer' | 'Editor' | string;
  expiresAt?: string | null;
  sharedAt: string;
}

export interface SharedByMeFileItem {
  archiveKind?: 'file' | 'folder' | 'batch' | null;
  originalSizeBytes?: number | null;
  id: string;
  name: string;
  type: 'file' | 'folder';
  fileType: FileType;
  extension: string;
  size: number;
  sizeFormatted: string;
  updatedAt: string;
  createdAt: string;
  scanStatus?: string;
  storageProvider?: string;
  storageProviderType?: string;
  department?: string;
  title?: string | null;
  author?: string | null;
  totalRecipients: number;
  latestSharedAt: string;
  latestSharedAtFormatted: string;
  recipients: SharedByMeRecipient[];
  metadata?: DocumentMetadataDto | null;
}

export interface SharedByMeFileListResponse {
  items: SharedByMeFileItem[];
  totalCount: number;
  pageNumber: number;
  pageSize: number;
  hasMore?: boolean;
}
