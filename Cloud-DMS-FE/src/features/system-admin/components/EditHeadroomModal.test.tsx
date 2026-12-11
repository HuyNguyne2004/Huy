import { fireEvent, render, screen, waitFor } from '@testing-library/react';
import { describe, expect, it, vi } from 'vitest';
import { EditHeadroomModal } from './EditHeadroomModal';
import type { StorageProviderItem } from '../types';

// Mock the API command
vi.mock('../api/systemAdminCommands', () => ({
  updateStorageProviderHeadroomApi: vi.fn(),
}));

import { updateStorageProviderHeadroomApi } from '../api/systemAdminCommands';

const baseProvider: StorageProviderItem = {
  id: 'provider-1',
  name: 'Google Drive Primary',
  type: 'Google Drive',
  status: 'Connected',
  storageUsed: '10 GB',
  capacity: '100 GB',
  latency: '28ms',
  region: 'Cloud Storage Pool',
  headroomPercent: null,
  headroomCapBytes: null,
  headroomBytes: undefined,
};

function submitForm() {
  const form = document.querySelector('form') as HTMLFormElement;
  fireEvent.submit(form);
}

describe('EditHeadroomModal', () => {
  it('để trống cả hai ô thì gửi null/null và hiện "Dùng mặc định hệ thống (10%, tối đa 20 GB)"', async () => {
    const mockApi = vi.mocked(updateStorageProviderHeadroomApi);
    mockApi.mockResolvedValue({ headroomBytes: 0, availableToGrantBytes: 0 });

    render(
      <EditHeadroomModal
        isOpen
        provider={baseProvider}
        onClose={vi.fn()}
        onSuccess={vi.fn()}
      />
    );

    expect(screen.getByText('Dùng mặc định hệ thống (10%, tối đa 20 GB)')).toBeInTheDocument();

    submitForm();

    await waitFor(() => {
      expect(mockApi).toHaveBeenCalledWith('provider-1', {
        headroomPercent: null,
        headroomCapBytes: null,
      });
    });
  });

  it('nhập 5% và trần 2 GB thì gửi { headroomPercent: 5, headroomCapBytes: 2 * 1024 ** 3 }', async () => {
    const mockApi = vi.mocked(updateStorageProviderHeadroomApi);
    mockApi.mockResolvedValue({ headroomBytes: 0, availableToGrantBytes: 0 });

    render(
      <EditHeadroomModal
        isOpen
        provider={baseProvider}
        onClose={vi.fn()}
        onSuccess={vi.fn()}
      />
    );

    // Set percent
    const percentInput = screen.getByPlaceholderText('Để trống = dùng mặc định (10%)');
    fireEvent.change(percentInput, { target: { value: '5' } });

    // Set cap: find the number spinbutton (QuotaUnitInput renders a spinbutton), change to 2
    const spinbuttons = screen.getAllByRole('spinbutton');
    // percentInput is also a spinbutton; find the cap input (second one)
    const capInput = spinbuttons.find((el) => el !== percentInput) as HTMLElement;
    fireEvent.change(capInput, { target: { value: '2' } });

    submitForm();

    await waitFor(() => {
      expect(mockApi).toHaveBeenCalledWith('provider-1', {
        headroomPercent: 5,
        headroomCapBytes: 2 * 1024 ** 3,
      });
    });
  });

  it('phần trăm > 100 thì chặn ở client với "Tỉ lệ khoảng chừa phải từ 0 đến 100." và không gọi API', async () => {
    const mockApi = vi.mocked(updateStorageProviderHeadroomApi);
    mockApi.mockClear();

    render(
      <EditHeadroomModal
        isOpen
        provider={baseProvider}
        onClose={vi.fn()}
        onSuccess={vi.fn()}
      />
    );

    const percentInput = screen.getByPlaceholderText('Để trống = dùng mặc định (10%)');
    fireEvent.change(percentInput, { target: { value: '150' } });

    submitForm();

    expect(await screen.findByText('Tỉ lệ khoảng chừa phải từ 0 đến 100.')).toBeInTheDocument();
    expect(mockApi).not.toHaveBeenCalled();
  });

  it('API lỗi thì hiện message của Error', async () => {
    const mockApi = vi.mocked(updateStorageProviderHeadroomApi);
    mockApi.mockRejectedValue(new Error('Provider đang offline, thử lại sau.'));

    render(
      <EditHeadroomModal
        isOpen
        provider={baseProvider}
        onClose={vi.fn()}
        onSuccess={vi.fn()}
      />
    );

    submitForm();

    expect(await screen.findByText('Provider đang offline, thử lại sau.')).toBeInTheDocument();
  });
});
