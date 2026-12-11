import React, { useEffect, useMemo, useRef, useState } from 'react';
import { ArrowLeft, Download, RefreshCw } from 'lucide-react';
import { driveApi, ArchiveMember, detectFileType, formatBytes } from '../api/driveApi';
import { DriveItem } from '../types';
import { BreadcrumbItem, FolderDto } from '../types/folder.types';
import { DriveView } from '../views/DriveView';
import { FolderBreadcrumb } from './FolderBreadcrumb';
import { useArchiveUpload } from './useArchiveUpload';

interface ArchiveBrowserProps {
  file: DriveItem;
  onClose: () => void;
  onDownloadPackage: () => void | Promise<void>;
  rootLabel?: string;
  parentBreadcrumb?: BreadcrumbItem[];
  onNavigateParent?: (id: string | null) => void;
  onPackageUpdated?: () => void;
}

// Collapse only a proven duplicate selected root, never a sole arbitrary subfolder.
export function archiveRootPath(file: Pick<DriveItem, 'name' | 'archiveKind'>, members: ArchiveMember[]): string {
  const roots = members.filter(m => m.parentPath === '');
  return file.archiveKind === 'folder' && roots.length === 1 && roots[0].isDirectory
    && (roots[0].name === file.name || roots[0].name === file.name.replace(/\.zip$/i, '')) ? roots[0].path : '';
}

const noop = () => {};

