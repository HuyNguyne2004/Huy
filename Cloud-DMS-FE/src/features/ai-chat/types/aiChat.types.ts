export interface AiNotebookDto {
  id: string;
  name: string;
  createdAt: string;
  updatedAt?: string | null;
  sourceCount: number;
}

export interface AiNotebookSourceInput {
  fileId: string;
  archiveMemberId?: string | null;
}

export interface AiNotebookSourceDto {
  id: string;
  fileId: string;
  archiveMemberId?: string | null;
  displayName: string;
  fileName: string;
  memberPath?: string | null;
  archiveKind?: string | null;
  scanStatus: string;
  isIndexReady: boolean;
  indexStatusCode?: string | null;
  addedAt: string;
  // trạng thái lập chỉ mục AI (T005+): NotClean|TooLarge|Ready|Partial|NoText|Indexing|Queued|Failed
  indexStatus?: 'NotClean' | 'TooLarge' | 'Ready' | 'Partial' | 'NoText' | 'Indexing' | 'Queued' | 'Failed' | string;
}

export interface AiThreadDto {
  id: string;
  notebookId: string;
  title: string;
  createdAt: string;
  updatedAt?: string | null;
}

export interface AiCitationDto {
  fileId: string;
  fileName: string;
  location: string;
  chunkOrdinal: number;
  excerpt: string;
}

export interface AiMessageDto {
  id: string;
  threadId: string;
  role: 'user' | 'assistant' | string;
  content: string;
  citations: AiCitationDto[];
  isAborted: boolean;
  createdAt: string;
}

export interface AiSkippedSourceDto {
  fileId: string;
  archiveMemberId?: string | null;
  reasonCode: string;
}

export interface AiStreamClientEvent {
  type: 'meta' | 'token' | 'done' | 'error';
  threadId?: string;
  messageId?: string;
  text?: string;
  citations?: AiCitationDto[];
  skippedSources?: AiSkippedSourceDto[];
  code?: string;
  message?: string;
}
