import React from 'react';
import { GoogleDriveUploadWidget } from './GoogleDriveUploadWidget';

/**
 * LargeUploadPanel — Floating Upload Manager chuẩn Google Drive,
 * quản lý toàn bộ các tiến trình upload trong toàn bộ hệ thống.
 */
export const LargeUploadPanel: React.FC = () => {
  return <GoogleDriveUploadWidget />;
};

export { GoogleDriveUploadWidget };
export default LargeUploadPanel;