export const ArchiveBrowser: React.FC<ArchiveBrowserProps> = ({ file, onClose, onDownloadPackage,
  rootLabel = 'Tài liệu của tôi', parentBreadcrumb = [], onNavigateParent, onPackageUpdated }) => {
  const [loaded, setLoaded] = useState<{ id: string; members: ArchiveMember[]; error: string; loading: boolean } | null>(null);
  const requestedId = useRef(file.id);
  const [path, setPath] = useState('');
  const [search, setSearch] = useState('');
  const [refresh, setRefresh] = useState(0);
  const [actionError, setActionError] = useState('');
  const [downloading, setDownloading] = useState(false);
  const uploads = useArchiveUpload(file.id, path, refresh, () => { setRefresh(n => n + 1); onPackageUpdated?.(); });
  useEffect(() => {
    let active = true;
    if (requestedId.current !== file.id) { setPath(''); setSearch(''); requestedId.current = file.id; }
    setLoaded(previous => ({ id: file.id, members: previous?.id === file.id ? previous.members : [], error: '', loading: true }));
    setActionError(''); setDownloading(false);
    driveApi.getArchiveTree(file.id).then(members => {
      if (!active) return;
      setLoaded({ id: file.id, members, error: '', loading: false });
      const root = archiveRootPath(file, members);
      setPath(previous => previous === root || members.some(m => m.isDirectory && m.path === previous
        && (!root || previous.startsWith(root + '/'))) ? previous : root);
    }).catch(error => {
      if (active) setLoaded(previous => ({ id: file.id, members: previous?.id === file.id ? previous.members : [],
        error: error instanceof Error ? error.message : 'Không thể đọc thư mục.', loading: false }));
    });
    return () => { active = false; };
  }, [file.id, refresh]);
  const current = loaded?.id === file.id ? loaded : null;
  const members = current && !current.loading && !current.error ? current.members : [];
  const base = archiveRootPath(file, current?.members ?? []);
  const children = useMemo(() => {
    const indexed = new Map<string, ArchiveMember[]>();
    for (const member of members) {
      const rows = indexed.get(member.parentPath) ?? [];
      rows.push(member); indexed.set(member.parentPath, rows);
    }
    return indexed;
  }, [members]);
  const navigate = (next: string | null) => {
    const target = next ?? base;
    if (target === base || members.some(m => m.isDirectory && m.path === target)) {
      setPath(target); setSearch(''); setActionError('');
    }
  };
  const visible = children.get(path) ?? [];
  const folders: FolderDto[] = visible.filter(m => m.isDirectory).map(m => ({
    id: m.path, name: m.name, parentFolderId: path || null, createdAt: '', driveKind: 'Personal', driveOwnerId: '',
  }));
  const files: DriveItem[] = visible.filter(m => !m.isDirectory).map(m => {
    const detected = detectFileType(m.name);
    return { id: `archive-member:${m.id}`, name: m.name, type: 'file', archiveKind: 'file', fileType: detected.type,
      extension: detected.ext, size: m.sizeBytes, sizeFormatted: formatBytes(m.sizeBytes), parentId: path || null,
      createdAt: '', updatedAt: '', owner: file.owner, starred: false, trashed: false, tags: [], sharedWith: [] };
  });
  const relative = base && path.startsWith(base + '/') ? path.slice(base.length + 1) : path === base ? '' : path;
  const parts = relative ? relative.split('/') : [];
  const crumbs: BreadcrumbItem[] = [
    ...parentBreadcrumb.map(crumb => ({ ...crumb, id: `parent:${crumb.id}` })),
    { id: `archive:${base}`, name: file.name },
    ...parts.map((name, index) => ({ name, id: `archive:${[base, ...parts.slice(0, index + 1)].filter(Boolean).join('/')}` })),
  ];
  const breadcrumb = <FolderBreadcrumb rootLabel={rootLabel} breadcrumb={crumbs} onNavigate={id => {
    if (id?.startsWith('archive:')) navigate(id.slice('archive:'.length));
    else { onClose(); onNavigateParent?.(id?.startsWith('parent:') ? id.slice('parent:'.length) : null); }
  }} />;
  const downloadMember = async (item: DriveItem) => {
    const member = visible.find(m => !m.isDirectory && `archive-member:${m.id}` === item.id);
    if (!member || downloading) return;
    setDownloading(true); setActionError('');
    try { await driveApi.downloadArchiveMember(file.id, member.id, member.name); }
    catch (error) { setActionError(error instanceof Error ? error.message : 'Không thể tải tệp.'); }
    finally { setDownloading(false); }
  };
  return <section aria-label={`Nội dung thư mục ${file.name}`} className="space-y-4">
    <div className="flex flex-wrap items-center justify-between gap-3">
      <button type="button" onClick={onClose} className="inline-flex items-center gap-2 text-xs font-semibold text-slate-600 hover:text-blue-600">
        <ArrowLeft className="w-4 h-4" />Quay lại thư mục chứa
      </button>
      <div className="flex items-center gap-2">
        <button type="button" onClick={() => setRefresh(n => n + 1)} disabled={!current || downloading}
          className="p-2 rounded-lg hover:bg-slate-100 disabled:opacity-40" aria-label="Làm mới thư mục"><RefreshCw className="w-4 h-4" /></button>
        <button type="button" disabled={downloading} onClick={async () => {
          setDownloading(true); setActionError('');
          try { await onDownloadPackage(); }
          catch (error) { setActionError(error instanceof Error ? error.message : 'Không thể tải thư mục.'); }
          finally { setDownloading(false); }
        }} className="inline-flex items-center gap-2 rounded-full bg-blue-600 hover:bg-blue-700 px-4 py-2 text-xs font-semibold text-white disabled:opacity-40">
          <Download className="w-4 h-4" />Tải thư mục về máy
        </button>
      </div>
    </div>
    {actionError && <p role="alert" className="text-sm text-rose-600">{actionError}</p>}
    {uploads.feedback}
    {!current || current.loading ? <div className="space-y-4">{breadcrumb}<p role="status">Đang tải thư mục…</p></div>
      : current.error ? <div className="space-y-4">{breadcrumb}<p role="alert" className="text-sm text-rose-600">{current.error}</p></div> : null}
    <div hidden={!current || current.loading || Boolean(current.error)}>
      <DriveView key={file.id} virtualContents navigationHeader={breadcrumb} items={files} folders={folders}
        virtualUploadActions={uploads.actions} onUploadFile={current?.loading || current?.error ? undefined : uploads.onUploadFile}
        currentUser={{ id: '', fullName: '', email: '' }} currentFolderId={path || null}
        setCurrentFolderId={navigate} onNavigateFolder={navigate} searchQuery={search} onSearchChange={setSearch}
        activeFilter="all" setActiveFilter={noop} onOpenNewFolderModal={noop} onOpenItem={downloadMember}
        onToggleStar={noop} onDeleteFile={noop} onShareItem={noop} onDownloadItem={downloadMember}
        downloadsDisabled={downloading} downloadsDisabledReason="Đang tải tệp, vui lòng đợi." />
    </div>
  </section>;
};

/** Keeps the ordinary explorer mounted so closing restores its folder, filters and view mode. */
export const ArchiveExplorerBoundary: React.FC<Omit<ArchiveBrowserProps, 'file'> & {
  file: DriveItem | null; children: React.ReactNode;
}> = ({ file, children, ...props }) => {
  // Native Back belongs to the containing explorer; don't leave a package covering
  // a normal folder that the host's existing popstate handler has just navigated to.
  useEffect(() => {
    if (!file) return;
    const leave = () => props.onClose();
    window.addEventListener('popstate', leave);
    return () => window.removeEventListener('popstate', leave);
  }, [file?.id, props.onClose]);
  return <>
    <div hidden={Boolean(file)}>{children}</div>
    {file && <ArchiveBrowser key={file.id} file={file} {...props} />}
  </>;
};
