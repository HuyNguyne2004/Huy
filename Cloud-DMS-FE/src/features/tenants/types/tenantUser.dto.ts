import type { TenantQuotaAllocationItem } from '../api/tenantQueries';

export type UserStatus = 'Active' | 'Pending' | 'Suspended';

export interface TenantUser {
  id: string;
  name: string;
  email: string;
  department: string;
  role: string;
  status: UserStatus;
  lastActive: string;
}

export interface CreateTenantUserRequest {
  name: string;
  email: string;
  department: string;
  role: string;
}

export interface CreateDepartmentAdminPayload {
  email: string;
  firstName: string;
  lastName: string;
  phoneNumber?: string;
  departmentId?: string;
  storageQuotaBytes?: number;
  storageProviderId?: string;
  /** Các kho bổ sung (ngoài provider chính). Được gửi cùng payload, backend xử lý trong CreateDepartmentAdminCommand. */
  additionalAllocations?: Array<{ storageProviderId: string; quotaBytes: number }>;
}

export interface Department {
  id: string;
  name: string;
  headCount: number;
  lead: string;
  adminId?: string;
  adminIsActive?: boolean;
  allocatedStorageGB: number;
  adminEmail?: string;
  storageQuotaBytes?: number;
  storageUsedBytes?: number;
  isVacant?: boolean;
  isLeadPendingActivation?: boolean;
  allocations?: TenantQuotaAllocationItem[];
}

export interface DepartmentMember {
  id: string;
  fullName: string;
  email: string;
  phoneNumber?: string | null;
  isActive: boolean;
}

export interface DepartmentDetail {
  id: string;
  name: string;
  code: string;
  description?: string | null;
  quotaBytes: number;
  usedBytes: number;
  isVacant: boolean;
  isActive?: boolean;
  isLeadPendingActivation?: boolean;
  lead?: DepartmentMember | null;
  employees: DepartmentMember[];
}

export interface ReplacePendingDepartmentLeadPayload {
  departmentId: string;
  targetUserId?: string | null;
  newAdminEmail?: string | null;
  newAdminFirstName?: string | null;
  newAdminLastName?: string | null;
  newAdminPhoneNumber?: string | null;
  note?: string | null;
}

export interface ReplacePendingDepartmentLeadResultDto {
  departmentId: string;
  departmentName: string;
  newDepartmentAdminId: string;
  newDepartmentAdminName: string;
  newDepartmentAdminEmail: string;
  isInternalPromotion: boolean;
  isInvitationEmailSent: boolean;
  transferredFoldersCount: number;
  transferredFilesCount: number;
  transferredQuotaBytes: number;
  message: string;
}
