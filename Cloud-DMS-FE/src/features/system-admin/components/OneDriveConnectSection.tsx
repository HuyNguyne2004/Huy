import React, { useEffect, useRef, useState } from 'react';
import { Loader2, AlertCircle } from 'lucide-react';
import { exchangeOneDriveCodeApi, getOneDriveOAuthConfigApi } from '../api/systemAdminCommands';
import { createPkcePair, randomState } from '../utils/oauthPkce';

interface OneDriveConnectSectionProps {
  providerName?: string;
  onSuccess: (message: string) => void;
  reconnect?: { providerId: string; accountEmail: string | null };
}

export const OneDriveConnectSection: React.FC<OneDriveConnectSectionProps> = ({ providerName, onSuccess, reconnect }) => {
  const [configured, setConfigured] = useState<boolean | null>(null);
  const [clientId, setClientId] = useState<string | null>(null);
  const [isExchanging, setIsExchanging] = useState(false);
  const [error, setError] = useState<string | null>(null);

  const verifierRef = useRef<string | null>(null);
  const stateRef = useRef<string | null>(null);
  const lastCodeRef = useRef<string | null>(null);

  useEffect(() => {
    getOneDriveOAuthConfigApi()
      .then((cfg) => {
        setConfigured(!!cfg?.configured && !!cfg?.clientId);
        setClientId(cfg?.clientId || null);
      })
      .catch(() => {
        setConfigured(false);
        setClientId(null);
      });
  }, []);

  useEffect(() => {
    const handleMessage = async (event: MessageEvent) => {
      if (event.data?.type === 'ONEDRIVE_AUTH_CODE' && event.data.code) {
        if (!event.data.state || !stateRef.current || event.data.state !== stateRef.current) {
          return;
        }
        const code = event.data.code;
        if (lastCodeRef.current === code) return;
        lastCodeRef.current = code;

        const redirectUri = window.location.origin + '/oauth/onedrive/callback';
        const codeVerifier = verifierRef.current || '';

        setIsExchanging(true);
        setError(null);
        try {
          const res = await exchangeOneDriveCodeApi({
            code,
            redirectUri,
            codeVerifier,
            providerName: providerName?.trim() || undefined,
            reconnectProviderId: reconnect?.providerId,
          });

          if (res.success) {
            onSuccess(`Đã kết nối thành công kho lưu trữ ${providerName || res.accountEmail || 'Microsoft OneDrive'} (${res.accountEmail || ''})`);
          } else {
            setError(res.message || 'Lỗi khi xác thực mã với Microsoft.');
          }
        } catch (err: any) {
          setError(err?.response?.data?.message || err?.message || 'Lỗi khi gửi mã xác thực lên máy chủ.');
        } finally {
          verifierRef.current = null;
          stateRef.current = null;
          setIsExchanging(false);
        }
      } else if (event.data?.type === 'ONEDRIVE_AUTH_ERROR') {
        setError(`Đăng nhập Microsoft thất bại: ${event.data.error || 'Bị từ chối'}`);
      }
    };

    window.addEventListener('message', handleMessage);
    return () => window.removeEventListener('message', handleMessage);
  }, [providerName, reconnect, onSuccess]);

  const handleLogin = async () => {
    if (!clientId) return;

    const { verifier, challenge } = await createPkcePair();
    const state = randomState();
    verifierRef.current = verifier;
    stateRef.current = state;

    const redirectUri = window.location.origin + '/oauth/onedrive/callback';
    const authUrl = `https://login.microsoftonline.com/consumers/oauth2/v2.0/authorize?client_id=${encodeURIComponent(
      clientId,
    )}&response_type=code&redirect_uri=${encodeURIComponent(redirectUri)}&response_mode=query&scope=${encodeURIComponent(
      'offline_access Files.ReadWrite User.Read',
    )}&prompt=consent&code_challenge=${encodeURIComponent(challenge)}&code_challenge_method=S256&state=${encodeURIComponent(state)}`;

    const width = 600;
    const height = 700;
    const left = window.screenX + (window.outerWidth - width) / 2;
    const top = window.screenY + (window.outerHeight - height) / 2;

    window.open(authUrl, 'MicrosoftOneDriveAuth', `width=${width},height=${height},left=${left},top=${top},status=no,resizable=yes`);
  };

  if (configured === null) {
    return <div className="text-xs text-slate-400">Đang kiểm tra cấu hình Microsoft OAuth...</div>;
  }

  if (!configured) {
    return (
      <div className="p-3.5 bg-amber-50 border border-amber-200 rounded-xl text-xs text-amber-800 flex items-start gap-2">
        <AlertCircle className="w-4 h-4 shrink-0 mt-0.5" />
        <span>Hệ thống chưa cấu hình Microsoft OAuth App. Vui lòng liên hệ quản trị viên hạ tầng để thiết lập trước khi kết nối OneDrive.</span>
      </div>
    );
  }

  return (
    <div className="space-y-3">
      {reconnect && (
        <p className="text-[11px] text-slate-500">
          Đăng nhập lại bằng tài khoản: <strong>{reconnect.accountEmail || 'không rõ'}</strong>
        </p>
      )}
      <button
        type="button"
        onClick={handleLogin}
        disabled={isExchanging}
        className="inline-flex items-center gap-2 px-3.5 py-2 bg-[#0078d4] hover:bg-[#006cbd] active:bg-[#005a9e] text-white rounded-lg text-xs font-semibold shadow-sm transition-all disabled:opacity-50 cursor-pointer"
      >
        {isExchanging ? <Loader2 className="w-3.5 h-3.5 animate-spin" /> : null}
        <span>{isExchanging ? 'Đang xác thực...' : 'Đăng nhập Microsoft'}</span>
      </button>
      {error && (
        <div className="p-3 bg-rose-50 border border-rose-200 rounded-lg text-xs text-rose-900 flex items-start gap-2">
          <AlertCircle className="w-4 h-4 shrink-0 mt-0.5" />
          <span>{error}</span>
        </div>
      )}
    </div>
  );
};
