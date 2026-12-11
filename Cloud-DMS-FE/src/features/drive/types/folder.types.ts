export interface DriveFileDto {
  id: string;
  name: string;
  sizeBytes: number;
  contentType?: string;
  folderId?: string | null;
  createdAt: string;
  updatedAt?: string;
  authorName?: string;
}

export interface FolderDto {
  id: string;
  name: string;
  parentFolderId: string | null;
  driveKind: 'Personal' | 'DepartmentShared';
  driveOwnerId: string;
  createdAt: string;
  isPendingHandover?: boolean;
  // EARS-28: người đang xem là người tiếp nhận bàn giao của thư mục này (chỉ xem).
  isHandoverRecipient?: boolean;
  // EARS-28: tên người tiếp nhận — chỉ điền cho người xem là cấp quản lý.
  handoverRecipientName?: string | null;
}

export interface BreadcrumbItem {
  id: string;
  name: string;
}

export interface FolderChildrenResponse {
  folders: FolderDto[];
  breadcrumb: BreadcrumbItem[];
  files?: DriveFileDto[];
  isReadOnly?: boolean;
}

export interface TrashFolderItem {
  id: string;
  name: string;
  type: 'folder';
  deletedAt: string;
  daysLeft: number;
  trashedWithFolderId: string | null;
}

export interface CreateFolderPayload {
  name: string;
  driveKind: 'Personal' | 'DepartmentShared';
  driveOwnerId: string;
  parentFolderId: string | null;
}

export interface RenameFolderPayload {
  name: string;
}

export interface MoveFolderPayload {
  targetParentFolderId: string | null;
}
