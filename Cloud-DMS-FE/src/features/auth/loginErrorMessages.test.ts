import { describe, it, expect } from 'vitest';
import { loginErrorMessage } from './loginErrorMessages';

describe('loginErrorMessage', () => {
  it('dịch mã tài khoản chưa được cấp quyền', () => {
    expect(loginErrorMessage('google_not_provisioned'))
      .toBe('Tài khoản Google này chưa được cấp quyền, vui lòng liên hệ quản trị viên.');
  });

  it('dịch mã hệ thống chưa sẵn sàng', () => {
    expect(loginErrorMessage('auth_unavailable'))
      .toBe('Hệ thống xác thực chưa sẵn sàng. Vui lòng thử lại sau.');
  });

  it('không in nguyên văn mã lạ do URL cung cấp', () => {
    const crafted = 'Tài khoản của bạn bị khoá, gọi 0900-000-000 để mở';
    expect(loginErrorMessage(crafted)).toBe('Đăng nhập không thành công. Vui lòng thử lại.');
  });

  it('trả fallback cho prototype pollution key', () => {
    expect(loginErrorMessage('__proto__')).toBe('Đăng nhập không thành công. Vui lòng thử lại.');
    expect(loginErrorMessage('constructor')).toBe('Đăng nhập không thành công. Vui lòng thử lại.');
  });

  it('trả null khi không có mã hoặc mã rỗng', () => {
    expect(loginErrorMessage(null)).toBeNull();
    expect(loginErrorMessage('')).toBeNull();
  });
});
