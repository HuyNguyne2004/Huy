import { fireEvent, render, screen, waitFor } from '@testing-library/react';
import { describe, it, expect, vi, afterEach } from 'vitest';
import { StorageProvidersView } from './StorageProvidersView';
import type { StorageProviderItem } from '../types';

vi.mock('../api/systemAdminQueries', () => ({
  getStorageProvidersApi: vi.fn(),
  getPendingCloudDeletesApi: vi.fn().mockResolvedValue([]),
}));

vi.mock('../api/systemAdminCommands', () => ({
  deleteStorageProviderApi: vi.fn(),
  exchangeOneDriveCodeApi: vi.fn(),
  getOneDriveOAuthConfigApi: vi.fn().mockResolvedValue({ configured: true, clientId: 'x', secretExpiresOn: null }),
}));

import { getOneDriveOAuthConfigApi } from '../api/systemAdminCommands';

function makeProvider(overrides: Partial<StorageProviderItem> = {}): StorageProviderItem {
  return {
    id: 'p1',
    name: 'OneDrive của Phòng A',
    type: 'OneDrive',
    status: 'Connected',
    storageUsed: '1 GB',
    capacity: '5 GB',
    latency: '10ms',
    region: 'global',
    isActive: true,
    accountEmail: 'old@tenant.com',
    ...overrides,
  };
}

describe('StorageProvidersView OneDrive health', () => {
  afterEach(() => {
    vi.mocked(getOneDriveOAuthConfigApi).mockReset();
    vi.mocked(getOneDriveOAuthConfigApi).mockResolvedValue({ configured: true, clientId: 'x', secretExpiresOn: null });
  });

  it('Banner_Shows_For_Stale_OneDrive_With_Reconnect_Button', async () => {
    const staleDate = new Date(Date.now() - 61 * 24 * 60 * 60 * 1000).toISOString();
    const provider = makeProvider({ lastSyncAt: staleDate });

    render(<StorageProvidersView providers={[provider]} />);

    expect(await screen.findByText(/Kết nối lại/)).toBeInTheDocument();
  });

  it('Reconnect_Button_Opens_Modal_With_Provider_Id_And_Email', async () => {
    const staleDate = new Date(Date.now() - 61 * 24 * 60 * 60 * 1000).toISOString();
    const provider = makeProvider({ id: 'provider-xyz', accountEmail: 'reconnect-me@tenant.com', lastSyncAt: staleDate });

    render(<StorageProvidersView providers={[provider]} />);

    fireEvent.click(await screen.findByText('Kết nối lại'));

    expect(await screen.findByText(/reconnect-me@tenant.com/)).toBeInTheDocument();
  });

  it('Secret_Expiring_In_Under_30_Days_Shows_System_Banner', async () => {
    const soon = new Date(Date.now() + 10 * 24 * 60 * 60 * 1000).toISOString();
    vi.mocked(getOneDriveOAuthConfigApi).mockResolvedValue({ configured: true, clientId: 'x', secretExpiresOn: soon });

    const provider = makeProvider();
    render(<StorageProvidersView providers={[provider]} />);

    expect(await screen.findByText(/sắp hết hạn/i)).toBeInTheDocument();
  });

  it('Locked_Provider_Row_Shows_Reconnect_Required_Label', async () => {
    const provider = makeProvider({ status: 'ReconnectRequired' });

    render(<StorageProvidersView providers={[provider]} />);

    expect(await screen.findByText('Cần kết nối lại')).toBeInTheDocument();
  });
});
