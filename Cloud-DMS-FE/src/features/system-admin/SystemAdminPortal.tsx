import React, { useState, useEffect, useCallback } from 'react';
import { useAppContext } from '@/context/AppContext';
import {
  SystemTenant,
  SystemActivityItem,
  StorageProviderItem,
  AuditLogEntry,
  PlanType,
  CreateSystemTenantPayload,
} from './types';
import {
  getSystemTenantsApi,
  getSystemTenantsListApi,
  getSystemActivitiesApi,
  getStorageProvidersApi,
  getAuditLogsApi
} from './api/systemAdminQueries';
import {
  createSystemTenantApi,
  toggleTenantStatusApi,
  changeTenantPlanApi,
} from './api/systemAdminCommands';
import {
  DashboardView,
  TenantManagementView,
  StorageProvidersView,
  AuditLogsView,
  AdminHubView,
  QuotaRequestsView
} from './views';
import {
  CreateTenantModal,
  TenantDetailsModal
} from './components';
import { ArrowLeft } from 'lucide-react';

// =========================================================================================
// SYSTEM ADMIN PORTAL (MÀN HÌNH ĐIỀU HÀNH DÀNH CHO ADMIN TOÀN HỆ THỐNG)
// -----------------------------------------------------------------------------------------
// Mental Model cho BE Developer:
// - Component này đóng vai trò như một "Master Controller" kết hợp "View Router" ở tầng FE.
// - Nó quản lý State (Bộ nhớ đệm DTO/ViewModel), kết nối Global State (Context),
//   và kích hoạt các Service API (Queries/Commands) để render ra các Sub-View tương ứng.
// =========================================================================================

