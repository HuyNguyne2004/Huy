import apiClient from '@/api/axiosClient';
import { API_ENDPOINTS } from '@/api/endpoints';
import {
  TenantStatus,
  CreateTenantUserRequest,
  TenantUser,
} from '@/features/tenants/types';

/**
 * Command: Đổi trạng thái hoạt động Tenant (Active <-> Suspended)
 * Khớp BE: ChangeTenantStatusCommand
 */
export async function toggleSuspendTenant(tenantId: string, currentStatus: TenantStatus): Promise<TenantStatus> {
  const newStatus: TenantStatus = currentStatus === 'ACTIVE' ? 'SUSPENDED' : 'ACTIVE';
  // Không nuốt lỗi: trước đây mọi thất bại đều bị bỏ qua và hàm vẫn trả về trạng thái mới,
  // nên giao diện hiển thị tenant đã đổi trạng thái trong khi server không hề đổi.
  await apiClient.post(API_ENDPOINTS.TENANTS.STATUS(tenantId), { status: newStatus });
  return newStatus;
}

/**
 * Command: Tạo User mới thuộc Tenant & Department
 * Khớp BE: CreateTenantUserCommand
 */
export async function createTenantUser(tenantId: string, request: CreateTenantUserRequest): Promise<TenantUser> {
  // Lỗi phải nổi lên tới người gọi. Khối catch cũ bịa ra một TenantUser với
  // status 'Active' khiến tài khoản không tồn tại vẫn hiện trong danh sách.
  return await apiClient.post<any, TenantUser>(API_ENDPOINTS.TENANTS.USERS(tenantId), request);
}

/**
 * Command: Tạo tài khoản Department Administrator (DepartmentId là tuỳ chọn)
 * Khớp BE: POST /api/tenant/{tenantId}/department-admins
 */
export async function createDepartmentAdminApi(
  tenantId: string,
  request: import('@/features/tenants/types').CreateDepartmentAdminPayload
): Promise<TenantUser> {
  try {
    const response = await apiClient.post<any, any>(
      API_ENDPOINTS.TENANTS.DEPARTMENT_ADMINS(tenantId),
      request
    );

    // Map UserDto returned from Backend to TenantUser
    const data = response.data || response;
    return {
      id: data.id || `usr-${Date.now()}`,
      name: data.fullName || `${request.firstName} ${request.lastName}`.trim(),
      email: data.email || request.email,
      department: data.departmentName || 'Chưa gán phòng ban',
      role: 'DepartmentAdmin',
      status: data.isActive !== false ? 'Active' : 'Pending',
      lastActive: 'Just now',
    };
  } catch (error) {
    // KHÔNG bịa kết quả thành công ở đây. Khối catch cũ trả về một TenantUser giả, khiến
    // giao diện báo "đã tạo tài khoản" trong khi server trả 400 kèm thông báo rất rõ ràng
    // ("Hạn mức yêu cầu vượt quá dung lượng khả dụng của Tổ chức"). Người dùng không bao
    // giờ thấy được lý do thật, còn lời mời thì không hề được gửi.
    console.error('createDepartmentAdminApi thất bại:', error);
    throw error;
  }
}

/**
 * Command: Xuất bản sao lưu dữ liệu Tenant (Backup)
 * Khớp BE: ExportTenantBackupCommand
 */
export async function exportTenantBackup(tenantId: string): Promise<{ downloadUrl: string; filename: string }> {
  // Khối catch cũ trả về downloadUrl '#': người dùng bấm tải về và không nhận được gì,
  // mà vẫn tin rằng bản sao lưu đã được tạo.
  const response = await apiClient.post(API_ENDPOINTS.TENANTS.BACKUP(tenantId));
  return response as any;
}

/**
 * Command: Cập nhật gói thuê bao Tenant
 * Khớp BE: UpdateTenantSubscriptionCommand
 */
export async function updateTenantSubscription(tenantId: string, plan: string): Promise<boolean> {
  // Khối catch cũ trả về true kể cả khi gọi API thất bại, nên giao diện báo đã đổi gói
  // thuê bao trong khi server giữ nguyên gói cũ.
  await apiClient.put(API_ENDPOINTS.TENANTS.SUBSCRIPTION(tenantId), { plan });
  return true;
}

/**
 * Command: Cấp / Điều chỉnh Quota lưu trữ cho Phòng ban
 * Khớp BE: AllocateDepartmentStorageQuotaCommand -> PUT /api/tenant/{tenantId}/departments/{departmentId}/quota
 */
export async function allocateDepartmentQuotaApi(
  tenantId: string,
  departmentId: string,
  quotaBytes: number,
  storageProviderId?: string
): Promise<{
  departmentId: string;
  storageQuotaBytes: number;
  storageQuotaGB?: number;
  allocations?: import('@/features/tenants/api/tenantQueries').TenantQuotaAllocationItem[];
}> {
  const payload: { quotaBytes: number; storageProviderId?: string } = { quotaBytes };
  if (storageProviderId) {
    payload.storageProviderId = storageProviderId;
  }
  const response = await apiClient.put<any, any>(
    API_ENDPOINTS.TENANTS.DEPARTMENT_QUOTA(tenantId, departmentId),
    payload
  );
  return response?.value || response?.data || response;
}

