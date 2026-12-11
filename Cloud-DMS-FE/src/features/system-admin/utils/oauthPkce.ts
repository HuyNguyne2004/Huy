const PKCE_CHARSET = 'ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789-._~';

function randomCharsetString(length: number, charset: string): string {
  const bytes = crypto.getRandomValues(new Uint8Array(length));
  let out = '';
  for (let i = 0; i < length; i++) {
    out += charset[bytes[i] % charset.length];
  }
  return out;
}

function base64UrlEncode(bytes: ArrayBuffer): string {
  const binary = Array.from(new Uint8Array(bytes), (b) => String.fromCharCode(b)).join('');
  return btoa(binary).replace(/\+/g, '-').replace(/\//g, '_').replace(/=+$/, '');
}

/**
 * Builds a PKCE verifier/challenge pair (RFC 7636). Pass a verifier to reuse an existing one
 * (also used by tests to check against the RFC Appendix B known vector).
 */
export async function createPkcePair(verifier?: string): Promise<{ verifier: string; challenge: string }> {
  const actualVerifier = verifier ?? randomCharsetString(64, PKCE_CHARSET);
  const digest = await crypto.subtle.digest('SHA-256', new TextEncoder().encode(actualVerifier));
  return { verifier: actualVerifier, challenge: base64UrlEncode(digest) };
}

/** Generates a CSRF `state` value of at least 32 random characters, unique per call. */
export function randomState(): string {
  return randomCharsetString(32, PKCE_CHARSET);
}
