import apiClient from '@/api/axiosClient';
import type { PersonalStorageQuotaDto } from '../types';

export const userApi = {
  // Lấy hạn mức dung lượng lưu trữ cá nhân
  getMyQuota: async (): Promise<PersonalStorageQuotaDto> => {
    const res: any = await apiClient.get('/users/me/quota');
    return res?.value ?? res?.data ?? res;
  },

  getProfile: async () => {
    const res: any = await apiClient.get('/users/profile');
    return res?.value ?? res?.data ?? res;
  },

  updateProfile: async (payload: any) => {
    const res: any = await apiClient.put('/users/profile', payload);
    return res?.value ?? res?.data ?? res;
  },

  requestQuotaIncrease: async (payload: { requestedGB: number; reason: string }) => {
    const res: any = await apiClient.post('/users/request-quota', payload);
    return res?.value ?? res?.data ?? res;
  },
};
