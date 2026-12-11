import React, { createContext, useContext, useState, useEffect, useCallback, ReactNode } from 'react';
import {
  ActiveTab,
  NavItem,
  TenantInfo,
  TenantEvent,
  TenantUser,
} from '@/features/tenants/types';
import { emptyTenantInfo } from '@/features/tenants/api/tenantQueries';
import { useAuth } from '@/context/AuthContext';
import { useAppContext } from '@/context/AppContext';
import { ToastMessage } from '@/types/common.types';
import {
  toggleSuspendTenant,
  createTenantUser,
  createDepartmentAdminApi,
  allocateDepartmentQuotaApi,
  adjustDepartmentQuotaByProviderApi,
  ProviderQuotaTargetPayload,
  getTenantDepartments,
  getTenantUsers,
  getTenantStorageQuota,
  getTenantOverviewSummary,
  getTenantAuditLogs,
  TenantQuotaData,
  exportTenantBackup,
} from '@/features/tenants/api';
import { CreateDepartmentAdminPayload, Department } from '@/features/tenants/types';
import { notificationApi, NotificationDto } from '@/features/notifications';
import { signalRService } from '@/services/signalrService';
import { formatQuotaAuto } from '@/utils/quotaUnitUtils';
import { departmentApi } from '@/features/department-admin/api/departmentApi';

// =========================================================================================
// TENANT ADMIN CONTEXT — DỮ LIỆU NGHIỆP VỤ CỦA TENANT ADMIN PORTAL
// ─────────────────────────────────────────────────────────────────────────────────────────
// Chứa toàn bộ dữ liệu và hành động riêng của TenantAdmin portal:
//   · Thông tin Tenant (quota, phòng ban, nhân viên, events)
//   · Điều hướng tab nội bộ (activeTab)
//   · Modal nội bộ (ImpersonateModal, SubscriptionModal)
//   · Actions nghiệp vụ (tạo DeptAdmin, cấp quota, cập nhật cài đặt...)
//
// Chỉ dùng bên trong TenantPortal và SystemAdminPortal (khi SysAdmin impersonate tenant).
// Các role khác (DepartmentAdmin, User) KHÔNG dùng context này.
//
// Phụ thuộc: AppContext (để gọi addToast, setIsImpersonating, bumpQuotaRefreshVersion)
// =========================================================================================

interface TenantContextType {
  // Navigation & Tabs
  activeNav: NavItem;
  setActiveNav: (nav: NavItem) => void;
  activeTab: ActiveTab;
  setActiveTab: (tab: ActiveTab) => void;
  targetDeptForCreate: string | undefined;
  setTargetDeptForCreate: (dept?: string) => void;

  // Search & Mobile Shell
  searchQuery: string;
  setSearchQuery: (q: string) => void;
  isMobileMenuOpen: boolean;
  setIsMobileMenuOpen: (open: boolean) => void;

  // Notifications & Drawer
  isNotificationOpen: boolean;
  setIsNotificationOpen: (open: boolean) => void;
  notificationCount: number;
  notifications: NotificationDto[];
  notificationsLoading: boolean;
  notificationsHasMore: boolean;
  refreshNotifications: () => Promise<void>;
  loadMoreNotifications: () => Promise<void>;
  markNotificationRead: (id: string) => Promise<void>;
  markAllNotificationsRead: () => Promise<void>;

  // Modals & Impersonation
  isSubscriptionModalOpen: boolean;
  setIsSubscriptionModalOpen: (open: boolean) => void;
  isImpersonateModalOpen: boolean;
  setIsImpersonateModalOpen: (open: boolean) => void;
  isImpersonating: boolean;

  // Real Data
  tenant: TenantInfo;
  events: TenantEvent[];
  users: TenantUser[];
  departments: Department[];
  quotaData: TenantQuotaData | null;
  isLoadingData: boolean;
  isLoadingDepartments: boolean;
  refreshDepartments: () => Promise<void>;
  refreshTenantData: (targetIdOverride?: string) => Promise<void>;
  setCurrentTenantId: (id: string, initialMeta?: Partial<TenantInfo>) => void;

