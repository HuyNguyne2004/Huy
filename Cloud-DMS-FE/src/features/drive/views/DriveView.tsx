import { pickDirectory } from '../api/pickDirectory';
import React, { useState, useRef, useEffect } from 'react';
import {
  Upload,
  Grid,
  List,
  Folder,
  FileText,
  FileSpreadsheet,
  FileCode,
  FileArchive,
  Image as ImageIcon,
  Presentation,
  Star,
  Download,
  Share2,
  Trash2,
  Eye,
  ChevronRight,
  ArrowUpDown,
  HardDrive,
  MoreHorizontal,
  Pencil,
  FolderOutput,
  AlertTriangle,
  CheckCircle,
  ShieldAlert,
  Tag,
  Search,
  X,
} from 'lucide-react';
import { DriveCurrentUser, DriveFilter, DriveItem, FileType } from '../types';
import { FolderDto, BreadcrumbItem } from '../types/folder.types';
import { FolderBreadcrumb } from '../components/FolderBreadcrumb';
import { ConfirmDialog } from '@/components/feedback/ConfirmDialog';
import { UnscannedDownloadDialog } from '@/components/feedback/UnscannedDownloadDialog';
import { DocumentModalsContainer, useDocumentModals, DocumentContextMenu } from '@/features/document-submission';
import { DocumentDetailsDto } from '@/features/document-submission';
import { RetentionBadge } from '@/components/upload/RetentionSelector';
import { DriveNewMenu } from '@/features/file-upload';

interface DriveViewProps {
  /** Archive members have browse/download capabilities only, never ordinary resource IDs. */
  virtualContents?: boolean;
  virtualUploadActions?: React.ReactNode;
  navigationHeader?: React.ReactNode;
  rootLabel?: string;
  items: DriveItem[];
  currentUser: DriveCurrentUser;
  currentFolderId: string | null;
  setCurrentFolderId: (id: string | null) => void;
  searchQuery: string;
  onSearchChange?: (query: string) => void;
  /**
   * Danh sách hiện tại đã do server tìm kiếm và lọc sẵn (tìm kiếm lai: từ khoá + vector).
   * Khi đó KHÔNG được lọc lại ở client theo tên: kết quả tìm theo nội dung thường có tên
   * tệp chẳng liên quan gì tới từ khoá, nên lọc lại sẽ ném đi đúng thứ vừa tìm được.
   */
  serverSearched?: boolean;
  activeFilter: DriveFilter;
  setActiveFilter: (filter: DriveFilter) => void;
  onUploadFile?: (files: FileList, directories?: string[]) => void;
  onUploadDirectFile?: (files: FileList) => void;
  onOpenNewFolderModal: () => void;
  onOpenItem: (file: DriveItem) => void;
  onToggleStar: (id: string) => void;
  onDeleteFile: (id: string) => void;
  onShareItem: (item: DriveItem) => void;
  onDownloadItem: (item: DriveItem, confirmUnscanned?: () => Promise<boolean>) => void;
  // Folder navigation props
  folders?: FolderDto[];
  breadcrumb?: BreadcrumbItem[];
  onNavigateFolder?: (id: string | null) => void;
  onRenameFolder?: (folderId: string, newName: string) => Promise<void>;
  onMoveFolder?: (folder: FolderDto) => void;
  onTrashFolder?: (folderId: string) => void;
  onShareFolder?: (folder: FolderDto) => void;
  // Drive identity (optional, used by consumers to tag the drive context)
  driveKind?: 'Personal' | 'DepartmentShared';
  driveOwnerId?: string;
  // Handover & read-only props (F2)
  isReadOnly?: boolean;
  readOnlyBannerText?: string;
  onConfirmHandover?: (folderId: string) => Promise<void>;
  // File rename (F2b)
  onRenameFile?: (fileId: string, newName: string) => Promise<void>;
  onRefreshItems?: () => void;
  // F7: learned reactively from the first 403 the org-level download policy
  // returns (not fetched proactively) — disables the download buttons with
  // a tooltip explaining why.
  downloadsDisabled?: boolean;
  downloadsDisabledReason?: string;
}

type SortField = 'name' | 'updatedAt' | 'size';

