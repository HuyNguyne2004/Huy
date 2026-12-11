import apiClient from '@/api/axiosClient';
import { API_ENDPOINTS } from '@/api/endpoints';
import { TenantInfo, TenantUser, Department, TenantEvent, DepartmentDetail } from '@/features/tenants/types';

export const emptyTenantInfo: TenantInfo = {
  id: '',
  name: '',
  status: 'ACTIVE',
  plan: 'STARTER',
  contactEmail: '',
  createdAt: '',
  usersCount: 0,
  departmentsCount: 0,
  diskUsedTB: 0,
  diskAllocatedTB: 0,
  storageQuotaBytes: 0,
  storageUsedBytes: 0,
  allocatedToDepartmentsBytes: 0,
  availableBytes: 0,
  filesCount: 0,
  directoriesCount: 0,
};

export interface TenantQuotaAllocationItem {
  allocationId: string;
  storageProviderId: string;
  storageProviderName: string;
  storageProviderType: number;
  grantedBytes: number;
  allocatedToChildrenBytes: number;
  usedBytes: number;
  createdAt?: string;
}

export interface TenantQuotaData {
  tenantId: string;
  tenantName: string;
  tenantCode: string;
  isActive?: boolean;
  storageProviderId?: string;
  storageProviderName?: string;
  storageQuotaBytes: number;
  storageUsedBytes: number; // Số lượng quota tenant còn lại sau khi cấp cho các phòng ban
  allocatedToDepartmentsBytes?: number; // Tổng Quota đã cấp cho các phòng ban
  minimumQuotaBytes?: number | null;
  unallocatedBytes?: number; // Quota còn lại chưa phân bổ cho phòng ban
  actualStorageUsedBytes?: number; // Dung lượng dữ liệu file thực tế
  availableBytes: number;
  usagePercentage: number;
  allocations?: TenantQuotaAllocationItem[];
}

/**
 * Query: Lấy hạn mức Quota Cloud và dung lượng đã dùng của Tenant trực tiếp từ Database
 * Khớp BE: GetTenantStorageQuotaQuery -> GET /api/admin/tenants/{tenantId}/quota
 */
export async function getTenantStorageQuota(tenantId: string): Promise<TenantQuotaData | null> {
  try {
    const res: any = await apiClient.get(`/admin/tenants/${tenantId}/quota`);
    const data = res?.value || res?.data || res;
    if (data && (typeof data.storageQuotaBytes === 'number' || data.tenantId)) {
      const qBytes = Number(data.storageQuotaBytes || 0);
      const allocDeptsBytes = Number(data.allocatedToDepartmentsBytes || 0);
      const unallocBytes = Number(data.unallocatedBytes ?? (data.storageUsedBytes !== undefined ? data.storageUsedBytes : Math.max(0, qBytes - allocDeptsBytes)));
      const uBytes = unallocBytes; // Quota còn lại sau khi cấp cho các phòng ban
      const actualUsed = Number(data.actualStorageUsedBytes || 0);
      const availBytes = Number(data.availableBytes ?? unallocBytes);
      const usagePct = Number(data.usagePercentage ?? (qBytes > 0 ? Math.round((allocDeptsBytes / qBytes) * 100) : 0));

      return {
        tenantId: data.tenantId,
        tenantName: data.tenantName,
        tenantCode: data.tenantCode,
        storageProviderId: data.storageProviderId,
        storageProviderName: data.storageProviderName,
        storageQuotaBytes: qBytes,
        storageUsedBytes: uBytes,
        allocatedToDepartmentsBytes: allocDeptsBytes,
        minimumQuotaBytes: data.minimumQuotaBytes == null ? null : Number(data.minimumQuotaBytes),
        unallocatedBytes: unallocBytes,
        actualStorageUsedBytes: actualUsed,
        availableBytes: availBytes,
        usagePercentage: usagePct,
        allocations: Array.isArray(data.allocations)
          ? data.allocations.map((a: any) => ({
              allocationId: a.allocationId || a.id,
              storageProviderId: a.storageProviderId,
              storageProviderName: a.storageProviderName || 'Cloud Storage',
              storageProviderType: a.storageProviderType ?? 0,
              grantedBytes: Number(a.grantedBytes || 0),
              allocatedToChildrenBytes: Number(a.allocatedToChildrenBytes || 0),
              usedBytes: Number(a.usedBytes || 0),
              createdAt: a.createdAt,
            }))
          : [],
      };
    }
    return null;
  } catch (error) {
    console.warn('[Tenant] Lỗi khi lấy Quota của Tenant:', error);
    return null;
  }
}

