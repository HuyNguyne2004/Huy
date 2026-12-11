import React, { useId, useRef, useState } from 'react';
import { Eye, EyeOff, KeyRound, Loader2 } from 'lucide-react';
import { useAuth } from '@/context/AuthContext';
import { changeOwnPassword } from './profileApi';
import { profileButton, profileCard, profileInput, profileLabel } from './profileStyles';

const labels = { currentPassword: 'Mật khẩu hiện tại', newPassword: 'Mật khẩu mới', confirmation: 'Xác nhận mật khẩu mới' };
type Field = keyof typeof labels;
const empty = { currentPassword: '', newPassword: '', confirmation: '' };
const errorMessages: Record<string, string> = {
  password_mismatch: 'Mật khẩu hiện tại không đúng.',
  password_policy: 'Mật khẩu mới phải có độ dài từ 12 đến 72 byte UTF-8.',
  identity_no_password: 'Tài khoản này chưa có mật khẩu. Vui lòng dùng phương thức đăng nhập hiện tại hoặc liên hệ quản trị viên.',
  authentication_failed: 'Yêu cầu đổi mật khẩu đang bị giới hạn hoặc không thể xác thực. Vui lòng thử lại sau.',
};

export function ChangePasswordForm() {
  const { logout } = useAuth();
  const id = useId();
  const [values, setValues] = useState(empty);
  const [visible, setVisible] = useState<Record<Field, boolean>>({ currentPassword: false, newPassword: false, confirmation: false });
  const [saving, setSaving] = useState(false);
  const [completed, setCompleted] = useState(false);
  const [error, setError] = useState('');
  const busy = useRef(false);

  const submit = async (event: React.FormEvent) => {
    event.preventDefault();
    if (busy.current || completed) return;
    setError('');
    if (!values.currentPassword || !values.newPassword || !values.confirmation) {
      setError('Vui lòng nhập đầy đủ mật khẩu hiện tại, mật khẩu mới và xác nhận.'); return;
    }
    const bytes = new TextEncoder().encode(values.newPassword).length;
    if (bytes < 12 || bytes > 72) { setError(errorMessages.password_policy); return; }
    if (values.newPassword !== values.confirmation) { setError('Xác nhận mật khẩu mới không khớp.'); return; }
    busy.current = true; setSaving(true);
    try {
      await changeOwnPassword({ currentPassword: values.currentPassword, newPassword: values.newPassword });
      setValues(empty); setCompleted(true);
      // Auth has already invalidated existing sessions. Clear local/cross-tab auth state too.
      try { await logout(); }
      catch { setError('Mật khẩu đã đổi thành công. Vui lòng đăng xuất và đăng nhập lại.'); }
    } catch (failure) {
      const code = failure instanceof Error ? failure.message : '';
      setError(errorMessages[code] ?? 'Không thể đổi mật khẩu lúc này. Vui lòng thử lại.');
    } finally { busy.current = false; setSaving(false); }
  };

  return <section className={profileCard} aria-labelledby={`${id}-heading`}>
    <div className="flex items-center gap-2.5 border-b border-slate-100 px-4 py-3.5">
      <div className="flex h-8 w-8 shrink-0 items-center justify-center rounded-xl bg-blue-50 text-blue-600"><KeyRound className="h-4 w-4" /></div>
      <div><h3 id={`${id}-heading`} className="text-sm font-bold text-slate-900">Đổi mật khẩu</h3>
        <p className="mt-0.5 text-[11px] text-slate-500">Sau khi đổi mật khẩu, bạn sẽ được đăng xuất và cần đăng nhập lại.</p></div>
    </div>
    <form onSubmit={submit} className="space-y-3.5 p-4">
      {error && <p role="alert" className="rounded-lg border border-rose-100 bg-rose-50 px-3 py-2 text-xs text-rose-700">{error}</p>}
      {completed && <p role="status" className="rounded-lg bg-emerald-50 px-3 py-2 text-xs text-emerald-700">Đổi mật khẩu thành công. Vui lòng đăng nhập lại.</p>}
      <fieldset disabled={saving || completed} className="grid max-w-2xl grid-cols-1 gap-3 sm:grid-cols-2">
        {(Object.keys(labels) as Field[]).map(field => <div key={field} className={field === 'currentPassword' ? 'sm:col-span-2 sm:max-w-xs' : ''}>
          <label htmlFor={`${id}-${field}`} className={profileLabel}>{labels[field]}</label>
          <div className="relative mt-1.5">
            <input id={`${id}-${field}`} name={field} type={visible[field] ? 'text' : 'password'} required
              autoComplete={field === 'currentPassword' ? 'current-password' : 'new-password'}
              value={values[field]} className={`${profileInput} pr-10`}
              onChange={e => { setError(''); setValues({ ...values, [field]: e.target.value }); }} />
            <button type="button" aria-label={`${visible[field] ? 'Ẩn' : 'Hiện'} ${labels[field].toLowerCase()}`}
              aria-pressed={visible[field]} onClick={() => setVisible({ ...visible, [field]: !visible[field] })}
              className="absolute inset-y-0 right-0 flex w-9 items-center justify-center rounded-r-lg text-slate-400 hover:text-slate-700">
              {visible[field] ? <EyeOff className="h-3.5 w-3.5" /> : <Eye className="h-3.5 w-3.5" />}
            </button>
          </div>
        </div>)}
      </fieldset>
      <p className="text-[11px] text-slate-500">Mật khẩu mới: 12–72 byte UTF-8; ký tự có dấu có thể chiếm nhiều byte.</p>
      <div className="border-t border-slate-100 pt-3">
        <button type="submit" disabled={saving || completed} className={profileButton}>
          {saving ? <Loader2 className="h-3.5 w-3.5 animate-spin" /> : <KeyRound className="h-3.5 w-3.5" />}
          {saving ? 'Đang đổi mật khẩu...' : 'Đổi mật khẩu'}
        </button>
      </div>
    </form>
  </section>;
}
