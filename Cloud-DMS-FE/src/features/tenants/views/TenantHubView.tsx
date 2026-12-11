import React from 'react';
import {
  Building2,
  LayoutGrid,
  Settings,
  UserPlus,
  ArrowRight,
  Sparkles,
  Database,
} from 'lucide-react';
import { ActiveTab, TenantInfo } from '@/features/tenants/types';
import { PendingQuotaBanner } from '@/features/quota';
import { useOptionalAppContext } from '@/context/AppContext';

interface TenantHubViewProps {
  tenant: TenantInfo;
  onNavigateTab: (tab: ActiveTab) => void;
  onOpenCreateDepartmentUser: () => void;
  onDownloadBackup?: () => void;
  pendingQuotaCount?: number;
}

interface TenantCardConfig {
  id: ActiveTab;
  title: string;
  description: string;
  icon: React.ComponentType<{ className?: string }>;
  iconBg: string;
  badge: string;
  isPendingHighlight?: boolean;
  actionText: string;
}

export const TenantHubView: React.FC<TenantHubViewProps> = ({
  tenant,
  onNavigateTab,
  onOpenCreateDepartmentUser,
  onDownloadBackup,
  pendingQuotaCount,
}) => {
  const appCtx = useOptionalAppContext();
  const effectivePendingCount = pendingQuotaCount ?? appCtx?.pendingQuotaCount ?? 0;
  const cards: TenantCardConfig[] = [
    {
      id: 'departments',
      title: 'Cơ cấu Phòng ban & Nhân sự',
      description: 'Quản lý cơ cấu phòng ban trực thuộc, bổ nhiệm Trưởng phòng (Lead) và cấp phát dung lượng Quota.',
      icon: Building2,
      iconBg: 'bg-indigo-50 text-indigo-600',
      badge: 'Cơ cấu tổ chức',
      actionText: 'Quản lý phòng ban',
    },
    {
      id: 'overview',
      title: 'Báo cáo & Thống kê Tổng quan',
      description: 'Theo dõi tổng quan tài nguyên lưu trữ, số lượng tài khoản nhân sự và nhật ký hoạt động gần đây.',
      icon: LayoutGrid,
      iconBg: 'bg-blue-50 text-blue-600',
      badge: 'Báo cáo số liệu',
      actionText: 'Xem tổng quan',
    },
    {
      id: 'quota',
      title: 'Hạn mức Lưu trữ & Duyệt Quota',
      description: 'Phê duyệt đề xuất tăng dung lượng từ các phòng ban và gửi yêu cầu nâng hạn mức doanh nghiệp.',
      icon: Database,
      iconBg: 'bg-amber-50 text-amber-600',
      badge: effectivePendingCount > 0 ? `${effectivePendingCount} chờ duyệt` : 'Quota lưu trữ',
      isPendingHighlight: effectivePendingCount > 0,
      actionText: 'Quản lý Quota',
    },
    {
      id: 'settings',
      title: 'Cài đặt & Cấu hình Doanh nghiệp',
      description: 'Cập nhật email liên hệ quản trị, giới hạn số lượng tài khoản nhân sự và chính sách tải tệp tin.',
      icon: Settings,
      iconBg: 'bg-purple-50 text-purple-600',
      badge: 'Thiết lập',
      actionText: 'Cài đặt chung',
    },
  ];

  return (
    <div className="space-y-6 pb-8 animate-in fade-in duration-150">
      {/* 1. HERO HEADER CHÀO MỪNG DOANH NGHIỆP (GOOGLE WORKSPACE STYLE) */}
      <div className="p-6 sm:p-7 bg-white rounded-2xl border border-slate-200/80 shadow-2xs flex flex-col md:flex-row md:items-center justify-between gap-5">
        <div className="space-y-1.5 max-w-2xl">
          <h1 className="text-xl sm:text-2xl font-bold tracking-tight text-slate-900 flex items-center gap-2.5">
            <span>{tenant.name || 'Doanh Nghiệp'}</span>
            <span className="text-[11px] px-2.5 py-0.5 rounded-full bg-emerald-50 text-emerald-700 border border-emerald-200/60 font-semibold">
              {tenant.status === 'ACTIVE' ? 'Đang hoạt động' : 'Tạm dừng'}
            </span>
          </h1>
        </div>

        {/* Nút hành động nhanh dạng viên thuốc */}
        <div className="flex flex-wrap items-center gap-2.5 shrink-0">
        </div>
      </div>

      {/* 1B. BANNER CHỜ DUYỆT QUOTA */}
      <PendingQuotaBanner
        count={effectivePendingCount}
        title={`Doanh nghiệp có ${effectivePendingCount} yêu cầu xin thêm quota đang chờ phê duyệt`}
        description="Xử lý yêu cầu từ các Trưởng phòng ban hoặc gửi đề xuất nâng hạn mức lên System Admin."
        onAction={() => onNavigateTab('quota')}
      />

      {/* 2. LƯỚI CÁC THẺ PHÂN HỆ CHỨC NĂNG */}
      <div>
        <div className="mb-3 px-1">
          <h2 className="text-sm font-bold uppercase tracking-wider text-slate-500">
            Chức năng quản trị
          </h2>
        </div>

        <div className="grid grid-cols-1 md:grid-cols-2 gap-4 sm:gap-5">
          {cards.map((card) => {
            const Icon = card.icon;
            return (
              <div
                key={card.id}
                onClick={() => onNavigateTab(card.id)}
                className="group relative flex flex-col justify-between p-5 bg-white rounded-2xl border border-slate-200/80 hover:border-blue-400 hover:bg-slate-50/40 hover:shadow-xs transition-all duration-150 cursor-pointer"
              >
                <div>
                  {/* Card Header: Icon tròn & Badge */}
                  <div className="flex items-center justify-between mb-3.5">
                    <div className={`w-11 h-11 rounded-full flex items-center justify-center transition-transform group-hover:scale-105 duration-150 ${card.iconBg}`}>
                      <Icon className="w-5 h-5 stroke-[2]" />
                    </div>
                    <span
                      className={`text-[11px] font-semibold px-2.5 py-0.5 rounded-full transition-colors ${
                        card.isPendingHighlight
                          ? 'bg-amber-100 text-amber-800 border border-amber-300'
                          : 'bg-slate-100 text-slate-600 group-hover:bg-blue-50 group-hover:text-blue-700'
                      }`}
                    >
                      {card.badge}
                    </span>
                  </div>

                  {/* Tiêu đề & Mô tả */}
                  <h3 className="text-base font-bold text-slate-900 group-hover:text-blue-600 transition-colors mb-2">
                    {card.title}
                  </h3>
                </div>

                {/* Footer Action link */}
                <div className="pt-4 mt-4 border-t border-slate-100 flex items-center justify-between text-xs font-semibold text-blue-600 group-hover:text-blue-700">
                  <span>{card.actionText}</span>
                  <div className="w-6 h-6 rounded-full bg-slate-100 group-hover:bg-blue-600 group-hover:text-white flex items-center justify-center transition-colors">
                    <ArrowRight className="w-3.5 h-3.5 transition-transform group-hover:translate-x-0.5" />
                  </div>
                </div>
              </div>
            );
          })}
        </div>
      </div>

    </div>
  );
};
