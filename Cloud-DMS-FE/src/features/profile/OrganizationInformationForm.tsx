import React, { useEffect, useRef, useState } from 'react';
import { useAuth } from '@/context/AuthContext';
import { getOrganizationInformation, saveOrganizationInformation, OrganizationInformation, OrganizationKind } from './profileApi';
import { Building2, Loader2, Save } from 'lucide-react';
import { profileButton, profileCard, profileInput, profileLabel } from './profileStyles';

export function OrganizationInformationForm({ kind, onSaved }: { kind: OrganizationKind; onSaved?: () => Promise<void> }) {
  const { updateUser } = useAuth();
  const [value, setValue] = useState<OrganizationInformation | null>(null);
  const [loading, setLoading] = useState(true);
  const [saving, setSaving] = useState(false);
  const busy = useRef(false);
  const [error, setError] = useState('');
  const [message, setMessage] = useState('');
  const load = async () => {
    setLoading(true); setError('');
    try { setValue(await getOrganizationInformation(kind)); }
    catch (e) { setError(e instanceof Error ? e.message : 'Không thể tải thông tin.'); }
    finally { setLoading(false); }
  };
  useEffect(() => { let active = true; setLoading(true); setValue(null); setError(''); setMessage('');
    getOrganizationInformation(kind).then(v => { if (active) setValue(v); })
      .catch(e => { if (active) setError(e instanceof Error ? e.message : 'Không thể tải thông tin.'); })
      .finally(() => { if (active) setLoading(false); }); return () => { active = false; }; }, [kind]);
  const save = async (e: React.FormEvent) => {
    e.preventDefault(); if (!value || busy.current) return;
    busy.current = true; setSaving(true); setError(''); setMessage('');
    try {
      const saved = await saveOrganizationInformation(kind, value); setValue(saved);
      if (kind === 'tenant') updateUser({ tenantName: saved.name });
      setMessage('Đã lưu thông tin.');
      try { await onSaved?.(); } catch { setError('Đã lưu thông tin. Vui lòng tải lại để cập nhật màn hình tổng quan.'); }
    } catch (e) { setError(e instanceof Error ? e.message : 'Không thể lưu thông tin.'); }
    finally { busy.current = false; setSaving(false); }
  };
  return <section className={profileCard}>
    <div className="flex items-center gap-2.5 border-b border-slate-100 px-4 py-3.5">
      <div className="flex h-8 w-8 items-center justify-center rounded-xl bg-blue-50 text-blue-600"><Building2 className="h-4 w-4" /></div>
      <h3 className="text-sm font-bold text-slate-900">{kind === 'tenant' ? 'Thông tin doanh nghiệp' : 'Thông tin phòng ban'}</h3>
    </div>
    <div className="space-y-3.5 p-4">
    {error && <p role="alert" className="rounded-lg bg-rose-50 px-3 py-2 text-xs text-rose-700">{error}</p>}
    {message && <p role="status" className="rounded-lg bg-emerald-50 px-3 py-2 text-xs text-emerald-700">{message}</p>}
    {loading ? <p className="text-xs text-slate-500">Đang tải thông tin...</p> : !value ? <button onClick={load} className={profileButton}>Thử lại</button> :
      <form onSubmit={save} className="space-y-3.5">
        <label className={`${profileLabel} max-w-xs`}>Mã định danh<input className={`${profileInput} bg-slate-50 text-slate-500`} value={value.code} readOnly /></label>
        <fieldset disabled={saving} className="max-w-2xl space-y-3">
          <label className={profileLabel}>Tên<input className={profileInput} required maxLength={200} value={value.name} onChange={e => { setMessage(''); setValue({ ...value, name: e.target.value }); }} /></label>
          <label className={profileLabel}>Mô tả<textarea rows={3} className={`${profileInput} h-auto min-h-20 resize-y py-2`} maxLength={500} value={value.description ?? ''} onChange={e => { setMessage(''); setValue({ ...value, description: e.target.value || null }); }} /></label>
        </fieldset>
        <div className="border-t border-slate-100 pt-3"><button type="submit" disabled={saving} className={profileButton}>
          {saving ? <Loader2 className="h-3.5 w-3.5 animate-spin" /> : <Save className="h-3.5 w-3.5" />}
          {saving ? 'Đang lưu...' : 'Lưu thông tin'}</button></div>
      </form>}
    </div>
  </section>;
}
