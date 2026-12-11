import { OwnProfileForm } from '@/features/profile/OwnProfileForm';
import { OrganizationInformationForm } from '@/features/profile/OrganizationInformationForm';
import React, { useState, useEffect } from 'react';
import { apiErrorMessage } from './utils/apiErrorMessage';
import {
  DepartmentHubView,
  DepartmentFilesView,
  DepartmentLogsView,
  StaffManagementView,
  SetupDepartmentView,
  DepartmentStorageReportView,
  DepartmentQuotaView,
  SharedStoreView,
} from './views';
import {
  AddMemberModal,
  EditQuotaModal,
  OffboardEmployeeModal,
  DepartmentBanner,
} from './components';
import {
  DepartmentMember,
  DepartmentInfo,
  DepartmentNavTab,
  CreateEmployeePayload,
} from './types';
import { DepartmentProvider, useDepartment } from './context/DepartmentContext';
import { departmentApi } from './api/departmentApi';
import { useAuth } from '@/context/AuthContext';
import { useAppContext } from '@/context/AppContext';
import { bytesToGB, gbToBytes } from './utils/quotaUtils';
import { formatQuotaAuto } from '@/utils/quotaUnitUtils';
import { PendingQuotaBanner } from '@/features/quota';
import { DepartmentSharedFilesView } from './views/DepartmentSharedFilesView';
import { AiNotebookView } from '@/features/ai-chat/views/AiNotebookView';
import { DriveTrashView } from '@/features/drive/views/DriveTrashView';