export const SystemAdminPortal: React.FC = () => {
  // ---------------------------------------------------------------------------------------
  // 1. GLOBAL STATE — Layout shell từ AppContext
  // - activeNav: Tab Sidebar đang chọn (ví dụ: 'dashboard', 'tenants', ...)
  // - setActiveNav: Chuyển tab khi click menu hoặc điều hướng programmatic
  // - searchQuery: Từ khóa tìm kiếm từ ô tìm kiếm trong TopHeader
  // - addToast: Hiện Pop-up thông báo (Success/Error) qua ToastContainer trong MainLayout
  // ---------------------------------------------------------------------------------------
  const {
    activeNav,
    setActiveNav,
    searchQuery,
    addToast,
  } = useAppContext();

  // ---------------------------------------------------------------------------------------
  // 2. LOCAL STATE / VIEWMODEL CACHE
  // ---------------------------------------------------------------------------------------
  // Dữ liệu danh sách Tổ chức (Tenants) & Phân trang trực tiếp từ GET /api/admin/tenants
  const [tenants, setTenants] = useState<SystemTenant[]>([]);
  const [currentPage, setCurrentPage] = useState(1);
  const [totalPages, setTotalPages] = useState(1);
  const [totalCount, setTotalCount] = useState(0);
  const [isLoadingTenants, setIsLoadingTenants] = useState(false);

  // Dữ liệu cho các phần khác (Nhật ký hoạt động, Cấu hình Storage, Audit Logs)
  const [activities, setActivities] = useState<SystemActivityItem[]>([]);
  const [providers, setProviders] = useState<StorageProviderItem[]>([]);
  const [auditLogs, setAuditLogs] = useState<AuditLogEntry[]>([]);
  const [isLoadingAuditLogs, setIsLoadingAuditLogs] = useState(false);
  const [auditLogsError, setAuditLogsError] = useState<string | null>(null);

  // State quản lý Trạng thái bật/tắt của các Dialog / Pop-up (Modals)
  const [isCreateModalOpen, setIsCreateModalOpen] = useState(false);
  const [selectedQuickTenant, setSelectedQuickTenant] = useState<SystemTenant | null>(null);

  // ---------------------------------------------------------------------------------------
  // 3. API SERVICE METHODS
  // ---------------------------------------------------------------------------------------

  // [Query API] Lấy danh sách Tổ chức (Tenants) với Phân trang, Tìm kiếm & Lọc trạng thái
  // URL Backend: GET /api/admin/tenants?pageNumber=...&pageSize=10&searchTerm=...
  const fetchTenants = useCallback(async (page: number, search: string, throwOnError = false) => {
    setIsLoadingTenants(true);
    try {
      const result = await getSystemTenantsApi({
        pageNumber: page,
        pageSize: 10,
        searchTerm: search,
      }, throwOnError);
      setTenants(result.items);
      setCurrentPage(result.pageNumber);
      setTotalPages(result.totalPages);
      setTotalCount(result.totalCount);
    } catch (err: any) {
      console.error('Error fetching system tenants:', err);
      if (throwOnError) throw err;
    } finally {
      setIsLoadingTenants(false);
    }
  }, []);

  // ---------------------------------------------------------------------------------------
  // 4. SIDE-EFFECT CONTROLLER
  // ---------------------------------------------------------------------------------------

  // Trigger 1: Khi người dùng đang ở Tab 'tenants' HOẶC đổi trang HOẶC gõ Search
  useEffect(() => {
    if (activeNav === 'tenants') {
      fetchTenants(currentPage, searchQuery);
    }
  }, [activeNav, fetchTenants, currentPage, searchQuery]);

  // [Query API] Tải danh sách nhà cung cấp lưu trữ (S3, Azure, Google Drive, Local, MinIO)
  const refreshProviders = useCallback(async () => {
    try {
      const pList = await getStorageProvidersApi();
      setProviders(pList);
    } catch (err) {
      console.error('Failed to load storage providers:', err);
    }
  }, []);

  // [Query API] Tải toàn bộ dữ liệu thống kê cho Dashboard View (Gộp 4 API bằng Promise.all)
  const loadDashboardData = useCallback(async (throwOnError = false) => {
    try {
      const [tList, aList, pList, lList] = await Promise.all([
        getSystemTenantsListApi(undefined, throwOnError),
        getSystemActivitiesApi(),
        getStorageProvidersApi(throwOnError),
        getAuditLogsApi().catch(() => []),
      ]);
      setTenants(tList);
      setActivities(aList);
      setProviders(pList);
      setAuditLogs(lList);
    } catch (err) {
      console.error('Failed to load dashboard data:', err);
      if (throwOnError) throw err;
    }
  }, []);

  // [Query API] Tải danh sách nhật ký kiểm toán hệ thống từ backend
  const fetchAuditLogs = useCallback(async () => {
    setIsLoadingAuditLogs(true);
    setAuditLogsError(null);
    try {
      const logs = await getAuditLogsApi(1, 100);
      setAuditLogs(logs);
    } catch (err: any) {
      const msg = err.message || 'Không thể tải nhật ký kiểm toán hệ thống.';
      setAuditLogsError(msg);
      setAuditLogs([]);
    } finally {
      setIsLoadingAuditLogs(false);
    }
  }, []);

  // Trigger 2: Chỉ khi bấm vào Tab 'dashboard' thì mới kích hoạt nạp thống kê
  useEffect(() => {
    if (activeNav === 'dashboard') {
      loadDashboardData();
    }
  }, [activeNav, loadDashboardData]);

  // Trigger 3: Chỉ khi bấm vào Tab 'storage-providers' thì mới fetch danh sách Provider
  useEffect(() => {
    if (activeNav === 'storage-providers') {
      refreshProviders();
    }
  }, [activeNav, refreshProviders]);

  // Trigger 4: Chỉ khi bấm vào Tab 'audit-logs' thì mới fetch lịch sử kiểm toán hệ thống
  useEffect(() => {
    if (activeNav === 'audit-logs') {
      fetchAuditLogs();
    }
  }, [activeNav, fetchAuditLogs]);

  // Trigger 5: Tự động nạp Storage Providers khi mở CreateTenantModal nếu chưa có
  useEffect(() => {
    if (isCreateModalOpen && providers.length === 0) {
      refreshProviders();
    }
  }, [isCreateModalOpen, providers.length, refreshProviders]);

  // ---------------------------------------------------------------------------------------
  // 5. COMMAND HANDLERS
  // ---------------------------------------------------------------------------------------

  // [POST API] Tạo Doanh nghiệp (Tenant) mới -> POST /api/admin/tenants
  // additionalAllocations được gửi cùng payload chính, backend xử lý toàn bộ trong CreateTenantAdminCommand.
  const handleCreateTenant = async (payload: CreateSystemTenantPayload) => {
    try {
      const newTenant = await createSystemTenantApi(payload);

      addToast('success', `Đã tạo thành công tổ chức ${newTenant.name || payload.name}!`);

      // Ghi log hoạt động phía client để hiển thị tức thời (Optimistic UI Update)
      const newActivity: SystemActivityItem = {
        id: `act-${Date.now()}`,
        title: `Tổ chức ${newTenant.name || payload.name} đã được khởi tạo`,
        timeAgo: 'Vừa xong',
        actor: 'System Admin',
        type: 'upgrade',
      };
      setActivities((prev) => [newActivity, ...prev]);

      // Tải lại trang 1 để thấy bản ghi vừa tạo
      fetchTenants(1, '');
    } catch (err: any) {
      addToast('error', err.message || 'Lỗi khi tạo tổ chức.');
      throw err;
    }
  };

  // =======================================================================================
  // 6. JSX RENDER (Tương đương View Engine / Switch-Case điều hướng màn hình con)
  // - FE ở đây là SPA (Single Page Application): Không reload lại toàn bộ trang web
  //   mà dựa vào biến `activeNav` để quyết định Component (Sub-view) nào được hiển thị ra DOM.
  // - Props truyền vào các component con giống như truyền ViewModel và Action Delegate/Callback trong C#.
  // =======================================================================================
  return (
    <div className="system-admin-portal">
      {/* --------------------------------------------------------------------------------- */}
      {/* THANH ĐIỀU HƯỚNG QUAY LẠI HUB (Google Drive Breadcrumb style)                    */}
      {/* --------------------------------------------------------------------------------- */}
      {activeNav !== 'hub' && (
        <div className="mb-4 flex items-center justify-between">
          <button
            onClick={() => setActiveNav('hub')}
            className="inline-flex items-center gap-2 px-3.5 py-1.5 text-xs font-medium text-slate-600 hover:text-blue-600 bg-white hover:bg-slate-50 border border-slate-200/80 rounded-full transition-all cursor-pointer shadow-2xs"
            title="Quay về bảng chọn chức năng chính"
          >
            <ArrowLeft className="w-3.5 h-3.5" />
            <span>Trung tâm điều khiển</span>
          </button>
        </div>
      )}

      {/* --------------------------------------------------------------------------------- */}
      {/* SUB-VIEW 0: Màn hình Trung tâm Điều khiển (Bảng chọn chức năng - 0 API load)      */}
      {/* --------------------------------------------------------------------------------- */}
      {(activeNav === 'hub' || !activeNav) && (
        <AdminHubView
          onNavigate={(nav) => setActiveNav(nav)}
          onOpenCreateTenantModal={() => setIsCreateModalOpen(true)}
        />
      )}

      {/* --------------------------------------------------------------------------------- */}
      {/* SUB-VIEW 1: Màn hình Tổng quan Dashboard (Thống kê tài nguyên & Hoạt động)        */}
      {/* --------------------------------------------------------------------------------- */}
      {activeNav === 'dashboard' && (
        <DashboardView
          tenants={tenants}
          activities={activities}
          providers={providers}
          auditLogs={auditLogs}
          totalUsersCount={totalCount}
          onNavigateNav={setActiveNav}
          onSelectTenant={(t) => setSelectedQuickTenant(t)}
        />
      )}

      {/* --------------------------------------------------------------------------------- */}
      {/* SUB-VIEW 2: Màn hình Quản lý Người dùng & Tenant                                 */}
      {/* --------------------------------------------------------------------------------- */}
      {activeNav === 'tenants' && (
        <TenantManagementView
          tenants={tenants}
          totalCount={totalCount}
          currentPage={currentPage}
          totalPages={totalPages}
          searchQuery={searchQuery}
          onPageChange={(page) => setCurrentPage(page)}
          onOpenCreateModal={() => setIsCreateModalOpen(true)}
          onSelectTenant={(t) => setSelectedQuickTenant(t)}
          onRefreshTenants={() => fetchTenants(currentPage, searchQuery)}
        />
      )}

      {/* --------------------------------------------------------------------------------- */}
      {/* SUB-VIEW 3: Màn hình Quản lý Nhà cung cấp lưu trữ (S3, Azure, Google Drive, ...)  */}
      {/* --------------------------------------------------------------------------------- */}
      {activeNav === 'storage-providers' && (
        <StorageProvidersView
          providers={providers}
          onAddToast={addToast}
          onProvidersChange={refreshProviders}
        />
      )}

      {/* --------------------------------------------------------------------------------- */}
      {/* SUB-VIEW 3b: Màn hình Phê duyệt Yêu cầu Quota của Tenant (Quota Requests)          */}
      {/* --------------------------------------------------------------------------------- */}
      {activeNav === 'quota-requests' && (
        <QuotaRequestsView />
      )}

      {/* --------------------------------------------------------------------------------- */}
      {/* SUB-VIEW 4: Màn hình Nhật ký kiểm toán hệ thống (Audit Logs)                       */}
      {/* --------------------------------------------------------------------------------- */}
      {activeNav === 'audit-logs' && (
        <AuditLogsView
          logs={auditLogs}
          isLoading={isLoadingAuditLogs}
          error={auditLogsError}
          onRefresh={fetchAuditLogs}
        />
      )}

      {/* --------------------------------------------------------------------------------- */}
      {/* 7. DIALOGS & POP-UPS (CÁC MODAL FORM NHẬP LIỆU)                                    */}
      {/* Chỉ hiển thị đè lên màn hình khi biến isOpen === true                             */}
      {/* --------------------------------------------------------------------------------- */}
      <CreateTenantModal
        isOpen={isCreateModalOpen}
        onClose={() => setIsCreateModalOpen(false)}
        onCreate={handleCreateTenant}
        providers={providers}
      />

      <TenantDetailsModal
        tenant={selectedQuickTenant}
        onClose={() => setSelectedQuickTenant(null)}
        onToggleStatus={(tenantId) => toggleTenantStatusApi(tenantId, selectedQuickTenant?.status || 'Active')}
        onChangePlan={(tenantId, plan) => changeTenantPlanApi(tenantId, plan)}
        onQuotaUpdated={async () => {
          // Dashboard also writes tenants; restore the filtered page after it completes.
          const results = await Promise.allSettled([loadDashboardData(true)]);
          results.push(...await Promise.allSettled([fetchTenants(currentPage, searchQuery, true)]));
          if (results.some(result => result.status === 'rejected')) throw new Error('Không thể làm mới đầy đủ dữ liệu quota.');
          addToast('success', 'Hạn mức Quota của Tenant đã được cập nhật!');
        }}
      />
    </div>
  );
};