export interface TenantOverviewSummary {
  tenantId: string;
  tenantName: string;
  tenantCode: string;
  isActive: boolean;
  storageProviderId?: string;
  storageProviderName?: string;
  storageQuotaBytes: number;
  allocatedToDepartmentsBytes: number;
  unallocatedBytes: number;
  availableBytes: number;
  usagePercentage: number;
  usersCount: number;
  departmentsCount: number;
  totalFilesCount: number;
  actualStorageUsedBytes: number;
  fileCategories: {
    documentsBytes: number;
    documentsCount: number;
    mediaBytes: number;
    mediaCount: number;
    archivesBytes: number;
    archivesCount: number;
    othersBytes: number;
    othersCount: number;
  };
  allocations?: TenantQuotaAllocationItem[];
}

/**
 * Query: Lấy toàn bộ số liệu tổng quan của Tenant trong 1 API duy nhất (Single Overview Summary BFF API)
 * Khớp BE: GET /api/tenant/{tenantId}/overview-summary
 */
export async function getTenantOverviewSummary(tenantId: string): Promise<TenantOverviewSummary | null> {
  try {
    const res: any = await apiClient.get(`/tenant/${tenantId}/overview-summary`);
    const data = res?.value || res?.data || res;
    if (data && (typeof data.storageQuotaBytes === 'number' || data.tenantId)) {
      return {
        tenantId: data.tenantId,
        tenantName: data.tenantName,
        tenantCode: data.tenantCode,
        isActive: !!data.isActive,
        storageProviderId: data.storageProviderId,
        storageProviderName: data.storageProviderName,
        storageQuotaBytes: Number(data.storageQuotaBytes || 0),
        allocatedToDepartmentsBytes: Number(data.allocatedToDepartmentsBytes || 0),
        unallocatedBytes: Number(data.unallocatedBytes || 0),
        availableBytes: Number(data.availableBytes || 0),
        usagePercentage: Number(data.usagePercentage || 0),
        usersCount: Number(data.usersCount || 0),
        departmentsCount: Number(data.departmentsCount || 0),
        totalFilesCount: Number(data.totalFilesCount || 0),
        actualStorageUsedBytes: Number(data.actualStorageUsedBytes || 0),
        fileCategories: data.fileCategories || {
          documentsBytes: 0,
          documentsCount: 0,
          mediaBytes: 0,
          mediaCount: 0,
          archivesBytes: 0,
          archivesCount: 0,
          othersBytes: 0,
          othersCount: 0,
        },
        allocations: Array.isArray(data.allocations)
          ? data.allocations.map((a: any) => ({
              allocationId: a.allocationId || a.id,
              storageProviderId: a.storageProviderId,
              storageProviderName: a.storageProviderName || 'Cloud Storage',
              storageProviderType: a.storageProviderType ?? 0,
              grantedBytes: Number(a.grantedBytes || 0),
              allocatedToChildrenBytes: Number(a.allocatedToChildrenBytes || 0),
              usedBytes: Number(a.usedBytes || 0),
              createdAt: a.createdAt,
            }))
          : [],
      };
    }
    return null;
  } catch (error) {
    console.warn('[Tenant] Không thể nạp /overview-summary từ BE:', error);
    return null;
  }
}

/**
 * Query: Lấy thông tin chi tiết của Tenant
 */
export async function getTenantDetails(tenantId: string): Promise<TenantInfo> {
  try {
    const data = await apiClient.get<any, TenantInfo>(API_ENDPOINTS.TENANTS.DETAIL(tenantId));
    return data;
  } catch (error) {
    console.warn('[Tenant] Không thể nạp chi tiết Tenant từ API:', error);
    return { ...emptyTenantInfo, id: tenantId };
  }
}

/**
 * Query: Lấy danh sách Users thuộc Tenant trực tiếp từ Database
 * Khớp BE: GetUsersWithPaginationQuery -> GET /api/admin/users?tenantId={tenantId}
 */
