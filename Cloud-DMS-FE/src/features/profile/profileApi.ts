import apiClient from '@/api/axiosClient';

export interface ProfileFields {
  firstName: string;
  lastName: string;
  phoneNumber: string | null;
  jobTitle: string | null;
  location: string | null;
  timezone: string | null;
}
export interface OrganizationInformation { id: string; code: string; name: string; description: string | null }
export const changeOwnPassword = async (values: { currentPassword: string; newPassword: string }): Promise<void> => {
  await apiClient.post('/me/password', { currentPassword: values.currentPassword, newPassword: values.newPassword });
};
export type OrganizationKind = 'tenant' | 'department';
export const saveOwnProfile = async (values: ProfileFields): Promise<void> => {
  const { firstName, lastName, phoneNumber, jobTitle, location, timezone } = values;
  await apiClient.put('/me', { firstName, lastName, phoneNumber, jobTitle, location, timezone });
};
export const getOrganizationInformation = (kind: OrganizationKind): Promise<OrganizationInformation> =>
  apiClient.get<any, OrganizationInformation>('/' + kind + '/information');
export const saveOrganizationInformation = (kind: OrganizationKind, values: Pick<OrganizationInformation, 'name' | 'description'>): Promise<OrganizationInformation> =>
  apiClient.put<any, OrganizationInformation>('/' + kind + '/information', { name: values.name, description: values.description });
