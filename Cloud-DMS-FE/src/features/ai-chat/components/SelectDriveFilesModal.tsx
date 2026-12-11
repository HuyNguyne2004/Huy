import React, { useCallback, useEffect, useState } from 'react';
import {
  X,
  FileText,
  Folder,
  FolderArchive,
  Check,
  AlertTriangle,
  Loader2,
  ChevronRight,
  ArrowLeft,
  Search,
} from 'lucide-react';
import { driveApi, ArchiveMember } from '@/features/drive/api/driveApi';
import { folderApi } from '@/features/drive/api/folderApi';
import { DriveItem } from '@/features/drive/types';
import { mapDriveChildrenToItems } from '@/features/department-admin/views/departmentDriveItems';
import { useAuth } from '@/context/AuthContext';
import { AiNotebookSourceInput } from '../types/aiChat.types';

interface SelectDriveFilesModalProps {
  isOpen: boolean;
  onClose: () => void;
  onConfirm: (sources: AiNotebookSourceInput[]) => Promise<void>;
  maxRemaining: number;
}

type SourceTab = 'personal' | 'shared-store' | 'shared' | 'search';

export const SelectDriveFilesModal: React.FC<SelectDriveFilesModalProps> = ({
  isOpen,
  onClose,
  onConfirm,
  maxRemaining,
}) => {
  const { user } = useAuth();
  const [activeTab, setActiveTab] = useState<SourceTab>('personal');
  const [folderStack, setFolderStack] = useState<Array<{ id: string | null; name: string }>>([{ id: null, name: 'Gốc' }]);
  const [items, setItems] = useState<DriveItem[]>([]);
  const [loading, setLoading] = useState(false);
  const [submitting, setSubmitting] = useState(false);
  const [search, setSearch] = useState('');
  const [selected, setSelected] = useState<Map<string, { input: AiNotebookSourceInput; label: string }>>(new Map());
  const [expandedArchive, setExpandedArchive] = useState<{ file: DriveItem; members: ArchiveMember[] } | null>(null);
  const [loadingArchive, setLoadingArchive] = useState(false);
  const [error, setError] = useState<string | null>(null);

  const currentFolderId = folderStack[folderStack.length - 1]?.id ?? null;

  const loadTabItems = useCallback(async (tab: SourceTab, folderId: string | null, searchTerm: string) => {
    setLoading(true);
    setError(null);
    try {
      if (tab === 'personal') {
        const res = await folderApi.getDriveChildren('personal', { folderId: folderId ?? undefined });
        setItems(mapDriveChildrenToItems(res));
      } else if (tab === 'shared-store') {
        if (!user?.departmentId) {
          setItems([]);
        } else {
          const res = await folderApi.getDriveChildren('shared', {
            departmentId: user.departmentId,
            folderId: folderId ?? undefined,
          });
          setItems(mapDriveChildrenToItems(res, { ownerFallback: 'Kho chung' }));
        }
      } else if (tab === 'shared') {
        const res = await driveApi.getSharedFiles({ pageNumber: 1, pageSize: 100 });
        setItems(
          (res.items ?? []).map((sf) => ({
            id: sf.id,
            archiveKind: sf.archiveKind,
            name: sf.name,
            type: 'file' as const,
            fileType: sf.fileType,
            extension: sf.extension,
            size: sf.size,
            sizeFormatted: sf.sizeFormatted,
            updatedAt: sf.sharedAtFormatted,
            createdAt: sf.createdAt,
            owner: sf.owner,
            parentId: null,
            starred: false,
            trashed: false,
            sharedWith: ['shared'],
            tags: [],
            scanStatus: (sf.scanStatus ?? null) as DriveItem['scanStatus'],
          })),
        );
      } else if (tab === 'search') {
        if (!searchTerm.trim()) {
          setItems([]);
        } else {
          const res = await driveApi.searchFiles(searchTerm.trim(), null, 'hybrid');
          setItems(res.items ?? []);
        }
      }
    } catch {
      setError('Không thể tải danh sách tài liệu từ Drive.');
      setItems([]);
    } finally {
      setLoading(false);
    }
  }, [user?.departmentId]);

  useEffect(() => {
    if (!isOpen) return;
    setSelected(new Map());
    setExpandedArchive(null);
    setActiveTab('personal');
    setFolderStack([{ id: null, name: 'Gốc' }]);
    setSearch('');
  }, [isOpen]);

  useEffect(() => {
    if (!isOpen || activeTab === 'search') return;
    void loadTabItems(activeTab, currentFolderId, search);
  }, [isOpen, activeTab, currentFolderId, loadTabItems]);

  if (!isOpen) return null;

  const filtered = items.filter((item) => {
    if (activeTab === 'search' || !search.trim()) return true;
    return item.name.toLowerCase().includes(search.trim().toLowerCase());
  });

  const handleSwitchTab = (tab: SourceTab) => {
    setExpandedArchive(null);
    setActiveTab(tab);
    setFolderStack([{ id: null, name: 'Gốc' }]);
  };

  const handleEnterFolder = (folder: DriveItem) => {
    setFolderStack((prev) => [...prev, { id: folder.id, name: folder.name }]);
  };

  const handleGoBackFolder = () => {
    if (folderStack.length <= 1) return;
    setFolderStack((prev) => prev.slice(0, -1));
  };

  const toggleSingleFile = (file: DriveItem) => {
    if (file.scanStatus !== 'Clean') return;
    const key = `${file.id}:root`;
    setSelected((prev) => {
      const next = new Map(prev);
      if (next.has(key)) {
        next.delete(key);
      } else if (next.size < maxRemaining) {
        next.set(key, { input: { fileId: file.id }, label: file.name });
      }
      return next;
    });
  };

  const openArchiveMembers = async (file: DriveItem) => {
    if (file.scanStatus !== 'Clean') return;
    setLoadingArchive(true);
    setError(null);
    try {
      const members = await driveApi.getArchiveTree(file.id);
      setExpandedArchive({ file, members: members.filter((m) => !m.isDirectory) });
    } catch {
      setError('Không thể đọc danh sách tệp con trong gói ZIP.');
    } finally {
      setLoadingArchive(false);
    }
  };

  const toggleArchiveMember = (file: DriveItem, member: ArchiveMember) => {
    const key = `${file.id}:${member.id}`;
    setSelected((prev) => {
      const next = new Map(prev);
      if (next.has(key)) {
        next.delete(key);
      } else if (next.size < maxRemaining) {
        next.set(key, {
          input: { fileId: file.id, archiveMemberId: member.id },
          label: `${file.name} (${member.path})`,
        });
      }
      return next;
    });
  };

  const handleConfirm = async () => {
    if (selected.size === 0) return;
    setSubmitting(true);
    setError(null);
    try {
      await onConfirm(Array.from(selected.values()).map((v) => v.input));
      onClose();
    } catch (err: any) {
      // AI_FILE_TOO_LARGE: thông báo rõ ràng bằng tiếng Việt
      const code = err?.response?.data?.code ?? err?.code;
      if (code === 'AI_FILE_TOO_LARGE') {
        setError('Tệp vượt quá 25 MB, AI chưa hỗ trợ đọc. Vui lòng chọn tệp nhỏ hơn.');
      } else {
        const detail = err?.response?.data?.detail || err?.message || 'Không thể gắn tệp vào Notebook.';
        setError(detail);
      }
    } finally {
      setSubmitting(false);
    }
  };

  const handleSearchSubmit = (e: React.FormEvent) => {
    e.preventDefault();
    if (activeTab === 'search') {
      void loadTabItems('search', null, search);
    }
  };

  return (
    <div className="fixed inset-0 z-50 flex items-center justify-center bg-black/50 p-4">
      <div className="bg-white rounded-xl shadow-xl w-full max-w-2xl max-h-[85vh] flex flex-col overflow-hidden">
        <div className="flex items-center justify-between px-5 py-4 border-b">
          <div>
            <h3 className="text-base font-semibold text-gray-900">Chọn tài liệu từ Drive</h3>
            <p className="text-xs text-gray-500 mt-0.5">
              Chỉ các tệp đã quét virus Clean mới có thể gắn vào Notebook (tối đa thêm {maxRemaining} nguồn).
            </p>
          </div>
          <button onClick={onClose} className="p-1.5 rounded-lg hover:bg-gray-100 text-gray-500" aria-label="Đóng">
            <X className="w-5 h-5" />
          </button>
        </div>

        {/* Tabs */}
        <div className="px-5 pt-2 border-b flex items-center gap-2 text-xs bg-white">
          <button
            type="button"
            onClick={() => handleSwitchTab('personal')}
            className={`px-3 py-2 border-b-2 font-medium ${activeTab === 'personal' ? 'border-indigo-600 text-indigo-700' : 'border-transparent text-gray-500 hover:text-gray-800'}`}
          >
            My Drive
          </button>
          {user?.departmentId && (
            <button
              type="button"
              onClick={() => handleSwitchTab('shared-store')}
              className={`px-3 py-2 border-b-2 font-medium ${activeTab === 'shared-store' ? 'border-indigo-600 text-indigo-700' : 'border-transparent text-gray-500 hover:text-gray-800'}`}
            >
              Kho chung
            </button>
          )}
          <button
            type="button"
            onClick={() => handleSwitchTab('shared')}
            className={`px-3 py-2 border-b-2 font-medium ${activeTab === 'shared' ? 'border-indigo-600 text-indigo-700' : 'border-transparent text-gray-500 hover:text-gray-800'}`}
          >
            Được chia sẻ
          </button>
          <button
            type="button"
            onClick={() => handleSwitchTab('search')}
            className={`px-3 py-2 border-b-2 font-medium inline-flex items-center gap-1 ${activeTab === 'search' ? 'border-indigo-600 text-indigo-700' : 'border-transparent text-gray-500 hover:text-gray-800'}`}
          >
            <Search className="w-3.5 h-3.5" />
            <span>Tìm nội dung</span>
          </button>
        </div>

        <form onSubmit={handleSearchSubmit} className="px-5 py-3 border-b bg-gray-50 flex items-center gap-2">
          {!expandedArchive && folderStack.length > 1 && (activeTab === 'personal' || activeTab === 'shared-store') && (
            <button
              type="button"
              onClick={handleGoBackFolder}
              className="shrink-0 inline-flex items-center gap-1 text-xs px-2.5 py-1.5 rounded-lg border bg-white hover:bg-gray-100 text-gray-700"
            >
              <ArrowLeft className="w-3.5 h-3.5" />
              <span>{folderStack[folderStack.length - 1]?.name}</span>
            </button>
          )}
          <input
            type="text"
            value={search}
            onChange={(e) => setSearch(e.target.value)}
            placeholder={activeTab === 'search' ? 'Nhập từ khóa tìm nội dung tài liệu rồi nhấn Enter...' : 'Lọc theo tên tệp trong thư mục...'}
            className="w-full px-3 py-1.5 text-sm border rounded-lg bg-white focus:outline-none focus:ring-2 focus:ring-indigo-500"
          />
          {activeTab === 'search' && (
            <button
              type="submit"
              className="shrink-0 text-xs px-3 py-1.5 rounded-lg bg-indigo-600 text-white hover:bg-indigo-700"
            >
              Tìm
            </button>
          )}
          {expandedArchive && (
            <button
              type="button"
              onClick={() => setExpandedArchive(null)}
              className="shrink-0 text-xs px-2.5 py-1.5 rounded-lg border bg-white hover:bg-gray-100 text-gray-700"
            >
              Quay lại
            </button>
          )}
        </form>

        {error && (
          <div className="mx-5 mt-3 px-3 py-2 rounded-lg bg-red-50 border border-red-200 text-xs text-red-700 flex items-center gap-2">
            <AlertTriangle className="w-4 h-4 shrink-0" />
            <span>{error}</span>
          </div>
        )}

        <div className="flex-1 overflow-y-auto p-5 space-y-2">
          {loading || loadingArchive ? (
            <div className="flex items-center justify-center py-12 text-gray-500 text-sm gap-2">
              <Loader2 className="w-4 h-4 animate-spin" />
              <span>Đang tải danh sách tài liệu...</span>
            </div>
          ) : expandedArchive ? (
            <>
              <div className="text-xs font-medium text-gray-600 mb-2">
                Chọn từng tệp con trong gói: <span className="font-semibold text-gray-900">{expandedArchive.file.name}</span>
              </div>
              {expandedArchive.members.length === 0 ? (
                <p className="text-sm text-gray-500 py-6 text-center">Không có tệp con nào trong gói ZIP này.</p>
              ) : (
                expandedArchive.members.map((member) => {
                  const key = `${expandedArchive.file.id}:${member.id}`;
                  const isChecked = selected.has(key);
                  return (
                    <button
                      key={member.id}
                      type="button"
                      onClick={() => toggleArchiveMember(expandedArchive.file, member)}
                      className={`w-full flex items-center justify-between px-3 py-2.5 rounded-lg border text-left transition ${
                        isChecked ? 'border-indigo-500 bg-indigo-50' : 'border-gray-200 hover:bg-gray-50'
                      }`}
                    >
                      <div className="flex items-center gap-2.5 min-w-0">
                        <FileText className="w-4 h-4 text-indigo-600 shrink-0" />
                        <span className="text-sm text-gray-800 truncate">{member.path}</span>
                      </div>
                      {isChecked && <Check className="w-4 h-4 text-indigo-600 shrink-0" />}
                    </button>
                  );
                })
              )}
            </>
          ) : filtered.length === 0 ? (
            <p className="text-sm text-gray-500 py-8 text-center">
              {activeTab === 'search' ? 'Nhập từ khóa để tìm kiếm tài liệu.' : 'Không tìm thấy tài liệu phù hợp.'}
            </p>
          ) : (
            filtered.map((item) => {
              if (item.type === 'folder') {
                return (
                  <div
                    key={item.id}
                    onClick={() => handleEnterFolder(item)}
                    className="flex items-center justify-between px-3 py-2.5 rounded-lg border border-gray-200 hover:bg-gray-50 cursor-pointer"
                  >
                    <div className="flex items-center gap-2.5 min-w-0">
                      <Folder className="w-4 h-4 text-blue-600 shrink-0" />
                      <span className="text-sm font-medium text-gray-800 truncate">{item.name}</span>
                    </div>
                    <ChevronRight className="w-4 h-4 text-gray-400 shrink-0" />
                  </div>
                );
              }

              const isClean = item.scanStatus === 'Clean';
              const isPackage = item.archiveKind === 'folder' || item.archiveKind === 'batch';
              const key = `${item.id}:root`;
              const isChecked = selected.has(key);

              return (
                <div
                  key={item.id}
                  className={`flex items-center justify-between px-3 py-2.5 rounded-lg border ${
                    !isClean
                      ? 'bg-gray-50 border-gray-200 opacity-65'
                      : isChecked
                        ? 'border-indigo-500 bg-indigo-50'
                        : 'border-gray-200 hover:bg-gray-50'
                  }`}
                >
                  <div className="flex items-center gap-2.5 min-w-0">
                    {isPackage ? (
                      <FolderArchive className="w-4 h-4 text-amber-600 shrink-0" />
                    ) : (
                      <FileText className="w-4 h-4 text-indigo-600 shrink-0" />
                    )}
                    <div className="min-w-0">
                      <div className="text-sm font-medium text-gray-800 truncate">{item.name}</div>
                      <div className="text-xs text-gray-500 flex items-center gap-2">
                        <span>{isClean ? 'Clean' : `Bị chặn (${item.scanStatus ?? 'Pending'})`}</span>
                        {isPackage && <span className="text-amber-700">Gói thư mục (chọn từng tệp con)</span>}
                      </div>
                    </div>
                  </div>

                  {isClean && (
                    isPackage ? (
                      <button
                        type="button"
                        onClick={() => void openArchiveMembers(item)}
                        className="inline-flex items-center gap-1 px-2.5 py-1 text-xs font-medium rounded-md border border-indigo-200 text-indigo-700 hover:bg-indigo-50"
                      >
                        <span>Mở gói</span>
                        <ChevronRight className="w-3.5 h-3.5" />
                      </button>
                    ) : (
                      <button
                        type="button"
                        onClick={() => toggleSingleFile(item)}
                        className={`px-3 py-1 text-xs font-medium rounded-md border ${
                          isChecked
                            ? 'bg-indigo-600 text-white border-indigo-600'
                            : 'bg-white text-gray-700 border-gray-300 hover:bg-gray-50'
                        }`}
                      >
                        {isChecked ? 'Đã chọn' : 'Chọn'}
                      </button>
                    )
                  )}
                </div>
              );
            })
          )}
        </div>

        <div className="px-5 py-3.5 border-t bg-gray-50 flex items-center justify-between">
          <span className="text-xs text-gray-600">Đã chọn: {selected.size} nguồn</span>
          <div className="flex items-center gap-2">
            <button
              type="button"
              onClick={onClose}
              className="px-3.5 py-1.5 text-sm rounded-lg border bg-white text-gray-700 hover:bg-gray-100"
            >
              Hủy
            </button>
            <button
              type="button"
              disabled={selected.size === 0 || submitting}
              onClick={() => void handleConfirm()}
              className="px-4 py-1.5 text-sm font-medium rounded-lg bg-indigo-600 text-white hover:bg-indigo-700 disabled:opacity-50"
            >
              {submitting ? 'Đang gắn...' : 'Gắn vào Notebook'}
            </button>
          </div>
        </div>
      </div>
    </div>
  );
};