export interface ProviderQuotaTargetPayload {
  storageProviderId: string;
  expectedGrantedBytes: number;
  targetBytes: number;
}

/**
 * Command: Điều chỉnh hạn mức phòng ban theo từng nguồn lưu trữ (đặt giá trị đích)
 * Khớp BE: AdjustDepartmentQuotaByProviderCommand -> PUT /api/tenant/{tenantId}/departments/{departmentId}/quota-allocations
 */
export async function adjustDepartmentQuotaByProviderApi(
  tenantId: string,
  departmentId: string,
  items: ProviderQuotaTargetPayload[]
): Promise<import('@/features/tenants/api/tenantQueries').DepartmentQuotaAllocationsDto> {
  const response = await apiClient.put<any, any>(
    API_ENDPOINTS.TENANTS.DEPARTMENT_QUOTA_ALLOCATIONS(tenantId, departmentId),
    { items }
  );
  return response?.value || response?.data || response;
}

export interface OffboardDepartmentAdminPayload {
  departmentAdminId: string;
  targetUserId?: string | null;
  newAdminEmail?: string | null;
  newAdminFirstName?: string | null;
  newAdminLastName?: string | null;
  newAdminPhoneNumber?: string | null;
  handoverReason?: string | null;
  scenario?: string | null;
}

export interface OffboardDepartmentAdminResult {
  offboardedUserId: string;
  targetUserId: string | null;
  handoverFolderId: string | null;
  handoverFolderName: string | null;
  sharedFolderId: string | null;
  sharedFilesCount: number;
  sharedBytes: number;
  quotaToNewLeadBytes: number;
  quotaToSharedBytes: number;
  transferredFilesCount: number;
  transferredBytes: number;
  transferredFoldersCount: number;
  abortedUploadSessionsCount: number;
  isNewDepartmentLeadAssigned: boolean;
  offboardedAt: string;
}

/**
 * Command: Vô hiệu hóa Trưởng phòng và Chuyển giao toàn bộ dữ liệu & Quota
 * Khớp BE: OffboardDepartmentAdminCommand -> POST /api/tenant/{tenantId}/department-admins/offboard
 */
export async function offboardDepartmentAdminApi(
  tenantId: string,
  payload: OffboardDepartmentAdminPayload
): Promise<OffboardDepartmentAdminResult> {
  const response = await apiClient.post<any, any>(
    API_ENDPOINTS.TENANTS.DEPARTMENT_ADMINS_OFFBOARD(tenantId),
    payload
  );
  return response?.value || response?.data || response;
}

/**
 * Command: Bổ nhiệm Trưởng phòng cho Phòng ban Khuyết Lead & Bàn giao Kho Tạm giữ
 * Khớp BE: POST /api/tenant/{tenantId}/departments/{departmentId}/assign-lead
 */
export interface EmployeeDepartmentTransferResult {
  userId: string;
  fromDepartmentId: string;
  toDepartmentId: string;
  transferredFilesCount: number;
  transferredBytes: number;
  handoverFolderId?: string | null;
}

/**
 * Command: Chuyển nhân viên sang Phòng ban khác
 * Khớp BE: POST /api/tenant/{tenantId}/users/{userId}/transfer-department
 */
export async function transferEmployeeDepartment(
  tenantId: string,
  userId: string,
  targetDepartmentId: string
): Promise<EmployeeDepartmentTransferResult> {
  const response = await apiClient.post<any, any>(
    API_ENDPOINTS.TENANTS.TRANSFER_DEPARTMENT(tenantId, userId),
    { targetDepartmentId }
  );
  return response?.value || response?.data || response;
}

export async function replacePendingDepartmentLeadApi(
  tenantId: string,
  departmentId: string,
  payload: import('@/features/tenants/types').ReplacePendingDepartmentLeadPayload
): Promise<import('@/features/tenants/types').ReplacePendingDepartmentLeadResultDto> {
  const response = await apiClient.post<any, any>(
    API_ENDPOINTS.TENANTS.DEPARTMENT_ADMINS_REPLACE_PENDING_LEAD(tenantId, departmentId),
    payload
  );
  return response?.value || response?.data || response;
}

/**
 * Command: Vô hiệu hóa Nhân viên và Chuyển giao toàn bộ dữ liệu về Kho chung phòng ban (cấp Quản trị Tổ chức - Tenant Admin)
 * Khớp BE: OffboardEmployeeCommand -> POST /api/tenant/{tenantId}/employees/offboard
 */
export async function offboardEmployeeByTenantApi(
  tenantId: string,
  payload: import('@/features/department-admin/types').OffboardEmployeePayload
): Promise<import('@/features/department-admin/types').OffboardEmployeeResultDto> {
  const response = await apiClient.post<any, any>(
    API_ENDPOINTS.TENANTS.EMPLOYEES_OFFBOARD(tenantId),
    payload
  );
  return response?.value || response?.data || response;
}
