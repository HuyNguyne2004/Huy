import { fireEvent, render, screen, waitFor } from '@testing-library/react';
import { afterEach, describe, expect, it, vi } from 'vitest';
import { OneDriveConnectSection } from './OneDriveConnectSection';

vi.mock('../api/systemAdminCommands', () => ({
  exchangeOneDriveCodeApi: vi.fn(),
  getOneDriveOAuthConfigApi: vi.fn(),
}));

vi.mock('../utils/oauthPkce', () => ({
  createPkcePair: vi.fn().mockResolvedValue({ verifier: 'fixed-verifier', challenge: 'fixed-challenge' }),
  randomState: vi.fn().mockReturnValue('fixed-state-1234567890123456789012'),
}));

import { exchangeOneDriveCodeApi, getOneDriveOAuthConfigApi } from '../api/systemAdminCommands';

function postAuthMessage(data: any) {
  window.dispatchEvent(new MessageEvent('message', { data }));
}

describe('OneDriveConnectSection', () => {
  afterEach(() => {
    vi.mocked(exchangeOneDriveCodeApi).mockReset();
    vi.mocked(getOneDriveOAuthConfigApi).mockReset();
    vi.mocked(window.open as any).mockRestore?.();
  });

  it('Shows_Not_Configured_Message_And_No_Button_When_Server_Not_Configured', async () => {
    vi.mocked(getOneDriveOAuthConfigApi).mockResolvedValue({ configured: false, clientId: null, secretExpiresOn: null });
    render(<OneDriveConnectSection onSuccess={vi.fn()} />);

    expect(await screen.findByText(/chưa cấu hình Microsoft OAuth/)).toBeInTheDocument();
    expect(screen.queryByText('Đăng nhập Microsoft')).not.toBeInTheDocument();
  });

  it('Renders_No_Secret_Or_Json_Inputs', async () => {
    vi.mocked(getOneDriveOAuthConfigApi).mockResolvedValue({ configured: true, clientId: 'x', secretExpiresOn: null });
    render(<OneDriveConnectSection onSuccess={vi.fn()} />);

    await screen.findByText('Đăng nhập Microsoft');
    expect(screen.queryByRole('textbox')).not.toBeInTheDocument();
    expect(document.querySelector('textarea')).toBeNull();
    expect(document.querySelector('input[type="password"]')).toBeNull();
  });

  it('Login_Click_Opens_Consumers_Authorize_Url_With_State_And_Code_Challenge', async () => {
    vi.mocked(getOneDriveOAuthConfigApi).mockResolvedValue({ configured: true, clientId: 'server-configured-client-id', secretExpiresOn: null });
    const openSpy = vi.spyOn(window, 'open').mockReturnValue({} as any);
    render(<OneDriveConnectSection onSuccess={vi.fn()} />);

    fireEvent.click(await screen.findByText('Đăng nhập Microsoft'));

    await waitFor(() => expect(openSpy).toHaveBeenCalled());
    const url = openSpy.mock.calls[0][0] as string;
    expect(url).toContain('/consumers/');
    expect(url).not.toContain('/common/');
    expect(url).not.toContain('/organizations/');
    expect(url).toContain('code_challenge_method=S256');
    expect(url).toContain('state=fixed-state-1234567890123456789012');
    expect(url).toContain('code_challenge=fixed-challenge');
    expect(url).not.toContain('client_secret');
    expect(url).toContain('client_id=server-configured-client-id');
    expect(url).not.toContain('ab0480c3-e7aa-4c38-9b84-0591470ead08');
  });

  it('Shows_Not_Configured_When_Server_Configured_True_But_ClientId_Missing', async () => {
    vi.mocked(getOneDriveOAuthConfigApi).mockResolvedValue({ configured: true, clientId: null, secretExpiresOn: null });
    render(<OneDriveConnectSection onSuccess={vi.fn()} />);

    expect(await screen.findByText(/chưa cấu hình Microsoft OAuth/)).toBeInTheDocument();
    expect(screen.queryByText('Đăng nhập Microsoft')).not.toBeInTheDocument();
  });

  it('Ignores_Message_When_State_Mismatch_And_Does_Not_Call_Exchange', async () => {
    vi.mocked(getOneDriveOAuthConfigApi).mockResolvedValue({ configured: true, clientId: 'x', secretExpiresOn: null });
    vi.spyOn(window, 'open').mockReturnValue({} as any);
    render(<OneDriveConnectSection onSuccess={vi.fn()} />);

    fireEvent.click(await screen.findByText('Đăng nhập Microsoft'));
    await waitFor(() => expect(window.open).toHaveBeenCalled());

    postAuthMessage({ type: 'ONEDRIVE_AUTH_CODE', code: 'abc123', state: 'gia-mao-state' });

    await new Promise((resolve) => setTimeout(resolve, 0));
    expect(exchangeOneDriveCodeApi).not.toHaveBeenCalled();
  });

  it('Same_Code_Posted_Twice_Calls_Exchange_Once', async () => {
    vi.mocked(getOneDriveOAuthConfigApi).mockResolvedValue({ configured: true, clientId: 'x', secretExpiresOn: null });
    vi.mocked(exchangeOneDriveCodeApi).mockResolvedValue({
      success: true,
      message: 'ok',
      totalCapacityBytes: 0,
      usedCapacityBytes: 0,
      availableCapacityBytes: 0,
      latencyMs: 1,
      accountEmail: 'a@b.com',
    });
    vi.spyOn(window, 'open').mockReturnValue({} as any);
    render(<OneDriveConnectSection onSuccess={vi.fn()} />);

    fireEvent.click(await screen.findByText('Đăng nhập Microsoft'));
    await waitFor(() => expect(window.open).toHaveBeenCalled());

    postAuthMessage({ type: 'ONEDRIVE_AUTH_CODE', code: 'abc123', state: 'fixed-state-1234567890123456789012' });
    await waitFor(() => expect(exchangeOneDriveCodeApi).toHaveBeenCalledTimes(1));
    postAuthMessage({ type: 'ONEDRIVE_AUTH_CODE', code: 'abc123', state: 'fixed-state-1234567890123456789012' });

    await waitFor(() => expect(exchangeOneDriveCodeApi).toHaveBeenCalledTimes(1));
  });

  it('Reconnect_Mode_Sends_reconnectProviderId_And_Shows_Expected_Email', async () => {
    vi.mocked(getOneDriveOAuthConfigApi).mockResolvedValue({ configured: true, clientId: 'x', secretExpiresOn: null });
    vi.mocked(exchangeOneDriveCodeApi).mockResolvedValue({
      success: true,
      message: 'ok',
      totalCapacityBytes: 0,
      usedCapacityBytes: 0,
      availableCapacityBytes: 0,
      latencyMs: 1,
      accountEmail: 'old@tenant.com',
    });
    vi.spyOn(window, 'open').mockReturnValue({} as any);
    render(<OneDriveConnectSection onSuccess={vi.fn()} reconnect={{ providerId: 'p1', accountEmail: 'old@tenant.com' }} />);

    expect(await screen.findByText(/old@tenant.com/)).toBeInTheDocument();

    fireEvent.click(screen.getByText('Đăng nhập Microsoft'));
    await waitFor(() => expect(window.open).toHaveBeenCalled());

    postAuthMessage({ type: 'ONEDRIVE_AUTH_CODE', code: 'abc123', state: 'fixed-state-1234567890123456789012' });

    await waitFor(() => expect(exchangeOneDriveCodeApi).toHaveBeenCalledTimes(1));
    expect(exchangeOneDriveCodeApi).toHaveBeenCalledWith(expect.objectContaining({ reconnectProviderId: 'p1' }));
  });

  it('Success_Calls_onSuccess_With_Email_In_Message', async () => {
    vi.mocked(getOneDriveOAuthConfigApi).mockResolvedValue({ configured: true, clientId: 'x', secretExpiresOn: null });
    vi.mocked(exchangeOneDriveCodeApi).mockResolvedValue({
      success: true,
      message: 'ok',
      totalCapacityBytes: 0,
      usedCapacityBytes: 0,
      availableCapacityBytes: 0,
      latencyMs: 1,
      accountEmail: 'new@tenant.com',
    });
    vi.spyOn(window, 'open').mockReturnValue({} as any);
    const onSuccess = vi.fn();
    render(<OneDriveConnectSection onSuccess={onSuccess} />);

    fireEvent.click(await screen.findByText('Đăng nhập Microsoft'));
    await waitFor(() => expect(window.open).toHaveBeenCalled());

    postAuthMessage({ type: 'ONEDRIVE_AUTH_CODE', code: 'abc123', state: 'fixed-state-1234567890123456789012' });

    await waitFor(() => expect(onSuccess).toHaveBeenCalledTimes(1));
    expect(onSuccess.mock.calls[0][0]).toContain('new@tenant.com');
  });
});
