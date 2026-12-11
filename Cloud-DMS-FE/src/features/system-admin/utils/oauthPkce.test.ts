import { describe, expect, it } from 'vitest';
import { createPkcePair, randomState } from './oauthPkce';

describe('createPkcePair', () => {
  it('matches RFC 7636 Appendix B known vector when verifier is injected', async () => {
    const { verifier, challenge } = await createPkcePair(
      'dBjftJeZ4CVP-mB92K27uhbUJU1p1r_wW1gFWFOEjXk',
    );
    expect(verifier).toBe('dBjftJeZ4CVP-mB92K27uhbUJU1p1r_wW1gFWFOEjXk');
    expect(challenge).toBe('E9Melhoa2OwvFrEMTJguCHaoeK1t8URWbuGJSstw-cM');
  });

  it('generates a verifier of valid length and charset when none is injected', async () => {
    const { verifier, challenge } = await createPkcePair();
    expect(verifier.length).toBeGreaterThanOrEqual(43);
    expect(verifier.length).toBeLessThanOrEqual(128);
    expect(verifier).toMatch(/^[A-Za-z0-9\-._~]+$/);
    expect(challenge).not.toContain('=');
  });
});

describe('randomState', () => {
  it('randomState_Is_Unique_And_Long_Enough', () => {
    const a = randomState();
    const b = randomState();
    expect(a.length).toBeGreaterThanOrEqual(32);
    expect(b.length).toBeGreaterThanOrEqual(32);
    expect(a).not.toBe(b);
  });
});