  // Toasts
  toasts: ToastMessage[];
  addToast: (type: 'success' | 'warning' | 'info' | 'error', message: string) => void;
  handleDismissToast: (id: string) => void;

  // Actions
  handleSuspendToggle: () => Promise<void>;
  handleDownloadBackup: () => Promise<void>;
  handleConfirmImpersonate: () => void;
  handleExitImpersonate: () => void;
  handleOpenCreateDepartmentUser: (deptName?: string) => void;
  handleUserCreated: (newUser: TenantUser) => Promise<void>;
  handleCreateDepartmentAdmin: (payload: CreateDepartmentAdminPayload) => Promise<boolean>;
  handleAllocateDepartmentQuota: (
    departmentId: string,
    quotaGBOrBytes: number,
    isBytes?: boolean,
    storageProviderId?: string
  ) => Promise<boolean>;
  handleUpdateTenant: (updated: Partial<TenantInfo>) => Promise<void>;
  handleSelectNav: (nav: NavItem) => void;
}

const TenantContext = createContext<TenantContextType | undefined>(undefined);

function formatTimeAgoVi(dateStr?: string): string {
  if (!dateStr) return 'Vừa xong';
  try {
    const diff = (Date.now() - new Date(dateStr).getTime()) / 1000;
    if (isNaN(diff) || diff < 60) return 'Vừa xong';
    if (diff < 3600) return `${Math.floor(diff / 60)} phút trước`;
    if (diff < 86400) return `${Math.floor(diff / 3600)} giờ trước`;
    const days = Math.floor(diff / 86400);
    if (days < 30) return `${days} ngày trước`;
    return new Date(dateStr).toLocaleDateString('vi-VN');
  } catch {
    return dateStr;
  }
}

export interface TenantAdminContextType {
  // ─────────────────────────────────────────────────────────────
  // [HUB VIEW] Trung tâm điều khiển TenantAdmin
  // Tiêu thụ: TenantHubView.tsx — thẻ tổng quan, recent events
  // ─────────────────────────────────────────────────────────────
  tenant: TenantInfo;
  events: TenantEvent[];
  isLoadingData: boolean;

  // ─────────────────────────────────────────────────────────────
  // [DEPARTMENTS VIEW] Phòng ban & Nhân viên
  // Tiêu thụ: TenantDepartmentsView.tsx, DepartmentCard.tsx
  // ─────────────────────────────────────────────────────────────
  departments: Department[];
  users: TenantUser[];
  isLoadingDepartments: boolean;
  refreshDepartments: () => Promise<void>;

  // ─────────────────────────────────────────────────────────────
  // [QUOTA VIEW] Hạn mức & Duyệt Quota
  // Tiêu thụ: TenantQuotaView.tsx, PendingQuotaTable.tsx, DecideQuotaModal.tsx
  // tenant.allocations — danh sách storage pool: chọn nguồn khi TenantAdmin duyệt request DeptAdmin
  // ─────────────────────────────────────────────────────────────
  quotaData: TenantQuotaData | null;

  // ─────────────────────────────────────────────────────────────
  // [DATA LOADING] Load & refresh toàn bộ dữ liệu Tenant từ API
  // Tiêu thụ: TenantPortal.tsx (gọi khi chuyển tab), SystemAdminPortal.tsx (gọi khi chọn tenant)
  // ─────────────────────────────────────────────────────────────
  refreshTenantData: (targetIdOverride?: string) => Promise<void>;
  setCurrentTenantId: (id: string, initialMeta?: Partial<TenantInfo>) => void;

