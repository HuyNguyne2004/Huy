import React, { useState } from 'react';
import {
  X,
  Crown,
  Mail,
  UserCheck,
  Loader2,
  CheckCircle2,
  AlertTriangle,
  FolderSync,
  HardDrive,
  UserPlus,
  ArrowRight,
  Info
} from 'lucide-react';
import { Department, TenantUser, ReplacePendingDepartmentLeadResultDto } from '@/features/tenants/types';
import { replacePendingDepartmentLeadApi } from '@/features/tenants/api/tenantCommands';
import apiClient from '@/api/axiosClient';
import { formatBytes } from '@/features/department-admin/utils/quotaUtils';

interface ReplacePendingDepartmentLeadModalProps {
  isOpen: boolean;
  onClose: () => void;
  department: Department | null;
  tenantId: string;
  users?: TenantUser[];
  onSuccess: (result: ReplacePendingDepartmentLeadResultDto) => void;
}

type SuccessionMode = 'INTERNAL_PROMOTION' | 'INVITE_EMAIL';

export const ReplacePendingDepartmentLeadModal: React.FC<ReplacePendingDepartmentLeadModalProps> = ({
  isOpen,
  onClose,
  department,
  tenantId,
  users = [],
  onSuccess,
}) => {
  const [mode, setMode] = useState<SuccessionMode>('INTERNAL_PROMOTION');
  const [targetUserId, setTargetUserId] = useState<string>('');
  const [newAdminEmail, setNewAdminEmail] = useState('');
  const [newAdminFirstName, setNewAdminFirstName] = useState('');
  const [newAdminLastName, setNewAdminLastName] = useState('');
  const [newAdminPhoneNumber, setNewAdminPhoneNumber] = useState('');
  const [note, setNote] = useState('');

  const [isLoading, setIsLoading] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const [result, setResult] = useState<ReplacePendingDepartmentLeadResultDto | null>(null);

  const [liveEmployees, setLiveEmployees] = useState<TenantUser[]>([]);
  const [isLoadingEmployees, setIsLoadingEmployees] = useState(false);

  React.useEffect(() => {
    if (!isOpen || !department?.id) return;

    let isMounted = true;
    setIsLoadingEmployees(true);

    apiClient
      .get(`/tenants/${tenantId}/users`, {
        params: {
          TenantId: tenantId,
          DepartmentId: department.id,
          IsActive: true,
          PageSize: 100,
        },
      })
      .then((res: any) => {
        if (!isMounted) return;
        const raw = res?.value || res?.data || res;
        const items = raw?.items || (Array.isArray(raw) ? raw : []);
        if (Array.isArray(items)) {
          const filtered: TenantUser[] = items
            .filter((u: any) => {
              const isActive = u.isActive !== false;
              const hasAdminRole = Array.isArray(u.roles) && u.roles.some((r: string) => r.includes('Admin'));
              return isActive && !hasAdminRole;
            })
            .map((u: any) => ({
              id: u.id,
              name: u.fullName || `${u.firstName || ''} ${u.lastName || ''}`.trim() || u.email,
              email: u.email,
              department: u.departmentName || department.name,
              role: Array.isArray(u.roles) && u.roles.length > 0 ? u.roles.join(', ') : 'Employee',
              status: 'Active',
              lastActive: 'Just now',
            }));

          setLiveEmployees(filtered);
        }
      })
      .catch((err) => {
        console.warn('Không thể tải danh sách nhân viên từ DB, dùng danh sách dự phòng:', err);
      })
      .finally(() => {
        if (isMounted) setIsLoadingEmployees(false);
      });

    return () => {
      isMounted = false;
    };
  }, [isOpen, department?.id, tenantId]);

  if (!isOpen || !department) return null;

  const departmentEmployees = liveEmployees.length > 0
    ? liveEmployees
    : users.filter(
        (u) =>
          u.department?.toLowerCase() === department.name.toLowerCase() &&
          !u.role?.toLowerCase().includes('admin')
      );

  const handleSubmit = async (e: React.FormEvent) => {
    e.preventDefault();
    setError(null);

    if (mode === 'INTERNAL_PROMOTION') {
      if (!targetUserId) {
        setError('Vui lòng chọn một nhân viên trong phòng ban để bổ nhiệm làm Trưởng phòng.');
        return;
      }
    } else {
      if (!newAdminEmail.trim() || !newAdminEmail.includes('@')) {
        setError('Vui lòng nhập địa chỉ Email hợp lệ của Trưởng phòng mới.');
        return;
      }
      if (!newAdminFirstName.trim() || !newAdminLastName.trim()) {
        setError('Vui lòng nhập đầy đủ Họ và Tên của Trưởng phòng mới.');
        return;
      }
    }

    setIsLoading(true);

    try {
      const payload = {
        departmentId: department.id,
        targetUserId: mode === 'INTERNAL_PROMOTION' ? targetUserId : null,
        newAdminEmail: mode === 'INVITE_EMAIL' ? newAdminEmail.trim() : null,
        newAdminFirstName: mode === 'INVITE_EMAIL' ? newAdminFirstName.trim() : null,
        newAdminLastName: mode === 'INVITE_EMAIL' ? newAdminLastName.trim() : null,
        newAdminPhoneNumber: mode === 'INVITE_EMAIL' && newAdminPhoneNumber.trim() ? newAdminPhoneNumber.trim() : null,
        note: note.trim() || null,
      };

      const res = await replacePendingDepartmentLeadApi(tenantId, department.id, payload);
      setResult(res);
      onSuccess(res);
    } catch (err: any) {
      console.error('Lỗi khi thay thế Trưởng phòng chờ kích hoạt:', err);
      const apiError = err?.response?.data?.errors?.[0] || err?.response?.data?.message || err?.message || 'Đã xảy ra lỗi trong quá trình xử lý.';
      setError(apiError);
    } finally {
      setIsLoading(false);
    }
  };

  const handleClose = () => {
    if (isLoading) return;
    setResult(null);
    setError(null);
    setTargetUserId('');
    setNewAdminEmail('');
    setNewAdminFirstName('');
    setNewAdminLastName('');
    setNewAdminPhoneNumber('');
    setNote('');
    setMode('INTERNAL_PROMOTION');
    onClose();
  };

  return (
    <div className="fixed inset-0 z-50 flex items-center justify-center p-4 bg-slate-900/60 backdrop-blur-xs animate-in fade-in duration-200">
      <div className="bg-white rounded-2xl shadow-xl border border-slate-200/80 w-full max-w-xl overflow-hidden flex flex-col max-h-[92vh]">
        {/* Header */}
        <div className="px-6 py-4.5 border-b border-slate-100 flex items-center justify-between bg-gradient-to-r from-blue-50/70 to-indigo-50/50">
          <div className="flex items-center gap-3">
            <div className="w-10 h-10 rounded-xl bg-blue-600 text-white flex items-center justify-center shadow-sm">
              <Crown className="w-5 h-5 text-amber-300" />
            </div>
            <div>
              <h3 className="text-base font-bold text-slate-900">
                Thay thế Trưởng phòng đang chờ kích hoạt
              </h3>
              <p className="text-xs text-slate-500 font-medium">
                Phòng ban: <strong className="text-blue-700">{department.name}</strong>
              </p>
            </div>
          </div>
          <button
            onClick={handleClose}
            className="p-2 text-slate-400 hover:text-slate-600 rounded-lg hover:bg-white/80 transition-colors"
          >
            <X className="w-5 h-5" />
          </button>
        </div>

        {/* Content */}
        <div className="p-6 overflow-y-auto space-y-5 text-xs">
          {result ? (
            /* Result View */
            <div className="space-y-5 text-center py-4">
              <div className="w-14 h-14 bg-emerald-100 text-emerald-600 rounded-full flex items-center justify-center mx-auto shadow-inner">
                <CheckCircle2 className="w-8 h-8" />
              </div>
              <div>
                <h4 className="text-base font-bold text-slate-900">
                  Thay thế & Chuyển giao thành công!
                </h4>
                <p className="text-xs text-slate-500 mt-1 max-w-md mx-auto">
                  {result.message}
                </p>
              </div>

              <div className="bg-slate-50 p-4 rounded-xl border border-slate-200 text-left space-y-2.5 max-w-md mx-auto">
                <div className="flex justify-between items-center text-xs">
                  <span className="text-slate-500">Trưởng phòng mới:</span>
                  <span className="font-bold text-slate-800">{result.newDepartmentAdminName}</span>
                </div>
                <div className="flex justify-between items-center text-xs">
                  <span className="text-slate-500">Email:</span>
                  <span className="font-mono text-slate-700">{result.newDepartmentAdminEmail}</span>
                </div>
                <div className="flex justify-between items-center text-xs">
                  <span className="text-slate-500">Hình thức kế nhiệm:</span>
                  <span className="font-semibold text-blue-600">
                    {result.isInternalPromotion ? 'Bổ nhiệm nhân sự nội bộ' : 'Mời ứng viên mới qua Gmail'}
                  </span>
                </div>
                <div className="flex justify-between items-center text-xs pt-2 border-t border-slate-200">
                  <span className="text-slate-500">Tệp tin bàn giao:</span>
                  <span className="font-bold text-emerald-600">
                    {result.transferredFoldersCount} thư mục, {result.transferredFilesCount} tệp ({formatBytes(result.transferredQuotaBytes)})
                  </span>
                </div>
              </div>

              <div className="pt-2">
                <button
                  type="button"
                  onClick={handleClose}
                  className="px-6 py-2.5 bg-slate-900 hover:bg-slate-800 text-white font-semibold rounded-xl text-xs transition-colors"
                >
                  Hoàn tất
                </button>
              </div>
            </div>
          ) : (
            /* Form View */
            <form onSubmit={handleSubmit} className="space-y-5">
              
              <div className="p-3.5 bg-blue-50/70 border border-blue-200 rounded-xl text-blue-900 flex items-start gap-3">
                <Info className="w-5 h-5 text-blue-600 shrink-0 mt-0.5" />
                <div className="text-xs leading-relaxed">
                  Thay thế tài khoản Trưởng phòng chưa kích hoạt cũ. Toàn bộ cây thư mục và hạn mức Quota đã bàn giao của Trưởng phòng tiền nhiệm sẽ được chuyển thẳng sang tài khoản mới.
                </div>
              </div>

              {/* Mode Selection */}
              <div className="space-y-2">
                <label className="text-xs font-bold text-slate-700 uppercase tracking-wider block">
                  Hình thức kế nhiệm:
                </label>
                <div className="grid grid-cols-2 gap-3">
                  <div
                    onClick={() => setMode('INTERNAL_PROMOTION')}
                    className={`p-3.5 rounded-xl border cursor-pointer transition-all ${
                      mode === 'INTERNAL_PROMOTION'
                        ? 'border-blue-600 bg-blue-50/40 text-blue-900 ring-2 ring-blue-500/20'
                        : 'border-slate-200 bg-white hover:border-slate-300 text-slate-600'
                    }`}
                  >
                    <div className="flex items-center gap-2 mb-1 font-bold text-xs">
                      <UserCheck className="w-4 h-4 text-blue-600" />
                      <span>Nhân sự nội bộ</span>
                    </div>
                    <p className="text-[11px] text-slate-500">
                      Bổ nhiệm một nhân viên đang làm việc trong phòng ban.
                    </p>
                  </div>

                  <div
                    onClick={() => setMode('INVITE_EMAIL')}
                    className={`p-3.5 rounded-xl border cursor-pointer transition-all ${
                      mode === 'INVITE_EMAIL'
                        ? 'border-blue-600 bg-blue-50/40 text-blue-900 ring-2 ring-blue-500/20'
                        : 'border-slate-200 bg-white hover:border-slate-300 text-slate-600'
                    }`}
                  >
                    <div className="flex items-center gap-2 mb-1 font-bold text-xs">
                      <Mail className="w-4 h-4 text-blue-600" />
                      <span>Mời qua Gmail</span>
                    </div>
                    <p className="text-[11px] text-slate-500">
                      Gửi thư mời kích hoạt tài khoản 48 giờ cho người mới.
                    </p>
                  </div>
                </div>
              </div>

              {/* Sub-form */}
              {mode === 'INTERNAL_PROMOTION' ? (
                <div className="space-y-2">
                  <label className="text-xs font-bold text-slate-700 block">
                    Chọn nhân viên thăng chức Trưởng phòng: <span className="text-rose-500">*</span>
                  </label>
                  {isLoadingEmployees ? (
                    <div className="p-4 border border-slate-200 rounded-xl bg-slate-50 text-center text-slate-500 flex items-center justify-center gap-2">
                      <Loader2 className="w-4 h-4 animate-spin text-blue-600" />
                      <span>Đang nạp danh sách nhân viên từ CSDL...</span>
                    </div>
                  ) : departmentEmployees.length === 0 ? (
                    <div className="p-4 border border-amber-200 rounded-xl bg-amber-50 text-amber-800 text-xs">
                      Phòng ban hiện chưa có nhân viên nào khác. Vui lòng chọn hình thức <strong>Mời qua Gmail</strong>.
                    </div>
                  ) : (
                    <select
                      value={targetUserId}
                      onChange={(e) => setTargetUserId(e.target.value)}
                      className="w-full px-3 py-2 bg-white border border-slate-200 rounded-xl text-xs text-slate-800 focus:outline-hidden focus:ring-2 focus:ring-blue-500/20 focus:border-blue-600"
                    >
                      <option value="">-- Chọn nhân viên trong phòng ban --</option>
                      {departmentEmployees.map((emp) => (
                        <option key={emp.id} value={emp.id}>
                          {emp.name} ({emp.email})
                        </option>
                      ))}
                    </select>
                  )}
                </div>
              ) : (
                <div className="space-y-3 p-4 bg-slate-50/80 rounded-xl border border-slate-200/80">
                  <div className="grid grid-cols-2 gap-3">
                    <div>
                      <label className="text-xs font-semibold text-slate-700 block mb-1">
                        Họ <span className="text-rose-500">*</span>
                      </label>
                      <input
                        type="text"
                        value={newAdminFirstName}
                        onChange={(e) => setNewAdminFirstName(e.target.value)}
                        placeholder="Nguyễn"
                        className="w-full px-3 py-1.5 bg-white border border-slate-200 rounded-lg text-xs"
                      />
                    </div>
                    <div>
                      <label className="text-xs font-semibold text-slate-700 block mb-1">
                        Tên đệm và tên <span className="text-rose-500">*</span>
                      </label>
                      <input
                        type="text"
                        value={newAdminLastName}
                        onChange={(e) => setNewAdminLastName(e.target.value)}
                        placeholder="Văn Bình"
                        className="w-full px-3 py-1.5 bg-white border border-slate-200 rounded-lg text-xs"
                      />
                    </div>
                  </div>

                  <div>
                    <label className="text-xs font-semibold text-slate-700 block mb-1">
                      Email nhận thư mời <span className="text-rose-500">*</span>
                    </label>
                    <input
                      type="email"
                      value={newAdminEmail}
                      onChange={(e) => setNewAdminEmail(e.target.value)}
                      placeholder="truongphong@doanhnghiep.com"
                      className="w-full px-3 py-1.5 bg-white border border-slate-200 rounded-lg text-xs font-mono"
                    />
                  </div>

                  <div>
                    <label className="text-xs font-semibold text-slate-700 block mb-1">
                      Số điện thoại (tùy chọn)
                    </label>
                    <input
                      type="tel"
                      value={newAdminPhoneNumber}
                      onChange={(e) => setNewAdminPhoneNumber(e.target.value)}
                      placeholder="0912 345 678"
                      className="w-full px-3 py-1.5 bg-white border border-slate-200 rounded-lg text-xs"
                    />
                  </div>
                </div>
              )}

              <div>
                <label className="text-xs font-semibold text-slate-700 block mb-1">
                  Ghi chú nội bộ (tùy chọn):
                </label>
                <textarea
                  rows={2}
                  value={note}
                  onChange={(e) => setNote(e.target.value)}
                  placeholder="Ghi chú lý do thay thế nhân sự..."
                  className="w-full px-3 py-1.5 bg-white border border-slate-200 rounded-lg text-xs"
                />
              </div>

              {error && (
                <div className="p-3 bg-rose-50 border border-rose-200 rounded-xl text-rose-700 text-xs flex items-center gap-2">
                  <AlertTriangle className="w-4 h-4 shrink-0" />
                  <span>{error}</span>
                </div>
              )}

              <div className="flex items-center justify-end gap-2 pt-3 border-t border-slate-100">
                <button
                  type="button"
                  onClick={handleClose}
                  className="px-4 py-2 border border-slate-200 text-slate-600 font-semibold rounded-lg hover:bg-slate-50 transition-colors cursor-pointer"
                >
                  Hủy
                </button>
                <button
                  type="submit"
                  disabled={isLoading}
                  className="px-5 py-2 bg-blue-600 hover:bg-blue-700 text-white font-semibold rounded-lg transition-colors flex items-center gap-1.5 shadow-xs cursor-pointer disabled:opacity-50"
                >
                  {isLoading ? (
                    <>
                      <Loader2 className="w-3.5 h-3.5 animate-spin" />
                      <span>Đang xử lý...</span>
                    </>
                  ) : (
                    <>
                      <UserPlus className="w-3.5 h-3.5" />
                      <span>Xác nhận thay thế & Chuyển giao</span>
                    </>
                  )}
                </button>
              </div>
            </form>
          )}
        </div>
      </div>
    </div>
  );
};
