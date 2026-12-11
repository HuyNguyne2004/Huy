import { OwnProfileForm } from '@/features/profile/OwnProfileForm';
import React from 'react';
import { ArrowLeft } from 'lucide-react';

interface TenantSettingsViewProps {
  onBackToOverview: () => void;
}

export const TenantSettingsView: React.FC<TenantSettingsViewProps> = ({ onBackToOverview }) => (
  <div className="w-full max-w-3xl space-y-4 animate-in fade-in duration-150">
    <div className="flex items-center justify-between gap-3">
      <div>
        <h3 className="text-base font-bold text-slate-900">Hồ sơ & Cài đặt</h3>
        <p className="text-xs text-slate-500 mt-0.5">Thông tin cá nhân và mật khẩu đăng nhập</p>
      </div>
      <button
        onClick={onBackToOverview}
        className="inline-flex items-center gap-1.5 px-3.5 py-1.5 rounded-full border border-slate-200/80 hover:bg-slate-50 text-xs font-semibold text-slate-600 transition-colors cursor-pointer shadow-2xs"
      >
        <ArrowLeft className="w-3.5 h-3.5" />
        <span>Quay lại</span>
      </button>
    </div>
    <div className="space-y-6 mt-4">
      <OwnProfileForm />
    </div>
  </div>
);
