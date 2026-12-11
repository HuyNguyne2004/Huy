const ERROR_MESSAGES: Record<string, string> = {
  google_not_provisioned: 'Tài khoản Google này chưa được cấp quyền, vui lòng liên hệ quản trị viên.',
  auth_unavailable: 'Hệ thống xác thực chưa sẵn sàng. Vui lòng thử lại sau.',
};

const FALLBACK = 'Đăng nhập không thành công. Vui lòng thử lại.';

export function loginErrorMessage(code: string | null): string | null {
  if (!code) return null;
  return Object.hasOwn(ERROR_MESSAGES, code) ? ERROR_MESSAGES[code] : FALLBACK;
}