const DepartmentAdminPortalContent: React.FC = () => {
  const { user } = useAuth();
  // AppContext: layout shell dùng chung (Sidebar nav, Toast, quota badge, quota refresh trigger)
  const {
    activeNav,
    setActiveNav,
    searchQuery,
    setSearchQuery,
    addToast,
    pendingQuotaCount,
    quotaRefreshVersion,
  } = useAppContext();
  // Tên Tenant lấy từ AuthContext — DepartmentAdmin không cần TenantAdminContext
  const tenantName = user?.tenantName ?? '';
  const {
    departmentId,
    hasDepartment,
    summary,
    employees,
    isLoading,
    refreshData,
    allocateQuota,
    createEmployee,
  } = useDepartment();

  const [activeTab, setActiveTab] = useState<DepartmentNavTab>('hub');

  // Modals state
  const [selectedMemberForQuota, setSelectedMemberForQuota] = useState<DepartmentMember | null>(null);
  const [selectedMemberForOffboard, setSelectedMemberForOffboard] = useState<DepartmentMember | null>(null);
  const [isAddMemberOpen, setIsAddMemberOpen] = useState(false);

  // Toast / Status notification
  const [notification, setNotification] = useState<{ type: 'success' | 'error' | 'info'; message: string } | null>(null);

  const showNotification = React.useCallback((type: 'success' | 'error' | 'info', message: string) => {
    if (addToast) {
      addToast(type, message);
      return;
    }
    setNotification({ type, message });
    setTimeout(() => {
      setNotification(null);
    }, 4000);
  }, [addToast]);

  const handleAiToast = React.useCallback(
    (message: string, type: 'success' | 'error' | 'info' = 'info') => showNotification(type, message),
    [showNotification],
  );

  useEffect(() => {
    if (quotaRefreshVersion > 0) {
      refreshData?.();
    }
  }, [quotaRefreshVersion, refreshData]);

  // Sync activeNav from Sidebar with activeTab
  useEffect(() => {
    if (activeNav === 'hub') {
      setActiveTab('hub');
    } else if (activeNav === 'dashboard') {
      setActiveTab('files');
    } else if (activeNav === 'trash') {
      setActiveTab('trash');
    } else if (activeNav === 'tenants') {
      setActiveTab('staff');
    } else if (activeNav === 'audit-logs') {
      setActiveTab('logs');
    } else if (activeNav === 'storage-providers') {
      setActiveTab('quota');
    } else if (activeNav === 'shared-store') {
      setActiveTab('shared-store');
    } else if (activeNav === 'settings') {
      setActiveTab('settings');
    } else if (activeNav === 'shared') {
      setActiveTab('shared');
    } else if (activeNav === 'ai-notebook') {
      setActiveTab('ai-notebook');
    }
  }, [activeNav]);

  const handleNavigateTab = (tab: DepartmentNavTab) => {
    setActiveTab(tab);
    if (tab === 'hub') {
      setActiveNav('hub');
    } else if (tab === 'files') {
      setActiveNav('dashboard');
    } else if (tab === 'trash') {
      setActiveNav('trash');
    } else if (tab === 'staff') {
      setActiveNav('tenants');
    } else if (tab === 'logs') {
      setActiveNav('audit-logs');
    } else if (tab === 'quota') {
      setActiveNav('storage-providers');
    } else if (tab === 'shared-store') {
      setActiveNav('shared-store');
    } else if (tab === 'shared') {
      setActiveNav('shared');
    } else if (tab === 'ai-notebook') {
      setActiveNav('ai-notebook');
    }
  };

  if (activeTab === 'settings') {
    return <div className="space-y-6"><OwnProfileForm />
      {hasDepartment && <OrganizationInformationForm kind="department" onSaved={refreshData} />}
    </div>;
  }

  // If department not yet set up -> render Self-Setup View
  if (!hasDepartment) {
    return <SetupDepartmentView />;
  }

  // Map summary to DepartmentInfo
  const departmentInfo: DepartmentInfo = {
    id: user?.departmentId || summary?.departmentId || '',
    name: summary?.departmentName || 'Phòng ban',
    tenantName: tenantName || (summary as any)?.tenantName || 'Doanh nghiệp',
    adminId: user?.id || '',
    adminName: user?.fullName || 'Trưởng phòng',
    adminRole: 'Department Admin',
    adminEmail: user?.email || '',
    totalAllocatedGB: bytesToGB(summary?.departmentQuotaBytes),
    tenantPoolLimitGB: bytesToGB(summary?.departmentQuotaBytes),
    usedSpaceGB: bytesToGB(summary?.departmentUsedBytes),
    filesStorageGB: bytesToGB(summary?.departmentUsedBytes),
    backupsStorageGB: 0,
    otherStorageGB: 0,
    growthDeltaSinceAprGB: 0,
  };

  // Map summary.users + employees to DepartmentMember list
  const colors = [
    'bg-blue-600',
    'bg-indigo-600',
    'bg-emerald-600',
    'bg-amber-600',
    'bg-purple-600',
    'bg-rose-600',
    'bg-teal-600',
    'bg-cyan-600',
  ];

  const members: DepartmentMember[] = (summary?.users || []).map((u, idx) => {
    const words = (u.fullName || u.email).trim().split(' ');
    const initials =
      words.length > 1
        ? `${words[0][0]}${words[words.length - 1][0]}`.toUpperCase()
        : (u.fullName || 'NV').slice(0, 2).toUpperCase();

    const matchingEmp = employees.find((e) => e.id === u.userId || e.email.toLowerCase() === u.email.toLowerCase());
    const role = matchingEmp?.roles?.[0] || 'Employee';
    const isUserActive = u.isActive !== undefined ? u.isActive : (matchingEmp?.isActive ?? true);

    return {
      id: u.userId,
      name: u.fullName || u.email,
      email: u.email,
      role: role === 'DepartmentAdmin' ? 'Trưởng phòng' : 'Nhân viên',
      subTeam: summary?.departmentName || 'Phòng ban',
      allocatedQuotaGB: bytesToGB(u.quotaBytes),
      usedSpaceGB: bytesToGB(u.usedBytes),
      fileCount: u.fileCount || (u as any).FileCount || 0,
      lastActive: isUserActive ? 'Đang hoạt động' : 'Tạm dừng',
      status: !isUserActive ? 'paused' : (u.usagePercentage >= 90 ? 'warning' : 'active'),
      avatarInitials: initials,
      avatarColor: colors[idx % colors.length],
    };
  });

  // Handlers
  const handleSaveMemberQuota = async (memberId: string, newQuotaBytes: number) => {
    try {
      await allocateQuota(memberId, newQuotaBytes);
      const targetMember = members.find((m) => m.id === memberId);
      const displayStr = formatQuotaAuto(newQuotaBytes);
      showNotification(
        'success',
        `Đã cập nhật hạn mức cho ${targetMember?.name || 'thành viên'} lên ${displayStr}.`
      );
    } catch (err: any) {
      showNotification('error', apiErrorMessage(err, 'Không thể cập nhật hạn mức. Vui lòng kiểm tra lại.'));
      throw err;
    }
  };

  const handleAddMember = async (payload: CreateEmployeePayload) => {
    try {
      const { activationEmailSent } = await createEmployee(payload);
      showNotification(
        activationEmailSent ? 'success' : 'error',
        activationEmailSent
          ? `Đã tạo tài khoản và gửi email mời kích hoạt (48 giờ) tới ${payload.email}.`
          : `Đã tạo tài khoản ${payload.email} nhưng KHÔNG gửi được email mời kích hoạt. Tài khoản chưa thể kích hoạt — hãy gửi lại lời mời.`
      );
    } catch (err: any) {
      showNotification('error', apiErrorMessage(err, 'Không thể thêm nhân viên. Vui lòng kiểm tra lại.'));
      throw err;
    }
  };

  const availableDeptGB = bytesToGB(summary?.unallocatedDepartmentQuotaBytes);

  return (
    <div className="space-y-6">
      {/* Toast alert notice */}
      {notification && (
        <div
          className={`p-4 rounded-xl border flex items-center justify-between text-xs font-semibold animate-in fade-in zoom-in-95 ${notification.type === 'success'
            ? 'bg-emerald-50 text-emerald-800 border-emerald-200'
            : notification.type === 'error'
              ? 'bg-rose-50 text-rose-800 border-rose-200'
              : 'bg-blue-50 text-blue-800 border-blue-200'
            }`}
        >
          <span>{notification.message}</span>
          <button
            onClick={() => setNotification(null)}
            className="text-slate-400 hover:text-slate-600 font-bold ml-4 cursor-pointer"
          >
            ✕
          </button>
        </div>
      )}

      {/* Top Banner (Khi đã vào chức năng con) */}
      {activeTab !== 'hub' && (
        <div className="mb-4">
          <DepartmentBanner
            department={departmentInfo}
            membersCount={members.length}
            onOpenAddMember={() => setIsAddMemberOpen(true)}
            onNavigateToHub={() => handleNavigateTab('hub')}
          />
        </div>
      )}

      {/* Main Content Router */}
      <div className="tab-content-area">
        {/* 1. MÀN HÌNH KHỞI TẠO: TRUNG TÂM ĐIỀU KHIỂN VỚI CÁC NÚT ĐỂ NGƯỜI DÙNG TỰ CHỌN */}
        {activeTab === 'hub' && (
          <DepartmentHubView
            department={departmentInfo}
            membersCount={members.length}
            availableQuotaGB={availableDeptGB}
            onNavigateTab={handleNavigateTab}
            onOpenAddMember={() => setIsAddMemberOpen(true)}
            onRefreshData={refreshData}
            isLoading={isLoading}
          />
        )}

        {/* 2. CHỨC NĂNG 1: TÀI LIỆU CỦA TÔI & UPLOAD (ổ Personal của Trưởng phòng).
            Tab "Thùng rác cá nhân" nằm bên trong view này, không gắn với nav 'trash'. */}
        {activeTab === 'files' && (
          <DepartmentFilesView
            department={departmentInfo}
            availableQuotaGB={availableDeptGB}
            initialTab="files"
            onQuotaUpdated={refreshData}
            onAddToast={showNotification}
            onNavigateToReport={() => handleNavigateTab('report')}
            searchFilter={searchQuery}
            onSearchChange={setSearchQuery}
          />
        )}

        {/* THÙNG RÁC PHÒNG BAN = thùng rác của Kho chung (ổ DepartmentShared).
            Thùng rác cá nhân của từng người do chính họ quản lý, không hiện ở đây. */}
        {activeTab === 'trash' && departmentId && (
          <DriveTrashView
            key={departmentId}
            driveKind="DepartmentShared"
            driveOwnerId={departmentId}
            title={`Thùng rác phòng ban (Kho chung ${departmentInfo.name})`}
            description="Các tệp và thư mục đã xóa khỏi Kho chung phòng ban. Tự động xóa vĩnh viễn sau 30 ngày."
            onChanged={refreshData}
          />
        )}

        {/* 3. CHỨC NĂNG 2: QUẢN LÝ NHÂN SỰ PHÒNG BAN */}
        {activeTab === 'staff' && (
          <div className="space-y-4">
            <PendingQuotaBanner
              count={pendingQuotaCount}
              title={`Có ${pendingQuotaCount} yêu cầu xin thêm dung lượng từ nhân viên đang chờ duyệt`}
              description="Chuyển sang màn hình Hạn mức & Quota để phê duyệt hoặc từ chối yêu cầu."
              onAction={() => handleNavigateTab('quota')}
            />
            <StaffManagementView
              members={members}
              department={departmentInfo}
              onEditQuota={(m) => setSelectedMemberForQuota(m)}
              onAddMember={() => setIsAddMemberOpen(true)}
              onToggleStatus={() => { }}
              onOffboardMember={(m) => setSelectedMemberForOffboard(m)}
              searchFilter={searchQuery}
              onSearchChange={setSearchQuery}
              onBackToHub={() => handleNavigateTab('hub')}
            />
          </div>
        )}

        {/* 4. CHỨC NĂNG 3: NHẬT KÝ HOẠT ĐỘNG NHÂN VIÊN */}
        {activeTab === 'logs' && (
          <DepartmentLogsView
            department={departmentInfo}
            members={members}
            onBackToHub={() => handleNavigateTab('hub')}
          />
        )}

        {/* 5. CHỨC NĂNG 4: BÁO CÁO & KIỂM TOÁN TỆP TIN NHÂN VIÊN */}
        {activeTab === 'report' && (
          <DepartmentStorageReportView
            department={departmentInfo}
            members={members}
            onBackToHub={() => handleNavigateTab('files')}
            onAddToast={showNotification}
          />
        )}

        {/* 6. CHỨC NĂNG 5: YÊU CẦU & PHÊ DUYỆT HẠN MỨC QUOTA */}
        {activeTab === 'quota' && (
          <DepartmentQuotaView
            department={departmentInfo}
            availableQuotaGB={availableDeptGB}
            onBackToHub={() => handleNavigateTab('hub')}
            onQuotaUpdated={refreshData}
            onShowToast={showNotification}
          />
        )}

        {activeTab === 'shared' && (
          <DepartmentSharedFilesView onShowToast={(message, type = 'info') => showNotification(type, message)} />
        )}

        {/* 7. CHỨC NĂNG 6: KHO CHUNG PHÒNG BAN */}
        {activeTab === 'shared-store' && (
          <SharedStoreView />
        )}

        {activeTab === 'ai-notebook' && (
          <AiNotebookView onShowToast={handleAiToast} />
        )}
      </div>

      {/* Modals */}
      <AddMemberModal
        isOpen={isAddMemberOpen}
        onClose={() => setIsAddMemberOpen(false)}
        departmentName={departmentInfo.name}
        availableQuotaGB={availableDeptGB}
        onAdd={handleAddMember}
      />

      <EditQuotaModal
        isOpen={!!selectedMemberForQuota}
        member={selectedMemberForQuota}
        departmentName={departmentInfo.name}
        deptAvailableGB={availableDeptGB}
        onClose={() => setSelectedMemberForQuota(null)}
        onSave={handleSaveMemberQuota}
        onRequestFreeSpace={departmentId ? (id) => departmentApi.requestFreeUpSpace(departmentId, id) : undefined}
      />

      <OffboardEmployeeModal
        isOpen={!!selectedMemberForOffboard}
        onClose={() => setSelectedMemberForOffboard(null)}
        employee={selectedMemberForOffboard}
        department={departmentInfo}
        departmentMembers={members}
        custodianUserId={user?.id || ''}
        onSuccess={async (result) => {
          const empName = selectedMemberForOffboard?.name || 'nhân viên';
          await refreshData();
          showNotification(
            'success',
            `Đã vô hiệu hóa và bàn giao thành công tài sản số của ${empName} vào Thư mục Bàn giao (${result.handoverFolderName}) tại Kho chung phòng ban.`
          );
        }}
      />
    </div>
  );
};

export const DepartmentAdminPortal: React.FC = () => {
  return (
    <DepartmentProvider>
      <DepartmentAdminPortalContent />
    </DepartmentProvider>
  );
};

export default DepartmentAdminPortal;