export async function getTenantUsers(tenantId: string): Promise<TenantUser[]> {
  try {
    const res: any = await apiClient.get(`/tenants/${tenantId}/users`, {
      params: {
        PageSize: 100,
      },
    });
    const raw = res?.value || res?.data || res;
    const items = raw?.items || (Array.isArray(raw) ? raw : []);
    if (Array.isArray(items)) {
      return items.map((u: any) => ({
        id: u.id,
        name: u.fullName || `${u.firstName || ''} ${u.lastName || ''}`.trim() || u.email,
        email: u.email,
        department: u.departmentName || 'Chưa gán phòng ban',
        role: Array.isArray(u.roles) && u.roles.length > 0 ? u.roles.join(', ') : 'User',
        status: u.isActive ? 'Active' : 'Suspended',
        lastActive: u.createdAt ? new Date(u.createdAt).toLocaleDateString('vi-VN') : 'Mới tạo',
      }));
    }
    return [];
  } catch (error) {
    console.warn('[Tenant] Lỗi khi lấy danh sách users:', error);
    return [];
  }
}

/**
 * Query: Lấy danh sách phòng ban của Tenant trực tiếp từ Database
 * Khớp BE: GetDepartmentsQuery -> GET /api/tenant/{tenantId}/departments
 */
export async function getTenantDepartments(tenantId: string): Promise<Department[]> {
  try {
    const res: any = await apiClient.get(API_ENDPOINTS.TENANTS.DEPARTMENTS(tenantId));
    const raw = res?.value || res?.data || res;
    const items = Array.isArray(raw) ? raw : (Array.isArray(raw?.items) ? raw.items : []);
    if (items && items.length > 0) {
      return items.map((d: any) => {
        const quotaBytes = Number(d.storageQuotaBytes ?? d.StorageQuotaBytes ?? 0);
        let quotaGB = 0;
        if (typeof d.allocatedStorageGB === 'number') {
          quotaGB = d.allocatedStorageGB;
        } else if (typeof d.AllocatedStorageGB === 'number') {
          quotaGB = d.AllocatedStorageGB;
        } else if (quotaBytes > 0) {
          quotaGB = Number((quotaBytes / (1024 ** 3)).toFixed(2));
        }

        const usedBytes = Number(d.storageUsedBytes ?? d.StorageUsedBytes ?? 0);

        return {
          id: d.id,
          name: d.name,
          headCount: typeof d.headCount === 'number' ? d.headCount : (d.users?.length || 0),
          lead: d.lead || 'Chưa chỉ định',
          allocatedStorageGB: quotaGB,
          storageQuotaBytes: quotaBytes,
          storageUsedBytes: usedBytes,
          adminId: d.adminId || d.AdminId,
          adminEmail: d.adminEmail,
          adminIsActive: d.adminIsActive ?? d.AdminIsActive ?? true,
          isVacant: typeof d.isVacant === 'boolean' ? d.isVacant : (typeof d.IsVacant === 'boolean' ? d.IsVacant : false),
          isLeadPendingActivation: !!(d.isLeadPendingActivation ?? d.IsLeadPendingActivation),
          allocations: Array.isArray(d.allocations ?? d.Allocations)
            ? (d.allocations ?? d.Allocations).map((a: any) => ({
                allocationId: a.allocationId || a.id,
                storageProviderId: a.storageProviderId,
                storageProviderName: a.storageProviderName || 'Cloud Storage',
                storageProviderType: a.storageProviderType ?? 0,
                grantedBytes: Number(a.grantedBytes || 0),
                allocatedToChildrenBytes: Number(a.allocatedToChildrenBytes || 0),
                usedBytes: Number(a.usedBytes || 0),
                createdAt: a.createdAt,
              }))
            : [],
        };
      });
    }
    return [];
  } catch (error) {
    console.warn('[Tenant] Không gọi được API getTenantDepartments:', error);
    return [];
  }
}

export interface TenantAuditLogDto {
  id: string;
  timestamp: string;
  action: string;
  actor: string;
  actorEmail?: string;
  departmentId?: string;
  departmentName?: string;
  ipAddress: string;
  status: 'SUCCESS' | 'WARNING' | 'FAILED' | string;
  details: string;
  tenantId?: string;
  tenantName?: string;
}

export interface PaginatedResult<T> {
  items: T[];
  pageNumber: number;
  totalPages: number;
  totalCount: number;
  hasPreviousPage: boolean;
  hasNextPage: boolean;
}

/**
 * Query: Lấy nhật ký audit logs của toàn bộ Tenant (hỗ trợ lọc theo phòng ban, nhân sự, hành động)
 * Khớp BE: GET /api/tenants/{tenantId}/activity
 */
