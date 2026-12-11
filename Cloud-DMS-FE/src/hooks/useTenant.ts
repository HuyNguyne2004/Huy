import { useOptionalTenantAdminContext } from '@/features/tenants/context/TenantAdminContext';

/**
 * Custom hook to access TenantContext
 */
export const useTenant = () => {
  return useOptionalTenantAdminContext();
};