  // ─────────────────────────────────────────────────────────────
  // [TABS] Điều hướng tab nội bộ bên trong TenantAdmin portal
  // Tiêu thụ: TenantPortal.tsx — activeTab điều khiển Sub-View nào được render
  // ─────────────────────────────────────────────────────────────
  activeTab: ActiveTab;
  setActiveTab: (tab: ActiveTab) => void;
  targetDeptForCreate: string | undefined;
  setTargetDeptForCreate: (dept?: string) => void;

  // ─────────────────────────────────────────────────────────────
  // [MODALS] Modal nội bộ của TenantAdmin portal
  // isSubscriptionModalOpen → SubscriptionModal (quản lý gói cước)
  // isImpersonateModalOpen  → ImpersonateModal (SysAdmin xác nhận đăng nhập ẩn danh)
  // ─────────────────────────────────────────────────────────────
  isSubscriptionModalOpen: boolean;
  setIsSubscriptionModalOpen: (open: boolean) => void;
  isImpersonateModalOpen: boolean;
  setIsImpersonateModalOpen: (open: boolean) => void;

  // ─────────────────────────────────────────────────────────────
  // [ACTIONS] Hành động nghiệp vụ của TenantAdmin
  // ─────────────────────────────────────────────────────────────

  // TenantBanner → nút Khóa/Mở khóa Tenant (chỉ SysAdmin thấy)
  handleSuspendToggle: () => Promise<void>;

  // TenantBanner / TenantHubView → nút Tải xuống bản sao lưu
  handleDownloadBackup: () => Promise<void>;

  // ImpersonateModal → nút Xác nhận đăng nhập ẩn danh (gọi AppContext.setIsImpersonating)
  handleConfirmImpersonate: () => void;

  // TenantDepartmentsView / DepartmentCard → nút "Thêm nhân viên vào phòng này"
  handleOpenCreateDepartmentUser: (deptName?: string) => void;

  // CreateDepartmentUserView → callback sau khi tạo nhân viên thành công
  handleUserCreated: (newUser: TenantUser) => Promise<void>;

  // TenantDepartmentsView → tạo tài khoản Department Admin
  handleCreateDepartmentAdmin: (payload: CreateDepartmentAdminPayload) => Promise<boolean>;

  // DecideQuotaModal / TenantDepartmentsView → cấp quota cho phòng ban
  handleAllocateDepartmentQuota: (
    departmentId: string,
    quotaGBOrBytes: number,
    isBytes?: boolean,
    storageProviderId?: string
  ) => Promise<boolean>;

  // AllocateDepartmentQuotaModal (tab Theo nguồn) → điều chỉnh quota từng provider
  handleAdjustDepartmentQuotaByProvider: (departmentId: string, items: ProviderQuotaTargetPayload[]) => Promise<boolean>;

}

const TenantAdminContext = createContext<TenantAdminContextType | undefined>(undefined);