export async function getTenantAuditLogs(
  tenantId: string,
  pageNumber: number = 1,
  pageSize: number = 20,
  searchTerm?: string,
  action?: string,
  departmentId?: string,
  excludeFileUploads: boolean = true
): Promise<PaginatedResult<TenantAuditLogDto>> {
  const params: Record<string, any> = { pageNumber, pageSize, excludeFileUploads };
  if (searchTerm && searchTerm.trim()) params.searchTerm = searchTerm.trim();
  if (action && action.trim() && action !== 'all') params.action = action.trim();
  if (departmentId && departmentId.trim() && departmentId !== 'all') params.departmentId = departmentId.trim();

  const res: any = await apiClient.get(API_ENDPOINTS.TENANTS.ACTIVITY(tenantId), { params });
  return res?.value ?? res?.data ?? res;
}

/**
 * Query: Lấy nhật ký audit logs/events của Tenant
 * Khớp BE: GetTenantEventsQuery
 */
export async function getTenantEvents(tenantId: string): Promise<TenantEvent[]> {
  try {
    const data = await apiClient.get<any, TenantEvent[]>(API_ENDPOINTS.TENANTS.ACTIVITY(tenantId));
    return Array.isArray(data) ? data : [];
  } catch (error) {
    return [];
  }
}

export interface DepartmentQuotaAllocationItem {
  storageProviderId: string;
  storageProviderName: string;
  providerType: string;
  grantedBytes: number;
  allocatedToChildrenBytes: number;
  usedBytes: number;
  reducibleBytes: number;
  tenantFreeBytes: number;
  minTargetBytes: number;
  maxTargetBytes: number;
}

export interface DepartmentQuotaAllocationsDto {
  departmentId: string;
  departmentName: string;
  totalGrantedBytes: number;
  minimumTotalQuotaBytes?: number;
  items: DepartmentQuotaAllocationItem[];
}

/**
 * Query: Xem hạn mức phòng ban theo từng nguồn lưu trữ
 * Khớp BE: GetDepartmentQuotaAllocationsQuery -> GET /api/tenant/{tenantId}/departments/{departmentId}/quota-allocations
 */
export async function getDepartmentQuotaAllocationsApi(
  tenantId: string,
  departmentId: string
): Promise<DepartmentQuotaAllocationsDto | null> {
  try {
    const res: any = await apiClient.get(
      API_ENDPOINTS.TENANTS.DEPARTMENT_QUOTA_ALLOCATIONS(tenantId, departmentId)
    );
    const data = res?.value || res?.data || res;
    if (data && data.departmentId) {
      return {
        departmentId: data.departmentId,
        departmentName: data.departmentName ?? '',
        totalGrantedBytes: Number(data.totalGrantedBytes || 0),
        minimumTotalQuotaBytes: data.minimumTotalQuotaBytes == null ? undefined : Number(data.minimumTotalQuotaBytes),
        items: Array.isArray(data.items)
          ? data.items.map((item: any) => ({
              storageProviderId: item.storageProviderId,
              storageProviderName: item.storageProviderName ?? '',
              providerType: item.providerType ?? '',
              grantedBytes: Number(item.grantedBytes || 0),
              allocatedToChildrenBytes: Number(item.allocatedToChildrenBytes || 0),
              usedBytes: Number(item.usedBytes || 0),
              reducibleBytes: Number(item.reducibleBytes || 0),
              tenantFreeBytes: Number(item.tenantFreeBytes || 0),
              minTargetBytes: Number(item.minTargetBytes || 0),
              maxTargetBytes: Number(item.maxTargetBytes || 0),
            }))
          : [],
      };
    }
    return null;
  } catch (error) {
    console.warn('[Tenant] Lỗi khi lấy quota phòng ban theo provider:', error);
    return null;
  }
}

/**
 * Query: Lấy chi tiết phòng ban của Tenant (kèm thông tin Trưởng phòng và danh sách nhân sự)
 * Khớp BE: GetDepartmentDetailQuery -> GET /api/tenant/{tenantId}/departments/{departmentId}
 */
export async function getDepartmentDetail(tenantId: string, departmentId: string, searchTerm?: string): Promise<DepartmentDetail | null> {
  try {
    const params = searchTerm?.trim() ? { searchTerm: searchTerm.trim() } : undefined;
    const res: any = await apiClient.get(API_ENDPOINTS.TENANTS.DEPARTMENT_DETAIL(tenantId, departmentId), { params });
    const data = res?.value || res?.data || res;
    if (data && data.id) {
      return data;
    }
    return null;
  } catch (error) {
    console.error('[Tenant] Lỗi khi lấy chi tiết phòng ban:', error);
    throw error;
  }
}