export const DriveView: React.FC<DriveViewProps> = ({
  virtualContents = false,
  virtualUploadActions,
  navigationHeader,
  rootLabel,
  items,
  currentUser,
  currentFolderId,
  setCurrentFolderId,
  searchQuery,
  onSearchChange,
  serverSearched = false,
  activeFilter,
  setActiveFilter,
  onUploadFile,
  onUploadDirectFile,
  onOpenNewFolderModal,
  onOpenItem,
  onToggleStar,
  onDeleteFile,
  onShareItem,
  onDownloadItem,
  downloadsDisabled = false,
  downloadsDisabledReason = 'Tổ chức của bạn đã tắt tính năng tải về tệp chưa quét virus.',
  folders: apiFolders = [],
  breadcrumb = [],
  onNavigateFolder,
  onRenameFolder,
  onMoveFolder,
  onTrashFolder,
  onShareFolder,
  driveKind,
  driveOwnerId,
  isReadOnly: suppliedReadOnly = false,
  readOnlyBannerText,
  onConfirmHandover,
  onRenameFile,
  onRefreshItems,
}) => {
  const isReadOnly = virtualContents || suppliedReadOnly;
  // F7 fix round 1: real UnscannedDownloadDialog owned here (instead of a
  // native window.confirm) and exposed to the download handler as a
  // `confirmUnscanned` closure matching the shape driveApi.downloadFile /
  // downloadViaLink already expect: () => Promise<boolean>.
  const [unscannedDialogOpen, setUnscannedDialogOpen] = useState(false);
  const unscannedResolveRef = useRef<((confirmed: boolean) => void) | null>(null);
  const confirmUnscanned = (): Promise<boolean> =>
    new Promise((resolve) => {
      unscannedResolveRef.current = resolve;
      setUnscannedDialogOpen(true);
    });
  const resolveUnscannedDialog = (confirmed: boolean) => {
    setUnscannedDialogOpen(false);
    unscannedResolveRef.current?.(confirmed);
    unscannedResolveRef.current = null;
  };
  const [folderError, setFolderError] = useState('');
  const [viewMode, setViewMode] = useState<'grid' | 'list'>('grid');
  const [sortField, setSortField] = useState<SortField>(virtualContents ? 'name' : 'updatedAt');
  const [sortAsc, setSortAsc] = useState<boolean>(virtualContents);
  const [isDraggingOver, setIsDraggingOver] = useState(false);

  // Quản lý tập trung toàn bộ Modals phân hệ Document Submission
  const docModals = useDocumentModals({
    onRefresh: onRefreshItems,
  });

  // Folder rename state
  const [renamingFolderId, setRenamingFolderId] = useState<string | null>(null);
  const [renameValue, setRenameValue] = useState('');
  const [folderMenuOpenId, setFolderMenuOpenId] = useState<string | null>(null);

  // File rename state (F2b)
  const [renamingFileId, setRenamingFileId] = useState<string | null>(null);
  const [renameFileValue, setRenameFileValue] = useState('');
  const [renameFileError, setRenameFileError] = useState('');
  const [fileMenuOpenId, setFileMenuOpenId] = useState<string | null>(null);

  // Handover confirm state (F2)
  const [handoverConfirmFolderId, setHandoverConfirmFolderId] = useState<string | null>(null);
  const [isHandoverLoading, setIsHandoverLoading] = useState(false);

  const fileInputRef = useRef<HTMLInputElement>(null);
  const folderInputRef = useRef<HTMLInputElement>(null);

  // Search state fallback
  const [internalSearchQuery, setInternalSearchQuery] = useState(searchQuery);

  useEffect(() => {
    setInternalSearchQuery(searchQuery);
  }, [searchQuery]);

  const effectiveSearchQuery = onSearchChange ? searchQuery : internalSearchQuery;
  const handleSearchChange = (val: string) => {
    if (onSearchChange) {
      onSearchChange(val);
    } else {
      setInternalSearchQuery(val);
    }
  };

  const matchingFolders = effectiveSearchQuery.trim()
    ? apiFolders.filter((f) => f.name.toLowerCase().includes(effectiveSearchQuery.toLowerCase()))
    : apiFolders;
  const visibleFolders = virtualContents
    ? [...matchingFolders].sort((a, b) => (sortAsc ? 1 : -1) * a.name.localeCompare(b.name))
    : matchingFolders;

  // Find current folder hierarchy
  const currentFolder = items.find((i) => i.id === currentFolderId && i.type === 'folder');

  // Determine current active source items
  const sourceItems = items;

  // Filter items based on active tab, search, and folder
  const filteredItems = sourceItems.filter((item) => {
    // Search query — bỏ qua khi server đã tìm sẵn, nếu không sẽ lọc mất kết quả tìm theo
    // nội dung (tên tệp không chứa từ khoá nhưng nội dung bên trong thì có).
    if (effectiveSearchQuery.trim() && !serverSearched) {
      const q = effectiveSearchQuery.toLowerCase();
      const matchName = item.name.toLowerCase().includes(q);
      const matchTags = item.tags ? item.tags.some((t) => t.toLowerCase().includes(q)) : false;
      const matchDept = item.department ? item.department.toLowerCase().includes(q) : false;
      const matchTitle = item.metadata?.title ? item.metadata.title.toLowerCase().includes(q) : false;
      const matchOtherTitle = item.metadata?.otherTitle ? item.metadata.otherTitle.toLowerCase().includes(q) : false;
      const matchAuthor = item.metadata?.author ? item.metadata.author.toLowerCase().includes(q) : false;
      const matchKeywords = item.metadata?.keywords ? item.metadata.keywords.toLowerCase().includes(q) : false;
      const matchAbstract = item.metadata?.abstract ? item.metadata.abstract.toLowerCase().includes(q) : false;
      const matchDescription = item.metadata?.description ? item.metadata.description.toLowerCase().includes(q) : false;
      return (
        matchName || matchTags || matchDept || matchTitle || matchOtherTitle || matchAuthor || matchKeywords || matchAbstract || matchDescription
      );
    }

    // In trash view, all items are already filtered by server
    if (activeFilter === 'trash') {
      return true;
    }

    // Starred filter
    if (activeFilter === 'starred') {
      return item.starred;
    }

    // Shared filter
    if (activeFilter === 'shared') {
      return item.sharedWith?.length > 0 || Boolean(item.owner.email && currentUser.email && item.owner.email !== currentUser.email);
    }

    // Mine filter
    if (activeFilter === 'mine') {
      return (
        (!item.sharedWith || item.sharedWith.length === 0) &&
        (!item.owner.email ||
          !currentUser.email ||
          item.owner.email === currentUser.email ||
          (item.owner as any).id === currentUser.id ||
          item.owner.name === currentUser.fullName ||
          item.owner.name === 'Tôi')
      );
    }

    // Recent filter
    if (activeFilter === 'recent') {
      return true;
    }

    // Folder navigation (for 'all')
    if (currentFolderId === null) {
      return item.parentId === null || !item.parentId;
    }
    return item.parentId === currentFolderId;
  });

  // Sort items
  const sortedItems = [...filteredItems].sort((a, b) => {
    if (!effectiveSearchQuery && a.type !== b.type) {
      return a.type === 'folder' ? -1 : 1;
    }

    let comparison = 0;
    if (sortField === 'name') {
      comparison = a.name.localeCompare(b.name);
    } else if (sortField === 'size') {
      comparison = a.size - b.size;
    } else {
      comparison = a.updatedAt.localeCompare(b.updatedAt);
    }

    return sortAsc ? comparison : -comparison;
  });

  const folders = sortedItems.filter((i) => i.type === 'folder');
  const files = sortedItems.filter((i) => i.type === 'file');

  const handleDragOver = (e: React.DragEvent) => {
    if (isReadOnly && !(virtualContents && onUploadFile)) return;
    e.preventDefault();
    setIsDraggingOver(true);
  };

  const handleDragLeave = (e: React.DragEvent) => {
    e.preventDefault();
    setIsDraggingOver(false);
  };

  const handleDrop = (e: React.DragEvent) => {
    if (isReadOnly && !(virtualContents && onUploadFile)) return;
    e.preventDefault();
    setIsDraggingOver(false);
    if (e.dataTransfer.files && e.dataTransfer.files.length > 0 && onUploadFile) {
      onUploadFile(e.dataTransfer.files);
    }
  };

  const handleFileInputChange = (e: React.ChangeEvent<HTMLInputElement>) => {
    if (e.target.files && e.target.files.length > 0 && onUploadFile) {
      onUploadFile(e.target.files);
      e.target.value = '';
    }
  };

  const getGoogleDriveIcon = (fileType?: FileType, ext?: string) => {
    switch (fileType) {
      case 'folder':
        return <Folder className="w-5 h-5 text-amber-500 shrink-0" />;
      case 'pdf':
        return (
          <div className="w-5 h-5 rounded flex items-center justify-center text-red-500 shrink-0">
            <FileText className="w-5 h-5 fill-red-50 text-red-600 stroke-[2.2]" />
          </div>
        );
      case 'sheet':
        return (
          <div className="w-5 h-5 rounded flex items-center justify-center text-emerald-600 shrink-0">
            <FileSpreadsheet className="w-5 h-5 fill-emerald-50 text-emerald-600 stroke-[2.2]" />
          </div>
        );
      case 'code':
      case 'docx':
        return (
          <div className="w-5 h-5 rounded flex items-center justify-center text-blue-600 shrink-0">
            <FileText className="w-5 h-5 fill-blue-50 text-blue-600 stroke-[2.2]" />
          </div>
        );
      case 'slide':
        return (
          <div className="w-5 h-5 rounded flex items-center justify-center text-amber-500 shrink-0">
            <Presentation className="w-5 h-5 fill-amber-50 text-amber-500 stroke-[2.2]" />
          </div>
        );
      case 'image':
        return (
          <div className="w-5 h-5 rounded flex items-center justify-center text-purple-600 shrink-0">
            <ImageIcon className="w-5 h-5 fill-purple-50 text-purple-600 stroke-[2.2]" />
          </div>
        );
      default:
        return (
          <div className="w-5 h-5 rounded flex items-center justify-center text-slate-500 shrink-0">
            <FileText className="w-5 h-5 fill-slate-50 text-slate-500 stroke-[2.2]" />
          </div>
        );
    }
  };

  const getFileIcon = (fileType?: FileType) => getGoogleDriveIcon(fileType);

  return (
    <div onDragOver={handleDragOver} onDragLeave={handleDragLeave} onDrop={handleDrop} className="space-y-6 relative min-h-[calc(100vh-14rem)]">
      <input type="file" ref={fileInputRef} onChange={handleFileInputChange} multiple className="hidden" />

      <input
        type="file"
        ref={folderInputRef}
        multiple
        className="hidden"
        {...({ webkitdirectory: '', directory: '' } as any)}
        onChange={(event) => {
          if (event.target.files?.length) onUploadFile?.(event.target.files);
          event.target.value = '';
        }}
      />

      {folderError && (
        <p role="alert" className="text-red-600 text-sm">
          {folderError}
        </p>
      )}
      {/* Drag & Drop Visual Overlay */}
      {isDraggingOver && (
        <div className="absolute inset-0 z-40 bg-blue-50/95 border-2 border-dashed border-blue-500 rounded-2xl flex flex-col items-center justify-center pointer-events-none backdrop-blur-xs">
          <Upload className="w-12 h-12 text-blue-600 animate-bounce mb-3" />
          <p className="text-lg font-bold text-blue-900">Thả tệp vào đây để tải lên CloudDMS</p>
          <p className="text-sm text-blue-600 mt-1">Hỗ trợ PDF, Word, Excel, Slide, Ảnh, Zip và mã nguồn</p>
        </div>
      )}

      {/* Read-only banner (F2) */}
      {isReadOnly && !virtualContents && (
        <div className="flex items-center gap-2.5 px-4 py-3 bg-amber-50 border border-amber-200 rounded-xl text-xs font-medium text-amber-800">
          <AlertTriangle className="w-4 h-4 text-amber-500 shrink-0" />
          <span>{readOnlyBannerText ?? 'Thư mục bàn giao chưa được xác nhận. Bạn chỉ có thể xem và tải tệp.'}</span>
        </div>
      )}

      {/* Handover confirm dialog (F2) */}
      <ConfirmDialog
        isOpen={handoverConfirmFolderId !== null}
        onClose={() => setHandoverConfirmFolderId(null)}
        onConfirm={async () => {
          if (!handoverConfirmFolderId || !onConfirmHandover) return;
          setIsHandoverLoading(true);
          try {
            await onConfirmHandover(handoverConfirmFolderId);
          } finally {
            setIsHandoverLoading(false);
            setHandoverConfirmFolderId(null);
          }
        }}
        title="Xác nhận tiếp nhận bàn giao"
        message="Toàn bộ thư mục và tệp trong thư mục bàn giao sẽ được chuyển ra 'Tài liệu của tôi'. Thao tác này không thể hoàn tác."
        confirmText="Xác nhận tiếp nhận"
        variant="warning"
        isLoading={isHandoverLoading}
      />

      {/* F7 fix round 1: real unscanned-download confirmation dialog */}
      <UnscannedDownloadDialog
        isOpen={unscannedDialogOpen}
        onClose={() => resolveUnscannedDialog(false)}
        onConfirm={() => resolveUnscannedDialog(true)}
      />

      {/* Top Action Header */}
      <div className="flex flex-col md:flex-row md:items-center justify-between gap-4">
        {/* Breadcrumb Path */}
        <div className="flex items-center gap-2 text-sm">
          {navigationHeader ?? (onNavigateFolder ? (
            <FolderBreadcrumb rootLabel={rootLabel} breadcrumb={breadcrumb} onNavigate={onNavigateFolder} />
          ) : (
            <>
              <button
                onClick={() => setCurrentFolderId(null)}
                className={`font-semibold transition-colors cursor-pointer ${
                  currentFolderId === null ? 'text-slate-900 text-lg' : 'text-slate-500 hover:text-slate-900'
                }`}
              >
                Tài liệu của tôi
              </button>
              {currentFolder && (
                <>
                  <ChevronRight className="w-4 h-4 text-slate-400" />
                  <span className="font-semibold text-slate-900 text-lg">{currentFolder.name}</span>
                </>
              )}
            </>
          ))}

          {effectiveSearchQuery && (
            <span className="text-xs bg-blue-50 text-blue-700 px-2.5 py-1 rounded-full font-medium ml-2">Tìm kiếm: "{effectiveSearchQuery}"</span>
          )}
        </div>

        {/* Action Buttons & Search */}
        <div className="flex items-center gap-3 flex-wrap sm:flex-nowrap">
          {/* Ô tìm kiếm tệp tin trong Drive */}
          <div className="relative w-full sm:w-64 md:w-72">
            <Search className="w-4 h-4 text-slate-400 absolute left-3.5 top-1/2 -translate-y-1/2 pointer-events-none" />
            <input
              type="text"
              value={effectiveSearchQuery}
              onChange={(e) => handleSearchChange(e.target.value)}
              placeholder={virtualContents ? 'Tìm theo tên trong thư mục...' : 'Tìm theo tên, từ khóa, tóm tắt...'}
              className="w-full pl-9 pr-8 py-2 text-xs bg-slate-100 hover:bg-slate-200/70 focus:bg-white border border-transparent focus:border-blue-500 rounded-full text-slate-900 placeholder:text-slate-400 focus:outline-none transition-all"
            />
            {effectiveSearchQuery && (
              <button
                type="button"
                onClick={() => handleSearchChange('')}
                className="absolute right-2.5 top-1/2 -translate-y-1/2 text-slate-400 hover:text-slate-600 cursor-pointer p-0.5 rounded-full hover:bg-slate-200/50"
                title="Xóa tìm kiếm"
              >
                <X className="w-3.5 h-3.5" />
              </button>
            )}
          </div>

          {virtualContents && virtualUploadActions}
          {!isReadOnly && (
            <>
              {/* Nút Nộp tài liệu */}
              <button
                onClick={() => docModals.openSubmission()}
                className="inline-flex items-center gap-2 px-4 py-2 bg-emerald-600 hover:bg-emerald-700 text-white rounded-full text-sm font-semibold shadow-xs hover:shadow-sm transition-all active:scale-[0.98] cursor-pointer"
                title="Nộp tài liệu kèm thông tin mô tả chuẩn hóa (Tiêu đề, Tác giả, Ngày ban hành, Thời hạn lưu...)"
              >
                <FileText className="w-4 h-4 stroke-[2.2]" />
                <span>Nộp tài liệu</span>
              </button>

              <DriveNewMenu
                onCreateFolder={onOpenNewFolderModal}
                onOpenSubmission={() => docModals.openSubmission()}
                showUploadActions={Boolean(onUploadFile)}
                onSelectFiles={() => fileInputRef.current?.click()}
                onSelectFolder={() => {
                  if (!onUploadFile) return;
                  setFolderError('');
                  void pickDirectory(() => folderInputRef.current?.click(), onUploadFile, setFolderError);
                }}
              />
            </>
          )}

          {/* View Mode Toggle */}
          <div className="flex items-center bg-slate-100 p-0.5 rounded-lg border border-slate-200">
            <button
              onClick={() => setViewMode('grid')}
              className={`p-1.5 rounded-md transition-colors cursor-pointer ${
                viewMode === 'grid' ? 'bg-white text-slate-900 shadow-xs' : 'text-slate-500 hover:text-slate-800'
              }`}
              title="Xem dạng lưới"
            >
              <Grid className="w-4 h-4" />
            </button>
            <button
              onClick={() => setViewMode('list')}
              className={`p-1.5 rounded-md transition-colors cursor-pointer ${
                viewMode === 'list' ? 'bg-white text-slate-900 shadow-xs' : 'text-slate-500 hover:text-slate-800'
              }`}
              title="Xem dạng danh sách"
            >
              <List className="w-4 h-4" />
            </button>
          </div>
        </div>
      </div>

      {/* Filter Tabs Bar */}
      <div className="flex items-center justify-between border-b border-slate-200 pb-3 gap-2 overflow-x-auto">
        <div className="flex items-center gap-1.5 shrink-0">
          {!virtualContents && <button
            onClick={() => {
              setActiveFilter('all');
              setCurrentFolderId(null);
            }}
            className={`px-3.5 py-1.5 rounded-full text-xs font-medium transition-all cursor-pointer ${
              activeFilter === 'all'
                ? 'bg-blue-100 text-blue-800 font-semibold border border-blue-200 shadow-2xs'
                : 'bg-white hover:bg-slate-50 text-slate-600 border border-slate-200/80'
            }`}
          >
            Tất cả tài liệu
          </button>}
        </div>

        {/* Sort Trigger */}
        <div className="flex items-center gap-2 text-xs text-slate-500 shrink-0">
          <span>Sắp xếp:</span>
          <select
            aria-label="Sắp xếp tài liệu"
            value={sortField}
            onChange={(e) => setSortField(e.target.value as SortField)}
            className="bg-white border border-slate-200 text-slate-700 rounded-md px-2 py-1 focus:outline-none focus:ring-1 focus:ring-blue-500 cursor-pointer"
          >
            {!virtualContents && <option value="updatedAt">Ngày đăng</option>}
            <option value="name">Tên tệp (A-Z)</option>
            <option value="size">Kích thước</option>
          </select>
          <button
            onClick={() => setSortAsc(!sortAsc)}
            className="p-1 hover:bg-slate-100 rounded text-slate-600 cursor-pointer"
            title="Đảo chiều sắp xếp"
          >
            <ArrowUpDown className="w-3.5 h-3.5" />
          </button>
        </div>
      </div>

      {/* Main Content Area */}
      {sortedItems.length === 0 && visibleFolders.length === 0 ? (
        <div className="bg-white rounded-2xl border border-slate-200 p-12 text-center flex flex-col items-center justify-center my-8">
          <div className="w-16 h-16 rounded-2xl bg-blue-50 text-blue-600 flex items-center justify-center mb-4">
            <Upload className="w-8 h-8 stroke-[1.8]" />
          </div>
          <h3 className="text-base font-bold text-slate-900">
            {effectiveSearchQuery.trim() ? `Không tìm thấy tài liệu phù hợp với "${effectiveSearchQuery}"` : 'Không tìm thấy tài liệu nào'}
          </h3>
          <p className="text-xs text-slate-500 mt-1 max-w-md">
            {effectiveSearchQuery.trim()
              ? 'Hãy thử kiểm tra lại chính tả hoặc tìm kiếm bằng từ khóa ngắn hơn.'
              : virtualContents ? 'Thư mục này chưa có nội dung.' : 'Kéo thả tệp từ máy tính của bạn vào đây hoặc nhấn vào nút "Tải tệp lên" để bắt đầu.'}
          </p>
          {effectiveSearchQuery.trim() && (
            <button
              type="button"
              onClick={() => handleSearchChange('')}
              className="mt-4 inline-flex items-center gap-1.5 px-3.5 py-1.5 bg-slate-100 hover:bg-slate-200 text-slate-700 text-xs font-semibold rounded-full transition-colors cursor-pointer"
            >
              <X className="w-3.5 h-3.5" />
              <span>Xóa bộ lọc tìm kiếm</span>
            </button>
          )}
          {!effectiveSearchQuery.trim() && !isReadOnly && (
            <div className="flex items-center gap-3 mt-5">
              <button
                onClick={() => docModals.openSubmission()}
                className="inline-flex items-center gap-2 px-4 py-2 bg-emerald-600 hover:bg-emerald-700 text-white rounded-full text-xs font-semibold shadow-xs hover:shadow-sm transition-all cursor-pointer"
                title="Nộp tài liệu kèm thông tin mô tả chuẩn hóa"
              >
                <FileText className="w-4 h-4 stroke-[2.2]" />
                <span>Nộp tài liệu</span>
              </button>
            </div>
          )}
        </div>
      ) : (
        <div className="space-y-8">
          {/* API Folders Section (from backend) */}
          {activeFilter !== 'trash' && visibleFolders.length > 0 && (
            <div>
              <h3 className="text-xs font-bold text-slate-500 uppercase tracking-wider mb-3">Thư mục ({visibleFolders.length})</h3>
              <div className="grid grid-cols-1 sm:grid-cols-2 md:grid-cols-3 lg:grid-cols-4 gap-4">
                {visibleFolders.map((folder) => (
                  <div
                    key={folder.id}
                    className={`bg-white rounded-xl p-4 border hover:shadow-sm transition-all group flex flex-col gap-2 relative ${
                      folder.isPendingHandover ? 'border-orange-300 bg-orange-50/30' : 'border-slate-200/90 hover:border-amber-400'
                    }`}
                  >
                    <div className="flex items-center justify-between">
                      <div
                        onClick={() => onNavigateFolder && onNavigateFolder(folder.id)}
                        role={virtualContents ? 'button' : undefined}
                        tabIndex={virtualContents ? 0 : undefined}
                        aria-label={virtualContents ? `Mở thư mục ${folder.name}` : undefined}
                        onKeyDown={virtualContents ? (event) => {
                          if (event.key === 'Enter' || event.key === ' ') { event.preventDefault(); onNavigateFolder?.(folder.id); }
                        } : undefined}
                        className="flex items-center gap-3 min-w-0 flex-1 cursor-pointer"
                      >
                        <div className="w-10 h-10 rounded-lg bg-amber-50 text-amber-600 flex items-center justify-center shrink-0 group-hover:bg-amber-500 group-hover:text-white transition-colors">
                          <Folder className="w-5 h-5 fill-current" />
                        </div>
                        <div className="min-w-0">
                          {renamingFolderId === folder.id ? (
                            <input
                              autoFocus
                              value={renameValue}
                              onChange={(e) => setRenameValue(e.target.value)}
                              onKeyDown={async (e) => {
                                if (e.key === 'Enter') {
                                  if (renameValue.trim() && onRenameFolder) {
                                    await onRenameFolder(folder.id, renameValue.trim());
                                  }
                                  setRenamingFolderId(null);
                                } else if (e.key === 'Escape') {
                                  setRenamingFolderId(null);
                                }
                              }}
                              onBlur={async () => {
                                if (renameValue.trim() && onRenameFolder) {
                                  await onRenameFolder(folder.id, renameValue.trim());
                                }
                                setRenamingFolderId(null);
                              }}
                              onClick={(e) => e.stopPropagation()}
                              className="text-xs font-semibold text-slate-900 border border-blue-400 rounded px-1 py-0.5 w-full focus:outline-none focus:ring-1 focus:ring-blue-500"
                            />
                          ) : (
                            <div className="flex items-center gap-1.5 flex-wrap">
                              <p className="text-sm font-semibold text-slate-900 truncate group-hover:text-amber-700 transition-colors">
                                {folder.name}
                              </p>
                              {/* EARS-28: nhãn nhận biết thư mục bàn giao */}
                              {folder.isPendingHandover && (
                                <span className="inline-flex items-center px-1.5 py-0.5 rounded text-[10px] font-bold bg-orange-100 text-orange-700 border border-orange-200 shrink-0">
                                  {driveKind === 'DepartmentShared'
                                    ? folder.isHandoverRecipient
                                      ? 'Bàn giao cho bạn · Chỉ xem'
                                      : folder.handoverRecipientName
                                        ? `Bàn giao cho: ${folder.handoverRecipientName}`
                                        : 'Trưởng phòng lưu giữ'
                                    : 'Chờ xác nhận'}
                                </span>
                              )}
                            </div>
                          )}
                          <p className="text-[11px] text-slate-400">{virtualContents ? '—' : new Date(folder.createdAt).toLocaleDateString('vi-VN')}</p>
                        </div>
                      </div>
                      {/* Action menu — cho phép trong Kho chung khi không bị chỉ đọc (EARS-25: quản lý được thao tác thư mục bàn giao) */}
                      {!isReadOnly && (!folder.isPendingHandover || driveKind === 'DepartmentShared') && (
                        <div className="relative shrink-0">
                          <button
                            onClick={(e) => {
                              e.stopPropagation();
                              setFolderMenuOpenId(folderMenuOpenId === folder.id ? null : folder.id);
                            }}
                            className="p-1 text-slate-400 hover:text-slate-700 hover:bg-slate-100 rounded transition-colors cursor-pointer opacity-0 group-hover:opacity-100"
                            title="Tùy chọn"
                          >
                            <MoreHorizontal className="w-4 h-4" />
                          </button>
                          {folderMenuOpenId === folder.id && (
                            <div
                              className="absolute right-0 top-7 z-20 bg-white border border-slate-200 rounded-lg shadow-lg py-1 min-w-[140px]"
                              onMouseLeave={() => setFolderMenuOpenId(null)}
                            >
                              <>
                                <button
                                  onClick={(e) => {
                                    e.stopPropagation();
                                    setFolderMenuOpenId(null);
                                    setRenamingFolderId(folder.id);
                                    setRenameValue(folder.name);
                                  }}
                                  className="w-full flex items-center gap-2 px-3 py-2 text-xs text-slate-700 hover:bg-blue-50 hover:text-blue-700 transition-colors cursor-pointer"
                                >
                                  <Pencil className="w-3.5 h-3.5" />
                                  Đổi tên
                                </button>
                                {onShareFolder && (!folder.isPendingHandover || driveKind === 'DepartmentShared') && (
                                  <button type="button" onClick={(e) => { e.stopPropagation(); setFolderMenuOpenId(null); onShareFolder(folder); }}
                                    className="w-full flex items-center gap-2 px-3 py-2 text-xs text-slate-700 hover:bg-blue-50 hover:text-blue-700">
                                    <Share2 className="w-3.5 h-3.5" /> Chia sẻ thư mục
                                  </button>
                                )}
                                <button
                                  onClick={(e) => {
                                    e.stopPropagation();
                                    setFolderMenuOpenId(null);
                                    if (onMoveFolder) onMoveFolder(folder);
                                  }}
                                  className="w-full flex items-center gap-2 px-3 py-2 text-xs text-slate-700 hover:bg-blue-50 hover:text-blue-700 transition-colors cursor-pointer"
                                >
                                  <FolderOutput className="w-3.5 h-3.5" />
                                  Di chuyển
                                </button>
                                <button
                                  onClick={(e) => {
                                    e.stopPropagation();
                                    setFolderMenuOpenId(null);
                                    if (window.confirm(`Chuyển thư mục "${folder.name}" vào thùng rác?`)) {
                                      if (onTrashFolder) onTrashFolder(folder.id);
                                    }
                                  }}
                                  className="w-full flex items-center gap-2 px-3 py-2 text-xs text-rose-600 hover:bg-rose-50 transition-colors cursor-pointer"
                                >
                                  <Trash2 className="w-3.5 h-3.5" />
                                  Xoá vào thùng rác
                                </button>
                              </>
                            </div>
                          )}
                        </div>
                      )}
                    </div>
                    {/* Handover confirm button (F2) — chỉ cho Personal drive; Kho chung không có bước xác nhận (EARS-26) */}
                    {folder.isPendingHandover && driveKind !== 'DepartmentShared' && onConfirmHandover && (
                      <button
                        onClick={(e) => {
                          e.stopPropagation();
                          setHandoverConfirmFolderId(folder.id);
                        }}
                        className="w-full flex items-center justify-center gap-1.5 px-3 py-1.5 text-xs font-semibold text-white bg-orange-500 hover:bg-orange-600 rounded-lg transition-colors cursor-pointer"
                      >
                        <CheckCircle className="w-3.5 h-3.5" />
                        Xác nhận tiếp nhận
                      </button>
                    )}
                  </div>
                ))}
              </div>
            </div>
          )}

          {/* Legacy Folders Section (from DriveItem list) */}
          {folders.length > 0 && (
            <div>
              <h3 className="text-xs font-bold text-slate-500 uppercase tracking-wider mb-3">Thư mục ({folders.length})</h3>
              <div className="grid grid-cols-1 sm:grid-cols-2 md:grid-cols-3 lg:grid-cols-4 gap-4">
                {folders.map((folder) => (
                  <div
                    key={folder.id}
                    onDoubleClick={() => setCurrentFolderId(folder.id)}
                    className="bg-white rounded-xl p-4 border border-slate-200/90 hover:border-blue-400 hover:shadow-sm transition-all cursor-pointer group flex items-center justify-between"
                  >
                    <div onClick={() => setCurrentFolderId(folder.id)} className="flex items-center gap-3 min-w-0 flex-1">
                      <div className="w-10 h-10 rounded-lg bg-blue-50 text-blue-600 flex items-center justify-center shrink-0 group-hover:bg-blue-600 group-hover:text-white transition-colors">
                        <Folder className="w-5 h-5 fill-current" />
                      </div>
                      <div className="min-w-0">
                        <p className="text-sm font-semibold text-slate-900 truncate group-hover:text-blue-600 transition-colors">{folder.name}</p>
                        <p className="text-[11px] text-slate-400">{folder.sizeFormatted}</p>
                      </div>
                    </div>
                  </div>
                ))}
              </div>
            </div>
          )}

          {/* Files Section */}
          {files.length > 0 && (
            <div>
              <h3 className="text-xs font-bold text-slate-500 uppercase tracking-wider mb-3">Tệp tin ({files.length})</h3>

              {viewMode === 'grid' ? (
                /* GRID VIEW (Document Preview Cards) */
                <div className="grid grid-cols-1 sm:grid-cols-2 md:grid-cols-3 lg:grid-cols-3 xl:grid-cols-4 gap-4">
                  {files.map((file) => {
                    const keywordsList: string[] = file.metadata?.keywords
                      ? file.metadata.keywords
                          .split(',')
                          .map((k: string) => k.trim())
                          .filter(Boolean)
                      : file.tags && file.tags.length > 0
                        ? file.tags
                        : [];

                    return (
                      <div
                        key={file.id}
                        onClick={() =>
                          file.archiveKind === 'folder' ||
                          file.archiveKind === 'batch' ||
                          (!file.archiveKind && file.name.toLowerCase().endsWith('.zip'))
                            ? onOpenItem(file)
                            : void onDownloadItem(file)
                        }
                        className="group relative bg-white hover:bg-slate-50/80 border border-slate-200/90 hover:border-blue-300 rounded-xl p-3.5 flex flex-col justify-between shadow-2xs hover:shadow-md transition-all duration-200 cursor-pointer"
                      >
                        {/* Header: File Icon + Title/Name + Actions */}
                        <div>
                          <div className="flex items-start justify-between gap-2">
                            <div className="flex items-start gap-2.5 min-w-0 flex-1">
                              <div className="shrink-0 mt-0.5">{getGoogleDriveIcon(file.fileType, file.extension)}</div>
                              <div className="min-w-0 flex-1">
                                {renamingFileId === file.id ? (
                                  <input
                                    autoFocus
                                    data-rename-file={file.id}
                                    value={renameFileValue}
                                    onChange={(e) => {
                                      setRenameFileValue(e.target.value);
                                      setRenameFileError('');
                                    }}
                                    onKeyDown={async (e) => {
                                      if (e.key === 'Enter') {
                                        const trimmed = renameFileValue.trim();
                                        if (!trimmed) {
                                          setRenameFileError('Tên tệp không hợp lệ.');
                                          return;
                                        }
                                        if (onRenameFile) await onRenameFile(file.id, trimmed);
                                        setRenamingFileId(null);
                                        setRenameFileError('');
                                      } else if (e.key === 'Escape') {
                                        setRenamingFileId(null);
                                        setRenameFileError('');
                                      }
                                    }}
                                    onBlur={async () => {
                                      const trimmed = renameFileValue.trim();
                                      if (!trimmed) {
                                        setRenamingFileId(null);
                                        setRenameFileError('');
                                        return;
                                      }
                                      if (onRenameFile) await onRenameFile(file.id, trimmed);
                                      setRenamingFileId(null);
                                      setRenameFileError('');
                                    }}
                                    onClick={(e) => e.stopPropagation()}
                                    className="text-xs font-bold text-slate-900 border border-blue-400 rounded px-1 py-0.5 w-full focus:outline-none focus:ring-1 focus:ring-blue-500"
                                  />
                                ) : (
                                  <div>
                                    <h4
                                      className="text-xs font-bold text-slate-900 truncate group-hover:text-blue-600 transition-colors leading-snug"
                                      title={file.metadata?.title || file.name}
                                    >
                                      {file.metadata?.title || file.name}
                                    </h4>
                                    {file.metadata?.title && file.metadata.title.trim().toLowerCase() !== file.name.trim().toLowerCase() && (
                                      <p className="text-[10px] text-slate-400 font-mono truncate mt-0.5" title={file.name}>
                                        {file.name}
                                      </p>
                                    )}
                                    {file.contentSnippet && (
                                      <p
                                        className="text-[10px] text-amber-800 bg-amber-50/70 border border-amber-200/50 rounded px-1.5 py-0.5 mt-1 line-clamp-2"
                                        title={file.contentSnippet}
                                      >
                                        {file.contentSnippet}
                                      </p>
                                    )}
                                  </div>
                                )}
                              </div>
                            </div>

                            {/* Actions Menu */}
                            <div className="flex items-center gap-0.5 shrink-0" onClick={(e) => e.stopPropagation()}>
                              {virtualContents ? <button type="button" disabled={downloadsDisabled} title="Tải về"
                                aria-label={`Tải ${file.name}`} onClick={() => onDownloadItem(file)}
                                className="p-1.5 hover:bg-slate-100 rounded text-slate-500 hover:text-blue-600 disabled:opacity-40">
                                <Download className="w-4 h-4" />
                              </button> : <DocumentContextMenu
                                file={file}
                                docModals={docModals}
                                onDownload={() => onDownloadItem(file)}
                                onShare={isReadOnly ? undefined : () => onShareItem(file)}
                                onRename={() => {
                                  setRenameFileValue(file.name);
                                  setRenamingFileId(file.id);
                                }}
                                onToggleStar={() => onToggleStar(file.id)}
                                onDelete={() => onDeleteFile(file.id)}
                              />}
                            </div>
                          </div>

                          {/* Middle: Keywords Tags */}
                          {!virtualContents && <div className="mt-2.5 flex items-center gap-1.5 flex-wrap">
                            {keywordsList.length > 0 ? (
                              <>
                                <Tag className="w-3 h-3 text-blue-500 shrink-0" />
                                {keywordsList.slice(0, 3).map((kw) => (
                                  <span
                                    key={kw}
                                    className="inline-flex items-center px-1.5 py-0.5 rounded-md bg-blue-50 text-blue-700 text-[10px] font-medium border border-blue-100/80 truncate max-w-[120px]"
                                    title={kw}
                                  >
                                    #{kw}
                                  </span>
                                ))}
                                {keywordsList.length > 3 && <span className="text-[9px] text-slate-400 font-medium">+{keywordsList.length - 3}</span>}
                              </>
                            ) : (
                              <span className="text-[10px] text-slate-300 italic flex items-center gap-1">
                                <Tag className="w-2.5 h-2.5 text-slate-300" />
                                Chưa có từ khóa
                              </span>
                            )}
                          </div>}
                        </div>

                        {/* Footer: Size • Date • Badges */}
                        <div className="mt-3 pt-2 border-t border-slate-100 flex items-center justify-between text-[10px] text-slate-400">
                          <div className="flex items-center gap-1.5 truncate">
                            {file.sizeFormatted && <span className="font-mono font-medium text-slate-600">{file.sizeFormatted}</span>}
                            {file.sizeFormatted && file.updatedAt && <span>•</span>}
                            {file.updatedAt && <span className="truncate">{file.updatedAt}</span>}
                          </div>

                          <div className="flex items-center gap-1 shrink-0">
                            <RetentionBadge expiresAt={file.expiresAt} />
                            {file.scanStatus === 'TooLargeToScan' && (
                              <span
                                className="inline-flex items-center gap-0.5 px-1.5 py-0.5 bg-amber-50 text-amber-700 border border-amber-200/60 rounded text-[9px] font-medium"
                                title="Tệp có kích thước quá lớn để quét virus"
                              >
                                <ShieldAlert className="w-2.5 h-2.5 text-amber-500" /> Quá lớn
                              </span>
                            )}
                            {driveKind === 'DepartmentShared' && file.authorName && (
                              <span className="text-slate-500 truncate max-w-[80px]" title={file.authorName}>
                                {file.authorName}
                              </span>
                            )}
                          </div>
                        </div>
                      </div>
                    );
                  })}
                </div>
              ) : (
                /* List View */
                <div className="bg-white rounded-xl border border-slate-200/90 shadow-xs overflow-hidden">
                  <div className="overflow-x-auto">
                    <table className="w-full text-left border-collapse text-xs">
                      <thead>
                        <tr className="border-b border-slate-100 text-slate-500 uppercase tracking-wider font-semibold text-[11px] bg-slate-50/50">
                          <th className="py-3.5 px-4 text-center w-14 font-semibold">STT</th>
                          <th className="py-3.5 px-6">Tên tài liệu</th>
                          <th className="py-3.5 px-6">Chủ sở hữu</th>
                          <th className="py-3.5 px-6">Cập nhật lần cuối</th>
                          <th className="py-3.5 px-6">Kích thước</th>
                          <th className="py-3.5 px-6 text-right">Thao tác</th>
                        </tr>
                      </thead>
                      <tbody className="divide-y divide-slate-100">
                        {files.map((file, index) => (
                          <tr
                            key={file.id}
                            onClick={() => {
                              if (renamingFileId !== file.id) onOpenItem(file);
                            }}
                            className="hover:bg-slate-50/80 transition-colors group cursor-pointer"
                          >
                            <td className="py-3.5 px-4 text-center font-mono text-slate-500 font-medium text-xs">{index + 1}</td>
                            <td className="py-3.5 px-6">
                              <div className="flex items-center gap-3">
                                {!virtualContents && <button
                                  onClick={(e) => {
                                    e.stopPropagation();
                                    onToggleStar(file.id);
                                  }}
                                  className="text-slate-300 hover:text-amber-500 cursor-pointer"
                                >
                                  <Star className={`w-4 h-4 ${file.starred ? 'fill-amber-400 text-amber-500' : ''}`} />
                                </button>}
                                <div className="shrink-0">{getFileIcon(file.fileType)}</div>
                                <div>
                                  {renamingFileId === file.id ? (
                                    <>
                                      <input
                                        autoFocus
                                        data-rename-file={file.id}
                                        value={renameFileValue}
                                        onChange={(e) => {
                                          setRenameFileValue(e.target.value);
                                          setRenameFileError('');
                                        }}
                                        onKeyDown={async (e) => {
                                          if (e.key === 'Enter') {
                                            const trimmed = renameFileValue.trim();
                                            if (!trimmed) {
                                              setRenameFileError('Tên tệp không hợp lệ.');
                                              return;
                                            }
                                            if (onRenameFile) await onRenameFile(file.id, trimmed);
                                            setRenamingFileId(null);
                                            setRenameFileError('');
                                          } else if (e.key === 'Escape') {
                                            setRenamingFileId(null);
                                            setRenameFileError('');
                                          }
                                        }}
                                        onBlur={async () => {
                                          const trimmed = renameFileValue.trim();
                                          if (!trimmed) {
                                            setRenamingFileId(null);
                                            setRenameFileError('');
                                            return;
                                          }
                                          if (onRenameFile) await onRenameFile(file.id, trimmed);
                                          setRenamingFileId(null);
                                          setRenameFileError('');
                                        }}
                                        onClick={(e) => e.stopPropagation()}
                                        onFocus={(e) => {
                                          const dotIdx = file.name.lastIndexOf('.');
                                          const end = dotIdx > 0 ? dotIdx : file.name.length;
                                          e.target.setSelectionRange(0, end);
                                        }}
                                        className="text-xs font-semibold text-slate-900 border border-blue-400 rounded px-1 py-0.5 focus:outline-none focus:ring-1 focus:ring-blue-500"
                                      />
                                      {renameFileError && <p className="text-[10px] text-red-500 mt-0.5">{renameFileError}</p>}
                                    </>
                                  ) : (
                                    <div>
                                      <span
                                        className="font-semibold text-blue-600 hover:text-blue-800 hover:underline transition-colors cursor-pointer block truncate"
                                        title={file.metadata?.title || file.name}
                                      >
                                        {file.metadata?.title || file.name}
                                      </span>
                                      {file.metadata?.title && file.metadata.title.trim().toLowerCase() !== file.name.trim().toLowerCase() && (
                                        <span className="text-[10px] text-slate-400 font-mono truncate block" title={file.name}>
                                          {file.name}
                                        </span>
                                      )}
                                      {file.contentSnippet && (
                                        <p
                                          className="text-[10px] text-amber-800 bg-amber-50/70 border border-amber-200/50 rounded px-1.5 py-0.5 mt-0.5 line-clamp-1"
                                          title={file.contentSnippet}
                                        >
                                          {file.contentSnippet}
                                        </p>
                                      )}
                                    </div>
                                  )}
                                  {file.tags.length > 0 && (
                                    <div className="flex items-center gap-1.5 mt-0.5 text-[10px] text-slate-400">{file.tags.join(' · ')}</div>
                                  )}
                                  {driveKind === 'DepartmentShared' && file.authorName && (
                                    <div className="text-[10px] text-slate-500 mt-0.5">{file.authorName}</div>
                                  )}
                                  {file.scanStatus === 'TooLargeToScan' && (
                                    <span className="inline-flex items-center gap-1 px-1.5 py-0.5 bg-amber-100 text-amber-700 text-[10px] rounded font-medium mt-0.5 mr-1">
                                      <ShieldAlert className="w-3 h-3" /> Quá lớn để quét virus
                                    </span>
                                  )}
                                  <RetentionBadge expiresAt={file.expiresAt} className="mt-0.5" />
                                </div>
                              </div>
                            </td>
                            <td className="py-3.5 px-6 text-slate-600">
                              <span className="font-medium text-slate-700">{file.owner.name}</span>
                              {file.deletedBy && <span className="block text-[10px] text-rose-600">Người xóa: {file.deletedBy}</span>}
                            </td>
                            <td className="py-3.5 px-6 text-slate-500">{file.deletedAt || file.updatedAt || (virtualContents ? '—' : '')}</td>
                            <td className="py-3.5 px-6 text-slate-600 font-mono">{file.sizeFormatted}</td>
                            <td className="py-3.5 px-6 text-right">
                              <div onClick={(e) => e.stopPropagation()} className="flex items-center justify-end gap-1">
                                {!isReadOnly && (
                                  <button
                                    onClick={() => {
                                      setRenameFileValue(file.name);
                                      setRenamingFileId(file.id);
                                    }}
                                    className="p-1.5 hover:bg-slate-100 rounded text-slate-500 hover:text-blue-600 transition-colors cursor-pointer"
                                    title="Đổi tên"
                                  >
                                    <Pencil className="w-4 h-4" />
                                  </button>
                                )}
                                {!isReadOnly && (
                                  <button
                                    onClick={() => onShareItem(file)}
                                    className="p-1.5 hover:bg-slate-100 rounded text-slate-500 hover:text-blue-600 transition-colors cursor-pointer"
                                    title="Chia sẻ"
                                  >
                                    <Share2 className="w-4 h-4" />
                                  </button>
                                )}
                                {!isReadOnly && (
                                  <button
                                    type="button"
                                    onClick={() => docModals.openDetails(file.id)}
                                    className="p-1.5 hover:bg-emerald-50 rounded-lg text-emerald-600 hover:text-emerald-700 transition-colors cursor-pointer"
                                    title="Xem chi tiết thông tin về tệp"
                                  >
                                    <FileText className="w-4 h-4" />
                                  </button>
                                )}
                                <button
                                  onClick={() => {
                                    if (!downloadsDisabled) onDownloadItem(file, confirmUnscanned);
                                  }}
                                  disabled={downloadsDisabled}
                                  aria-label={virtualContents ? `Tải ${file.name}` : undefined}
                                  className="p-1.5 hover:bg-slate-100 rounded text-slate-500 hover:text-blue-600 transition-colors cursor-pointer disabled:opacity-40 disabled:cursor-not-allowed"
                                  title={downloadsDisabled ? downloadsDisabledReason : 'Tải về'}
                                >
                                  <Download className="w-4 h-4" />
                                </button>
                                {!isReadOnly && (
                                  <button
                                    onClick={() => onDeleteFile(file.id)}
                                    className="p-1.5 hover:bg-slate-100 rounded text-slate-500 hover:text-rose-600 transition-colors cursor-pointer"
                                    title="Chuyển vào thùng rác"
                                  >
                                    <Trash2 className="w-4 h-4" />
                                  </button>
                                )}
                                {!virtualContents && <DocumentContextMenu
                                  file={file}
                                  docModals={docModals}
                                  onDownload={() => onDownloadItem(file)}
                                  onShare={isReadOnly ? undefined : () => onShareItem(file)}
                                  onRename={() => {
                                    setRenameFileValue(file.name);
                                    setRenamingFileId(file.id);
                                  }}
                                  onToggleStar={() => onToggleStar(file.id)}
                                  onDelete={() => onDeleteFile(file.id)}
                                />}
                              </div>
                            </td>
                          </tr>
                        ))}
                      </tbody>
                    </table>
                  </div>
                </div>
              )}
            </div>
          )}
        </div>
      )}

      {/* Bộ Modals quản lý tài liệu và thông tin tệp tập trung */}
      {!virtualContents && <DocumentModalsContainer
        parentFolderId={currentFolderId && !currentFolderId.startsWith('drive-') ? currentFolderId : null}
        drive={driveKind === 'DepartmentShared' ? 'shared' : 'personal'}
        departmentId={driveKind === 'DepartmentShared' ? driveOwnerId : undefined}
        {...docModals.containerProps}
      />}
    </div>
  );
};
