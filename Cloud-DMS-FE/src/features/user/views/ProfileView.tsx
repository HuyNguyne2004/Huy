import React, { useState, useEffect } from 'react';
import { OwnProfileForm } from '@/features/profile/OwnProfileForm';
import { ChangePasswordForm } from '@/features/profile/ChangePasswordForm';
import {
  Mail,
  Building,
  Clock,
  Shield,
  HardDrive,
  Camera,
  Trash,
  Activity,
  ArrowUpRight,
} from 'lucide-react';
import { UserActivity, UserProfile } from '../types';

interface ProfileViewProps {
  currentUser: UserProfile;
  onUpdateProfile: (updated: Partial<UserProfile>) => void;
  activities: UserActivity[];
  onShowToast: (message: string, type: 'success' | 'info' | 'error') => void;
  onGoToDrive: () => void;
  onTabChange: (tab: 'info' | 'activity') => void;
  initialTab?: 'info' | 'storage' | 'security' | 'activity';
}

export const ProfileView: React.FC<ProfileViewProps> = ({
  currentUser,
  onUpdateProfile,
  activities,
  onShowToast,
  onGoToDrive,
  onTabChange,
  initialTab = 'info',
}) => {
  const activeTab = initialTab;


  const [twoFactor, setTwoFactor] = useState(currentUser.twoFactorEnabled);
  useEffect(() => { setTwoFactor(currentUser.twoFactorEnabled); }, [currentUser.twoFactorEnabled]);

  // Handle Avatar Change
  const handleAvatarUpload = (e: React.ChangeEvent<HTMLInputElement>) => {
    if (e.target.files && e.target.files[0]) {
      const file = e.target.files[0];
      const imageUrl = URL.createObjectURL(file);
      onUpdateProfile({ avatarUrl: imageUrl });
      onShowToast('Đã cập nhật ảnh đại diện mới!', 'success');
    }
  };

  const usagePercent = Math.round((currentUser.storageUsedGB / (currentUser.storageQuotaGB || 1)) * 100);

  const initials = currentUser.fullName
    .split(' ')
    .map((n) => n[0])
    .join('')
    .slice(0, 2)
    .toUpperCase();

  return (
    <div className="space-y-6 max-w-7xl mx-auto">
      {/* Profile Header Banner Card */}
      <div className="bg-white rounded-2xl border border-slate-200/90 shadow-xs p-6 relative overflow-hidden">
        <div className="flex flex-col md:flex-row md:items-center justify-between gap-6">
          <div className="flex items-center gap-5">
            {/* Avatar with Upload button */}
            <div className="relative group">
              {currentUser.avatarUrl ? (
                <img
                  src={currentUser.avatarUrl}
                  alt={currentUser.fullName}
                  className="w-20 h-20 rounded-2xl object-cover border-2 border-white shadow-sm ring-1 ring-slate-200"
                />
              ) : (
                <div className="w-20 h-20 rounded-2xl bg-blue-100 text-blue-700 flex items-center justify-center font-bold text-2xl tracking-tight shadow-sm ring-1 ring-blue-200">
                  {initials}
                </div>
              )}
              <label
                htmlFor="avatar-upload"
                className="absolute -bottom-2 -right-2 w-7 h-7 rounded-lg bg-blue-600 hover:bg-blue-700 text-white flex items-center justify-center shadow cursor-pointer transition-transform hover:scale-110"
                title="Thay đổi ảnh đại diện"
              >
                <Camera className="w-3.5 h-3.5" />
                <input
                  id="avatar-upload"
                  type="file"
                  accept="image/*"
                  onChange={handleAvatarUpload}
                  className="hidden"
                />
              </label>
            </div>

            {/* User Meta */}
            <div>
              <div className="flex items-center gap-2.5">
                <h2 className="text-xl font-bold text-slate-900">{currentUser.fullName}</h2>
                <span className="text-xs px-2.5 py-0.5 rounded-full font-semibold bg-blue-50 text-blue-700 border border-blue-200">
                  {currentUser.role}
                </span>
              </div>
              <p className="text-xs text-slate-500 mt-1">{currentUser.jobTitle}</p>
              <div className="flex flex-wrap items-center gap-4 text-xs text-slate-500 mt-2">
                <span className="flex items-center gap-1.5">
                  <Mail className="w-3.5 h-3.5 text-slate-400" />
                  {currentUser.email}
                </span>
                <span className="flex items-center gap-1.5">
                  <Building className="w-3.5 h-3.5 text-slate-400" />
                  Bộ phận: {currentUser.department}
                </span>
                <span className="flex items-center gap-1.5">
                  <Clock className="w-3.5 h-3.5 text-slate-400" />
                  Gia nhập: {currentUser.joinedDate}
                </span>
              </div>
            </div>
          </div>

          {/* Quick Drive Storage CTA */}
          <div className="bg-slate-50 rounded-xl p-4 border border-slate-200/80 md:w-72 shrink-0">
            <div className="flex items-center justify-between text-xs mb-1.5">
              <span className="font-semibold text-slate-700">Dung lượng cá nhân</span>
              <span className="font-bold text-blue-600">{usagePercent}%</span>
            </div>
            <div className="w-full h-2 bg-slate-200 rounded-full overflow-hidden">
              <div
                className="h-full bg-blue-600 rounded-full transition-all duration-500"
                style={{ width: `${usagePercent}%` }}
              />
            </div>
            <div className="flex items-center justify-between text-[11px] text-slate-500 mt-2">
              <span>{currentUser.storageUsedGB} GB đã dùng</span>
              <span>Hạn mức: {currentUser.storageQuotaGB} GB</span>
            </div>
            <button
              onClick={onGoToDrive}
              className="mt-3 w-full py-1.5 text-xs font-semibold bg-white hover:bg-slate-100 text-blue-600 border border-slate-200 rounded-full flex items-center justify-center gap-1.5 transition-colors cursor-pointer shadow-2xs"
            >
              <span>Xem tài liệu của tôi</span>
              <ArrowUpRight className="w-3.5 h-3.5" />
            </button>
          </div>
        </div>
        <div role="tablist" aria-label="Hồ sơ & Cài đặt" className="flex gap-2 mt-6 pt-4 border-t border-slate-100">
          {([
            ['info', 'Hồ sơ cá nhân'],
            ['activity', 'Nhật ký hoạt động'],
          ] as const).map(([tab, label]) => (
            <button key={tab} type="button" role="tab" aria-selected={activeTab === tab}
              onClick={() => onTabChange(tab)}
              className={`px-3.5 py-1.5 rounded-full text-xs font-semibold transition-colors cursor-pointer ${activeTab === tab
                ? 'bg-blue-50 text-blue-700 border border-blue-200'
                : 'text-slate-600 hover:bg-slate-100 border border-transparent'}`}>
              {label}
            </button>
          ))}
        </div>
      </div>

      {activeTab === 'info' && <OwnProfileForm onSaved={me => onUpdateProfile({
        fullName: [me.firstName, me.lastName].join(' ').trim(), phone: me.phoneNumber ?? '',
        jobTitle: me.jobTitle ?? '', location: me.location ?? '', timezone: me.timezone ?? '',
      })} />}

      {/* Tab 2: Storage & Drive Quota */}
      {activeTab === 'storage' && (
        <div className="space-y-6">
          <div className="bg-white rounded-2xl border border-slate-200/90 shadow-xs p-6">
            <div className="flex flex-col sm:flex-row sm:items-center justify-between gap-2 mb-4">
              <div>
                <h3 className="text-base font-bold text-slate-900">
                  Chi tiết phân bổ dung lượng cá nhân
                </h3>
                <p className="text-xs text-slate-500 mt-0.5">
                  Bạn đang sử dụng {currentUser.storageUsedGB} GB trên tổng số {currentUser.storageQuotaGB} GB được cấp phát
                </p>
              </div>
              <span className="text-sm font-bold text-blue-600 bg-blue-50 px-3 py-1 rounded-full border border-blue-200 self-start sm:self-auto">
                {usagePercent}% đã dùng
              </span>
            </div>

            {/* Thanh tiến độ dung lượng thực tế */}
            <div className="w-full h-3.5 bg-slate-100 rounded-full overflow-hidden flex mb-4">
              <div
                style={{ width: `${Math.min(100, Math.max(usagePercent, 2))}%` }}
                className={`h-full transition-all duration-300 ${usagePercent >= 90
                    ? 'bg-rose-500'
                    : usagePercent >= 75
                      ? 'bg-amber-500'
                      : 'bg-blue-600'
                  }`}
                title={`Đã sử dụng: ${currentUser.storageUsedGB} GB (${usagePercent}%)`}
              />
            </div>

            {/* 3 chỉ số thực tế */}
            <div className="grid grid-cols-1 sm:grid-cols-3 gap-3 pt-3 border-t border-slate-100 text-xs">
              <div className="p-3 bg-slate-50/70 rounded-xl border border-slate-100">
                <p className="text-slate-500 text-[11px]">Đã sử dụng</p>
                <p className="text-sm font-bold text-slate-800 mt-0.5">{currentUser.storageUsedGB} GB</p>
              </div>
              <div className="p-3 bg-slate-50/70 rounded-xl border border-slate-100">
                <p className="text-slate-500 text-[11px]">Còn trống khả dụng</p>
                <p className="text-sm font-bold text-emerald-600 mt-0.5">
                  {Math.max(0, Number((currentUser.storageQuotaGB - currentUser.storageUsedGB).toFixed(2)))} GB
                </p>
              </div>
              <div className="p-3 bg-slate-50/70 rounded-xl border border-slate-100">
                <p className="text-slate-500 text-[11px]">Tổng hạn mức được cấp</p>
                <p className="text-sm font-bold text-slate-800 mt-0.5">{currentUser.storageQuotaGB} GB</p>
              </div>
            </div>
          </div>

          <div className="grid grid-cols-1 md:grid-cols-2 gap-5">
            <div className="bg-white rounded-2xl border border-slate-200/90 shadow-xs p-5 flex items-start gap-4">
              <div className="w-10 h-10 rounded-xl bg-blue-50 text-blue-600 flex items-center justify-center shrink-0">
                <HardDrive className="w-5 h-5" />
              </div>
              <div className="flex-1">
                <h4 className="text-sm font-bold text-slate-900">Yêu cầu mở rộng dung lượng cá nhân</h4>
                <p className="text-xs text-slate-500 mt-1">
                  Nếu bạn sắp hết hạn mức {currentUser.storageQuotaGB} GB, gửi yêu cầu đến Quản trị viên phòng ban để nâng cấp.
                </p>
                <button
                  onClick={() => onShowToast('Đã gửi yêu cầu nâng hạn mức đến Department Admin!', 'info')}
                  className="mt-3 px-3 py-1.5 bg-blue-600 hover:bg-blue-700 text-white rounded-lg text-xs font-semibold cursor-pointer"
                >
                  Gửi yêu cầu nâng cấp
                </button>
              </div>
            </div>

            <div className="bg-white rounded-2xl border border-slate-200/90 shadow-xs p-5 flex items-start gap-4">
              <div className="w-10 h-10 rounded-xl bg-red-50 text-red-600 flex items-center justify-center shrink-0">
                <Trash className="w-5 h-5" />
              </div>
              <div className="flex-1">
                <h4 className="text-sm font-bold text-slate-900">Dọn dẹp Thùng rác</h4>
                <p className="text-xs text-slate-500 mt-1">
                  Xóa vĩnh viễn các tệp trong thùng rác để giải phóng ngay dung lượng lưu trữ khả dụng.
                </p>
                <button
                  onClick={() => onShowToast('Thùng rác đã được dọn sạch hoàn toàn!', 'success')}
                  className="mt-3 px-3 py-1.5 bg-white hover:bg-red-50 text-red-600 border border-red-200 rounded-lg text-xs font-semibold cursor-pointer"
                >
                  Dọn sạch thùng rác
                </button>
              </div>
            </div>
          </div>
        </div>
      )}

      {/* Tab 3: Security & Login */}
      {activeTab === 'security' && (
        <div className="space-y-6">
          <div className="bg-white rounded-2xl border border-slate-200/90 shadow-xs p-6 flex items-center justify-between">
            <div className="flex items-center gap-4">
              <div className="w-12 h-12 rounded-xl bg-emerald-50 text-emerald-600 flex items-center justify-center shrink-0">
                <Shield className="w-6 h-6" />
              </div>
              <div>
                <div className="flex items-center gap-2">
                  <h4 className="text-sm font-bold text-slate-900">Xác thực 2 bước (2FA)</h4>
                  <span className="text-[10px] font-bold px-2 py-0.5 rounded-full bg-emerald-100 text-emerald-800">
                    BẬT
                  </span>
                </div>
                <p className="text-xs text-slate-500 mt-1">
                  Bảo vệ tài khoản CloudDMS của bạn bằng mã OTP xác thực qua ứng dụng Authenticator.
                </p>
              </div>
            </div>

            <button
              onClick={() => {
                setTwoFactor(!twoFactor);
                onShowToast(twoFactor ? 'Đã tắt 2FA' : 'Đã kích hoạt 2FA thành công!', 'info');
              }}
              className={`px-4 py-2 rounded-lg text-xs font-semibold transition-colors cursor-pointer ${twoFactor
                  ? 'bg-slate-100 text-slate-700 hover:bg-slate-200'
                  : 'bg-emerald-600 text-white hover:bg-emerald-700'
                }`}
            >
              {twoFactor ? 'Quản lý 2FA' : 'Bật 2FA ngay'}
            </button>
          </div>

          <ChangePasswordForm />
        </div>
      )}

      {/* Tab 4: Activity Log */}
      {activeTab === 'activity' && (
        <div className="bg-white rounded-2xl border border-slate-200/90 shadow-xs p-6">
          <div className="flex items-center justify-between mb-4 pb-2 border-b border-slate-100">
            <div>
              <h3 className="text-base font-bold text-slate-900 mb-0.5">Nhật ký hoạt động tài khoản</h3>
              <p className="text-xs text-slate-500">
                Ghi lại các thao tác tải lên, tải xuống, chia sẻ và cập nhật tài khoản của bạn
              </p>
            </div>
            {activities.length > 0 && (
              <span className="text-xs font-semibold px-2.5 py-1 bg-slate-100 text-slate-600 rounded-full">
                {activities.length} bản ghi
              </span>
            )}
          </div>

          {activities.length === 0 ? (
            <div className="py-12 text-center space-y-3">
              <div className="w-12 h-12 rounded-full bg-slate-100 text-slate-400 flex items-center justify-center mx-auto">
                <Activity className="w-6 h-6" />
              </div>
              <p className="text-sm font-semibold text-slate-700">Chưa có hoạt động nào được ghi nhận</p>
              <p className="text-xs text-slate-400 max-w-sm mx-auto">
                Khi bạn tải lên, tải xuống, tạo thư mục hoặc cập nhật thông tin cá nhân, lịch sử thao tác sẽ được hiển thị tại đây.
              </p>
            </div>
          ) : (
            <div className="divide-y divide-slate-100 text-xs">
              {activities.map((act) => (
                <div key={act.id} className="py-3.5 flex items-center justify-between gap-4">
                  <div className="flex items-center gap-3">
                    <div className="w-8 h-8 rounded-lg bg-blue-50 text-blue-600 flex items-center justify-center shrink-0">
                      <Activity className="w-4 h-4" />
                    </div>
                    <div>
                      <p className="font-semibold text-slate-900">
                        {act.action === 'upload' && 'Tải lên tài liệu: '}
                        {act.action === 'download' && 'Tải xuống tệp: '}
                        {act.action === 'share' && 'Thao tác tệp / thư mục: '}
                        {act.action === 'delete' && 'Xóa tài liệu: '}
                        {act.action === 'edit_profile' && 'Cập nhật hồ sơ: '}
                        {act.action === 'update_quota' && 'Điều chỉnh hạn mức: '}
                        <span className="text-blue-600">{act.targetName}</span>
                      </p>
                      <p className="text-[11px] text-slate-400 mt-0.5">
                        {act.device}
                      </p>
                    </div>
                  </div>
                  <span className="text-slate-400 text-[11px] shrink-0">{act.timestamp}</span>
                </div>
              ))}
            </div>
          )}
        </div>
      )}
    </div>
  );
};
