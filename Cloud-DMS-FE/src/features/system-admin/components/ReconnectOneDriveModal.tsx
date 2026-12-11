import React from 'react';
import { X, RefreshCw } from 'lucide-react';
import { OneDriveConnectSection } from './OneDriveConnectSection';

interface ReconnectOneDriveModalProps {
  isOpen: boolean;
  onClose: () => void;
  onSuccess: (message: string) => void;
  providerId: string;
  providerName: string;
  accountEmail: string | null;
}

export const ReconnectOneDriveModal: React.FC<ReconnectOneDriveModalProps> = ({
  isOpen,
  onClose,
  onSuccess,
  providerId,
  providerName,
  accountEmail,
}) => {
  if (!isOpen) return null;

  return (
    <div className="fixed inset-0 z-50 flex items-center justify-center bg-slate-900/40 p-4">
      <div className="w-full max-w-md bg-white rounded-2xl shadow-xl p-5">
        <div className="flex items-center justify-between">
          <div className="flex items-center gap-2">
            <RefreshCw className="w-4 h-4 text-blue-600" />
            <h3 className="text-sm font-bold text-slate-900">Kết nối lại kho OneDrive</h3>
          </div>
          <button onClick={onClose} className="p-1 rounded-full text-slate-400 hover:bg-slate-100 cursor-pointer">
            <X className="w-4 h-4" />
          </button>
        </div>

        <div className="mt-4">
          <OneDriveConnectSection
            providerName={providerName}
            onSuccess={(message) => {
              onSuccess(message);
              onClose();
            }}
            reconnect={{ providerId, accountEmail }}
          />
        </div>
      </div>
    </div>
  );
};