export const TenantAdminProvider: React.FC<{ children: ReactNode }> = ({ children }) => {
  const { user: authUser } = useAuth();
  const { addToast, setIsImpersonating, bumpQuotaRefreshVersion } = useAppContext();

  // ── TENANT DATA ──────────────────────────────────────────────
  const [tenant, setTenant] = useState<TenantInfo>(() => ({
    ...emptyTenantInfo,
    id: authUser?.tenantId || '',
    name: authUser?.tenantName || '',
    contactEmail: authUser?.email || '',
  }));

  useEffect(() => {
    if (authUser?.tenantId) {
      setTenant((prev) => ({
        ...prev,
        id: authUser.tenantId!,
        name: authUser.tenantName || prev.name,
        contactEmail: authUser.email || prev.contactEmail,
      }));
    }
  }, [authUser?.tenantId, authUser?.tenantName, authUser?.email]);

  const [events, setEvents] = useState<TenantEvent[]>([]);
  const [users, setUsers] = useState<TenantUser[]>([]);
  const [departments, setDepartments] = useState<Department[]>([]);
  const [quotaData, setQuotaData] = useState<TenantQuotaData | null>(null);
  const [isLoadingData, setIsLoadingData] = useState(false);
  const [isLoadingDepartments, setIsLoadingDepartments] = useState(false);

  // Auto-fetch departments nhẹ lúc mount (không block UI)
  useEffect(() => {
    const tid = authUser?.tenantId || tenant.id;
    if (tid && departments.length === 0) {
      getTenantDepartments(tid)
        .then((depts) => {
          if (Array.isArray(depts) && depts.length > 0) setDepartments(depts);
        })
        .catch((err) => {
          console.warn('[TenantAdminContext] Auto-fetch departments error:', err);
        });
    }
  }, [authUser?.tenantId, tenant.id, departments.length]);

  // ── TABS & MODALS ────────────────────────────────────────────
  const [activeTab, setActiveTab] = useState<ActiveTab>(
    authUser?.role === 'TenantAdmin' ? 'hub' : 'overview'
  );
  const [targetDeptForCreate, setTargetDeptForCreate] = useState<string | undefined>(undefined);
  const [isSubscriptionModalOpen, setIsSubscriptionModalOpen] = useState(false);
  const [isImpersonateModalOpen, setIsImpersonateModalOpen] = useState(false);

  // ── REFRESH TENANT DATA ──────────────────────────────────────
  const refreshTenantData = useCallback(async (targetIdOverride?: string) => {
    const targetId = targetIdOverride || authUser?.tenantId || tenant.id;
    if (!targetId) return;

    setIsLoadingData(true);
    setIsLoadingDepartments(true);

    try {
      // 1. Fetch single composite Overview Summary BFF API
      // Tiêu thụ: TenantHubView (tổng quan), TenantQuotaView (quota + allocations),
      //           TenantDepartmentsView (phòng ban), DecideQuotaModal (tenant.allocations)
      const summary = await getTenantOverviewSummary(targetId);

      if (summary) {
        setQuotaData({
          tenantId: summary.tenantId,
          tenantName: summary.tenantName,
          tenantCode: summary.tenantCode,
          isActive: summary.isActive,
          storageProviderId: summary.storageProviderId,
          storageProviderName: summary.storageProviderName,
          storageQuotaBytes: summary.storageQuotaBytes,
          storageUsedBytes: summary.unallocatedBytes,
          allocatedToDepartmentsBytes: summary.allocatedToDepartmentsBytes,
          unallocatedBytes: summary.unallocatedBytes,
          actualStorageUsedBytes: summary.actualStorageUsedBytes,
          availableBytes: summary.availableBytes,
          usagePercentage: summary.usagePercentage,
          allocations: summary.allocations,
        });

        const qBytes = summary.storageQuotaBytes;
        const effectiveAllocatedBytes = summary.allocatedToDepartmentsBytes;
        const availBytes = summary.availableBytes;
        const usagePct = summary.usagePercentage;
        const allocatedTB = Number((qBytes / (1024 ** 4)).toFixed(3));
        const usedTB = Number((effectiveAllocatedBytes / (1024 ** 4)).toFixed(3));

        setTenant((prev) => ({
          ...prev,
          id: targetId,
          name: summary.tenantName || prev.name,
          usersCount: summary.usersCount,
          departmentsCount: summary.departmentsCount,
          totalFilesCount: summary.totalFilesCount,
          fileCategories: summary.fileCategories,
          diskAllocatedTB: allocatedTB > 0 ? allocatedTB : prev.diskAllocatedTB,
          diskUsedTB: usedTB > 0 ? usedTB : prev.diskUsedTB,
          storageQuotaBytes: qBytes,
          storageUsedBytes: summary.actualStorageUsedBytes,
          allocatedToDepartmentsBytes: effectiveAllocatedBytes,
          unallocatedBytes: summary.unallocatedBytes,
          availableBytes: availBytes,
          storageProviderName: summary.storageProviderName,
          usagePercentage: usagePct,
          allocations: summary.allocations,
        }));
      }

      // 2. Fetch Departments, Users, Audit Logs song song
      // Tiêu thụ: TenantDepartmentsView, StaffManagementView, TenantActivityView
      const [quotaFallbackRes, deptsRes, usersRes, logsRes] = await Promise.allSettled([
        summary ? Promise.resolve(null) : getTenantStorageQuota(targetId),
        getTenantDepartments(targetId),
        getTenantUsers(targetId),
        getTenantAuditLogs(targetId, 1, 6, undefined, undefined, undefined, true),
      ]);

      if (!summary && quotaFallbackRes.status === 'fulfilled' && quotaFallbackRes.value) {
        setQuotaData(quotaFallbackRes.value);
      }

      let loadedDepts: Department[] = [];
      if (deptsRes.status === 'fulfilled') {
        loadedDepts = deptsRes.value;
        setDepartments(loadedDepts);
      }

      let loadedUsers: TenantUser[] = [];
      if (usersRes.status === 'fulfilled') {
        loadedUsers = usersRes.value;
        setUsers(loadedUsers);
      }

      // Events cho TenantHubView — activity trail gần đây
      if (logsRes.status === 'fulfilled' && logsRes.value) {
        const rawLogs = (logsRes.value as any)?.items || (Array.isArray(logsRes.value) ? logsRes.value : []);
        const filteredLogs = Array.isArray(rawLogs)
          ? rawLogs.filter((log: any) => {
              const act = (log.action || '').toLowerCase();
              return act !== 'upload' && !act.includes('upload');
            })
          : [];

        if (filteredLogs.length > 0) {
          const mappedEvents: TenantEvent[] = filteredLogs.map((log: any) => ({
            id: log.id || `evt-${Date.now()}-${Math.random()}`,
            text: log.details || `${log.actor || 'Hệ thống'}: ${log.action}`,
            timeAgo: formatTimeAgoVi(log.timestamp),
            timestamp: log.timestamp
              ? new Date(log.timestamp).toLocaleTimeString([], { hour: '2-digit', minute: '2-digit' })
              : '',
            type: (log.action || '').toLowerCase().includes('user')
              ? 'user'
              : (log.action || '').toLowerCase().includes('quota')
              ? 'storage'
              : 'system',
          }));
          setEvents(mappedEvents);
        } else {
          setEvents([]);
        }
      } else {
        setEvents([]);
      }

      // Sync headcount từ danh sách users thực
      if (loadedDepts.length > 0 && loadedUsers.length > 0) {
        const syncedDepts = loadedDepts.map((d) => {
          const matchCount = loadedUsers.filter((u) => u.department === d.name).length;
          return { ...d, headCount: matchCount > 0 ? matchCount : d.headCount };
        });
        setDepartments(syncedDepts);
      }

      // Fallback khi overview summary null: tính toán từ các endpoint riêng lẻ
      if (!summary) {
        const loadedQuota = quotaFallbackRes.status === 'fulfilled' ? quotaFallbackRes.value : null;
        setTenant((prev) => {
          const qBytes = loadedQuota?.storageQuotaBytes ?? prev.storageQuotaBytes ?? 0;
          const uBytes = loadedQuota?.storageUsedBytes ?? prev.storageUsedBytes ?? 0;
          const allocDeptsBytes =
            loadedQuota?.allocatedToDepartmentsBytes ??
            loadedDepts.reduce(
              (acc, d) => acc + (d.storageQuotaBytes ?? (d.allocatedStorageGB || 0) * (1024 ** 3)),
              0
            );
          const effectiveAllocatedBytes = Math.max(allocDeptsBytes, uBytes);
          const availBytes = Math.max(0, qBytes - effectiveAllocatedBytes);
          const usagePct = qBytes > 0 ? Math.round((effectiveAllocatedBytes / qBytes) * 100) : 0;
          const allocatedTB = Number((qBytes / (1024 ** 4)).toFixed(3));
          const usedTB = Number((effectiveAllocatedBytes / (1024 ** 4)).toFixed(3));

          return {
            ...prev,
            id: targetId,
            name: loadedQuota?.tenantName || prev.name,
            usersCount: loadedUsers.length,
            departmentsCount: loadedDepts.length,
            diskAllocatedTB: allocatedTB > 0 ? allocatedTB : prev.diskAllocatedTB,
            diskUsedTB: usedTB > 0 ? usedTB : prev.diskUsedTB,
            storageQuotaBytes: qBytes,
            storageUsedBytes: uBytes,
            allocatedToDepartmentsBytes: effectiveAllocatedBytes,
            unallocatedBytes: availBytes,
            availableBytes: availBytes,
            storageProviderName: loadedQuota?.storageProviderName,
            usagePercentage: usagePct,
            allocations: loadedQuota?.allocations,
          };
        });
      }
    } catch (err) {
      console.error('[TenantAdminContext] Error refreshing tenant data:', err);
    } finally {
      setIsLoadingData(false);
      setIsLoadingDepartments(false);
    }
  }, [authUser?.tenantId, tenant.id]);

  const refreshDepartments = async () => {
    setIsLoadingDepartments(true);
    try {
      const depts = await getTenantDepartments(tenant.id);
      setDepartments(depts);
    } finally {
      setIsLoadingDepartments(false);
    }
  };

  const setCurrentTenantId = useCallback((id: string, initialMeta?: Partial<TenantInfo>) => {
    setTenant((prev) => ({ ...prev, ...(initialMeta ?? {}), id }));
    refreshTenantData(id);
  }, [refreshTenantData]);

  // Initial load khi tenantId có từ AuthUser (TenantAdmin tự đăng nhập)
  useEffect(() => {
    const isRegularUser = authUser?.role === 'User' || authUser?.role === 'Employee';
    if (!isRegularUser) {
      if (authUser?.tenantId && authUser.tenantId !== tenant.id) {
        setCurrentTenantId(authUser.tenantId);
      } else if (authUser?.tenantId) {
        refreshTenantData(authUser.tenantId);
      }
    }
  }, [authUser?.tenantId, authUser?.role, setCurrentTenantId, refreshTenantData]);

  // ── ACTIONS ──────────────────────────────────────────────────

  const handleSuspendToggle = async () => {
    const newStatus = await toggleSuspendTenant(tenant.id, tenant.status);
    setTenant((prev) => ({ ...prev, status: newStatus }));
    addToast(
      newStatus === 'ACTIVE' ? 'success' : 'warning',
      `Tenant ${tenant.name} has been ${newStatus.toLowerCase()}.`
    );
    setEvents((prev) => [
      {
        id: `evt-${Date.now()}`,
        text: `Tenant status changed to ${newStatus}`,
        timeAgo: 'Just now',
        timestamp: new Date().toLocaleTimeString([], { hour: '2-digit', minute: '2-digit' }),
        type: 'system',
      },
      ...prev,
    ]);
  };

  const handleDownloadBackup = async () => {
    addToast('info', `Preparing database backup export for ${tenant.name}...`);
    const result = await exportTenantBackup(tenant.id);
    setTimeout(() => {
      addToast('success', `Database backup ready: ${result.filename} (1.2 GB)`);
    }, 1200);
  };

  // Gọi AppContext.setIsImpersonating để banner vàng hiện ra trong MainLayout
  const handleConfirmImpersonate = () => {
    setIsImpersonating(true);
    addToast('success', `Active session switched: Impersonating ${tenant.contactEmail}`);
  };

  const handleOpenCreateDepartmentUser = (deptName?: string) => {
    setTargetDeptForCreate(deptName);
    setActiveTab('create-department-user');
  };

  const handleUserCreated = async (newUser: TenantUser) => {
    const created = await createTenantUser(tenant.id, {
      name: newUser.name,
      email: newUser.email,
      department: newUser.department,
      role: newUser.role,
    });
    setUsers((prev) => [created, ...prev]);
    setTenant((prev) => ({ ...prev, usersCount: prev.usersCount + 1 }));
    setEvents((prev) => [
      {
        id: `evt-${Date.now()}`,
        text: `User ${created.name} added to ${created.department} department`,
        timeAgo: 'Just now',
        timestamp: new Date().toLocaleTimeString([], { hour: '2-digit', minute: '2-digit' }),
        type: 'user',
      },
      ...prev,
    ]);
    addToast('success', `Đã tạo tài khoản thành công cho ${created.name} thuộc phòng ban ${created.department}!`);
    setActiveTab('departments');
  };

  const handleCreateDepartmentAdmin = async (payload: CreateDepartmentAdminPayload): Promise<boolean> => {
    try {
      // additionalAllocations được xử lý trong backend (CreateDepartmentAdminCommand).
      const createdAdmin = await createDepartmentAdminApi(tenant.id, payload);

      setUsers((prev) => [createdAdmin, ...prev]);

      if (payload.departmentId) {
        setDepartments((prev) =>
          prev.map((dept) => {
            if (dept.id === payload.departmentId || dept.name === payload.departmentId) {
              return { ...dept, lead: createdAdmin.name, adminEmail: createdAdmin.email, headCount: dept.headCount + 1 };
            }
            return dept;
          })
        );
      }

      setTenant((prev) => ({ ...prev, usersCount: prev.usersCount + 1 }));

      const deptLabel = payload.departmentId ? `phòng ban ${createdAdmin.department}` : 'Tenant (Chưa gán phòng ban)';
      setEvents((prev) => [
        {
          id: `evt-${Date.now()}`,
          text: `Department Admin ${createdAdmin.name} (${createdAdmin.email}) được tạo cho ${deptLabel}`,
          timeAgo: 'Just now',
          timestamp: new Date().toLocaleTimeString([], { hour: '2-digit', minute: '2-digit' }),
          type: 'user',
        },
        ...prev,
      ]);

      addToast('success', `Đã gửi thư mời kích hoạt tài khoản Department Admin cho ${createdAdmin.name} qua email thành công!`);
      setActiveTab('departments');
      return true;
    } catch (err: any) {
      addToast('error', err.message || 'Lỗi khi tạo Department Admin');
      return false;
    }
  };

  const handleAllocateDepartmentQuota = async (
    departmentId: string,
    quotaGBOrBytes: number,
    isBytes = false,
    storageProviderId?: string
  ): Promise<boolean> => {
    try {
      const quotaBytes = isBytes ? Math.round(quotaGBOrBytes) : Math.round(quotaGBOrBytes * 1024 * 1024 * 1024);
      const updatedQuota = await allocateDepartmentQuotaApi(tenant.id, departmentId, quotaBytes, storageProviderId);

      const displayGB = Number((quotaBytes / (1024 ** 3)).toFixed(1));
      const updatedAllocations = Array.isArray(updatedQuota?.allocations)
        ? updatedQuota.allocations.map((a: any) => ({
            allocationId: a.allocationId || a.id,
            storageProviderId: a.storageProviderId,
            storageProviderName: a.storageProviderName || 'Cloud Storage',
            storageProviderType: a.storageProviderType ?? 0,
            grantedBytes: Number(a.grantedBytes || 0),
            allocatedToChildrenBytes: Number(a.allocatedToChildrenBytes || 0),
            usedBytes: Number(a.usedBytes || 0),
            createdAt: a.createdAt,
          }))
        : undefined;

      setDepartments((prev) =>
        prev.map((d) =>
          d.id === departmentId
            ? {
                ...d,
                allocatedStorageGB: displayGB,
                storageQuotaBytes: quotaBytes,
                ...(updatedAllocations !== undefined ? { allocations: updatedAllocations } : {}),
              }
            : d
        )
      );

      const targetDept = departments.find((d) => d.id === departmentId);
      const deptName = targetDept?.name || 'Phòng ban';

      const formattedQuota = formatQuotaAuto(quotaBytes);
      addToast('success', `Đã cập nhật Quota lưu trữ cho phòng ban ${deptName}: ${formattedQuota} thành công!`);
      bumpQuotaRefreshVersion();

      setEvents((prev) => [
        {
          id: `evt-${Date.now()}`,
          text: `Điều chỉnh hạn mức lưu trữ phòng ban ${deptName} thành ${formattedQuota}`,
          timeAgo: 'Just now',
          timestamp: new Date().toLocaleTimeString([], { hour: '2-digit', minute: '2-digit' }),
          type: 'storage',
        },
        ...prev,
      ]);

      await refreshTenantData(tenant.id);
      return true;
    } catch (err: any) {
      console.error('[TenantAdminContext] Lỗi khi cấp Quota cho phòng ban:', err);
      const errMsg = err?.response?.data?.message || err?.response?.data?.error || err?.message || 'Không thể cập nhật Quota phòng ban.';
      addToast('error', errMsg);
      return false;
    }
  };

  const handleAdjustDepartmentQuotaByProvider = async (
    departmentId: string,
    items: ProviderQuotaTargetPayload[]
  ): Promise<boolean> => {
    try {
      await adjustDepartmentQuotaByProviderApi(tenant.id, departmentId, items);

      const targetDept = departments.find((d) => d.id === departmentId);
      const deptName = targetDept?.name || 'Phòng ban';

      addToast('success', `Đã cập nhật hạn mức theo nguồn lưu trữ cho phòng ban ${deptName}!`);
      await refreshDepartments();
      await refreshTenantData(tenant.id);
      bumpQuotaRefreshVersion();

      setEvents((prev) => [
        {
          id: `evt-${Date.now()}`,
          text: `Điều chỉnh hạn mức theo nguồn lưu trữ cho phòng ban ${deptName}`,
          timeAgo: 'Just now',
          timestamp: new Date().toLocaleTimeString([], { hour: '2-digit', minute: '2-digit' }),
          type: 'storage',
        },
        ...prev,
      ]);
      return true;
    } catch (err: any) {
      console.error('[TenantAdminContext] Lỗi khi điều chỉnh quota theo provider:', err);
      const errMsg = err?.response?.data?.message || err?.message || 'Không thể cập nhật hạn mức theo nguồn lưu trữ.';
      addToast('error', errMsg);
      return false;
    }
  };

  return (
    <TenantAdminContext.Provider
      value={{
        // Tenant data
        tenant,
        events,
        users,
        departments,
        quotaData,
        isLoadingData,
        isLoadingDepartments,
        refreshDepartments,
        refreshTenantData,
        setCurrentTenantId,
        // Tabs & Modals
        activeTab,
        setActiveTab,
        targetDeptForCreate,
        setTargetDeptForCreate,
        isSubscriptionModalOpen,
        setIsSubscriptionModalOpen,
        isImpersonateModalOpen,
        setIsImpersonateModalOpen,
        // Actions
        handleSuspendToggle,
        handleDownloadBackup,
        handleConfirmImpersonate,
        handleOpenCreateDepartmentUser,
        handleUserCreated,
        handleCreateDepartmentAdmin,
        handleAllocateDepartmentQuota,
        handleAdjustDepartmentQuotaByProvider,
      }}
    >
      {children}
    </TenantAdminContext.Provider>
  );
};

export const useTenantAdminContext = () => {
  const context = useContext(TenantAdminContext);
  if (!context) {
    throw new Error('useTenantAdminContext must be used within a TenantAdminProvider');
  }
  return context;
};

/** Hook an toàn — trả về undefined khi dùng ngoài TenantAdminProvider */
export const useOptionalTenantAdminContext = () => useContext(TenantAdminContext);
