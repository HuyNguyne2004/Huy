import { render, screen } from '@testing-library/react';
import { describe, expect, it, vi } from 'vitest';
import { EditProviderModal } from './EditProviderModal';
import type { StorageProviderItem } from '../types/systemAdmin.dto';

vi.mock('../api/systemAdminCommands', () => ({
  testStorageProviderConnectionApi: vi.fn(),
  updateStorageProviderApi: vi.fn(),
}));

function makeProvider(type: string): StorageProviderItem {
  return {
    id: 'p1',
    name: 'My Provider',
    type,
    status: 'Connected',
    storageUsed: '0',
    capacity: '0',
    latency: '0',
    region: '',
  };
}

describe('EditProviderModal — OneDrive credentials-JSON guard (critical fix review)', () => {
  it('Hides_Credentials_Json_Textarea_For_OneDrive_Provider', () => {
    render(
      <EditProviderModal
        isOpen={true}
        onClose={vi.fn()}
        onSuccess={vi.fn()}
        provider={makeProvider('OneDrive')}
      />
    );

    expect(screen.queryByPlaceholderText(/client_id/)).not.toBeInTheDocument();
    expect(screen.getByText(/Kết nối lại/)).toBeInTheDocument();
  });

  it('Shows_Credentials_Json_Textarea_For_NonOneDrive_Provider', () => {
    render(
      <EditProviderModal
        isOpen={true}
        onClose={vi.fn()}
        onSuccess={vi.fn()}
        provider={makeProvider('GoogleDrive')}
      />
    );

    expect(screen.getByPlaceholderText(/client_id/)).toBeInTheDocument();
  });
});
