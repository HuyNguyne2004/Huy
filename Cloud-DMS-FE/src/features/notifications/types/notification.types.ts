export type NotificationType =
  | 'General'
  | 'QuotaRequest'
  | 'QuotaRequestUpdated'
  | 'QuotaLocked'
  | 'QuotaUnlocked'
  | 'StorageProviderAlert'
  | 'FileExpiring'
  | 'FileExpiredBinned'
  | 'HandoverReceived'
  | 'QuotaIncreased'
  | 'QuotaDecreased';

export interface NotificationDto {
  id: string;
  title: string;
  content: string;
  type: NotificationType;
  isRead: boolean;
  createdAt: string;
  readAt?: string | null;
  relatedFileId?: string | null;
  relatedQuotaRequestId?: string | null;
}

export interface NotificationPage {
  items: NotificationDto[];
  totalCount: number;
  pageNumber: number;
  pageSize: number;
  hasNextPage: boolean;
}
