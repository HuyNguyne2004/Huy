export const PASSWORD_MIN = 8;
export const PASSWORD_MAX = 20;

export function validateInvitationPassword(password: string, confirm: string): string | null {
  if (password.length < PASSWORD_MIN) return `Mật khẩu phải có ít nhất ${PASSWORD_MIN} ký tự.`;
  if (password.length > PASSWORD_MAX) return `Mật khẩu không được vượt quá ${PASSWORD_MAX} ký tự.`;
  if (password !== confirm) return 'Mật khẩu xác nhận không khớp.';
  return null;
}

export interface PasswordChecks {
  length: boolean;
  uppercase: boolean;
  lowercase: boolean;
  number: boolean;
  special: boolean;
}

export function getPasswordStrength(password: string): { checks: PasswordChecks; score: number } {
  const checks: PasswordChecks = {
    length: password.length >= PASSWORD_MIN && password.length <= PASSWORD_MAX,
    uppercase: /[A-Z]/.test(password),
    lowercase: /[a-z]/.test(password),
    number: /[0-9]/.test(password),
    special: /[^A-Za-z0-9]/.test(password),
  };
  return { checks, score: Object.values(checks).filter(Boolean).length };
}
