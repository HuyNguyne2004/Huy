import React, { useEffect, useRef, useState } from 'react';
import { useAuth } from '@/context/AuthContext';
import { getMeApi } from '@/features/auth/api/authApi';
import { mapMe } from '@/features/auth/mapMe';
import { MeResponse } from '@/types/auth.types';
import { ProfileFields, saveOwnProfile } from './profileApi';
import { UserRound, Save, Loader2 } from 'lucide-react';
import { ChangePasswordForm } from './ChangePasswordForm';
import { profileButton, profileCard, profileInput, profileLabel } from './profileStyles';

const fields = [
  ['firstName', 'Họ', 100], ['lastName', 'Tên đệm và tên', 100], ['phoneNumber', 'Số điện thoại', 25],
  ['location', 'Địa chỉ', 100],
] as const;
// Keep hidden jobTitle/timezone values in the existing PUT contract; editing visible fields must not clear them.
const extract = (me: MeResponse): ProfileFields => ({ firstName: me.firstName, lastName: me.lastName,
  phoneNumber: me.phoneNumber ?? null, jobTitle: me.jobTitle ?? null, location: me.location ?? null, timezone: me.timezone ?? null });

export function OwnProfileForm({ onSaved }: { onSaved?: (me: MeResponse) => void }) {
  const { updateUser } = useAuth();
  const [me, setMe] = useState<MeResponse | null>(null);
  const [form, setForm] = useState<ProfileFields | null>(null);
  const [loading, setLoading] = useState(true);
  const [saving, setSaving] = useState(false);
  const busy = useRef(false);
  const [message, setMessage] = useState('');
  const [error, setError] = useState('');
  const load = async () => {
    setLoading(true); setError('');
    try { const value = await getMeApi(); setMe(value); setForm(extract(value)); }
    catch (e) { setError(e instanceof Error ? e.message : 'Không thể tải hồ sơ.'); }
    finally { setLoading(false); }
  };
  useEffect(() => { let active = true; getMeApi().then(value => {
    if (active) { setMe(value); setForm(extract(value)); }
  }).catch(e => { if (active) setError(e instanceof Error ? e.message : 'Không thể tải hồ sơ.'); })
    .finally(() => { if (active) setLoading(false); }); return () => { active = false; }; }, []);
  const save = async (e: React.FormEvent) => {
    e.preventDefault(); if (!form || busy.current) return;
    busy.current = true; setSaving(true); setError(''); setMessage('');
    try {
      await saveOwnProfile(form);
      setMessage('Đã lưu hồ sơ cá nhân.');
      try {
        const saved = await getMeApi();
        setMe(saved); setForm(extract(saved)); updateUser(mapMe(saved)); onSaved?.(saved);
      } catch {
        setError('Hồ sơ đã được lưu. Không thể tải lại thông tin; vui lòng tải lại trang.');
      }
    } catch (e) { setError(e instanceof Error ? e.message : 'Không thể lưu hồ sơ.'); }
    finally { busy.current = false; setSaving(false); }
  };
  return <div className="w-full max-w-3xl space-y-4">
    <section className={profileCard}>
      <div className="flex items-center gap-2.5 border-b border-slate-100 px-4 py-3.5">
        <div className="flex h-8 w-8 items-center justify-center rounded-xl bg-blue-50 text-blue-600"><UserRound className="h-4 w-4" /></div>
        <div><h3 className="text-sm font-bold text-slate-900">Hồ sơ cá nhân</h3>
          <p className="mt-0.5 text-[11px] text-slate-500">Cập nhật thông tin liên hệ của bạn</p></div>
      </div>
      <div className="space-y-3.5 p-4">
        {error && <p role="alert" className="rounded-lg bg-rose-50 px-3 py-2 text-xs text-rose-700">{error}</p>}
        {message && <p role="status" className="rounded-lg bg-emerald-50 px-3 py-2 text-xs text-emerald-700">{message}</p>}
        {loading ? <p className="flex items-center gap-2 text-xs text-slate-500"><Loader2 className="h-3.5 w-3.5 animate-spin" />Đang tải hồ sơ...</p> : !form ? <button type="button" onClick={load} className={profileButton}>Thử lại</button> :
      <form onSubmit={save} className="space-y-3.5">
        <fieldset disabled={saving} className="grid max-w-2xl grid-cols-1 gap-3 sm:grid-cols-2">
          <label className={`${profileLabel} sm:col-span-2 sm:max-w-xs`}>Email<input className={`${profileInput} bg-slate-50 text-slate-500`} value={me?.email ?? ''} readOnly /></label>
          {fields.map(([key, label, max]) => <label key={key} className={profileLabel}>{label}
            <input className={profileInput} name={key} maxLength={max}
              required={key === 'firstName' || key === 'lastName'} value={form[key] ?? ''}
              onChange={e => { setMessage(''); setForm({ ...form, [key]: key === 'firstName' || key === 'lastName' ? e.target.value : e.target.value || null }); }} />
          </label>)}
        </fieldset>
        <div className="border-t border-slate-100 pt-3"><button type="submit" disabled={saving} className={profileButton}>
          {saving ? <Loader2 className="h-3.5 w-3.5 animate-spin" /> : <Save className="h-3.5 w-3.5" />}
          {saving ? 'Đang lưu...' : 'Lưu hồ sơ'}</button></div>
      </form>}
      </div>
    </section>
    <ChangePasswordForm />
  </div>;
}
