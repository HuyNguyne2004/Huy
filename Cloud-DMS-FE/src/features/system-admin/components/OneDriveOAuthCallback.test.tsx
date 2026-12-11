import { render } from '@testing-library/react';
import { afterEach, describe, expect, it, vi } from 'vitest';
import { OneDriveOAuthCallback } from './OneDriveOAuthCallback';

describe('OneDriveOAuthCallback', () => {
  const originalSearch = window.location.search;

  afterEach(() => {
    window.history.replaceState({}, '', `${window.location.pathname}${originalSearch}`);
    vi.restoreAllMocks();
  });

  it('Posts_Code_And_State_To_Opener_Origin_Only', () => {
    window.history.replaceState({}, '', '/oauth/onedrive/callback?code=abc123&state=xyz789');
    const postMessage = vi.fn();
    Object.defineProperty(window, 'opener', { value: { postMessage }, configurable: true });

    render(<OneDriveOAuthCallback />);

    expect(postMessage).toHaveBeenCalledWith(
      { type: 'ONEDRIVE_AUTH_CODE', code: 'abc123', state: 'xyz789' },
      window.location.origin,
    );
    expect(postMessage).not.toHaveBeenCalledWith(expect.anything(), '*');
  });

  it('Error_Query_Posts_ONEDRIVE_AUTH_ERROR', () => {
    window.history.replaceState({}, '', '/oauth/onedrive/callback?error=access_denied&error_description=denied');
    const postMessage = vi.fn();
    Object.defineProperty(window, 'opener', { value: { postMessage }, configurable: true });

    render(<OneDriveOAuthCallback />);

    expect(postMessage).toHaveBeenCalledWith(
      { type: 'ONEDRIVE_AUTH_ERROR', error: 'denied' },
      window.location.origin,
    );
    expect(postMessage).not.toHaveBeenCalledWith(expect.anything(), '*');
  });
});
