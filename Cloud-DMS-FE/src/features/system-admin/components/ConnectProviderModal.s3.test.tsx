import { fireEvent, render, screen, waitFor } from '@testing-library/react';
import { describe, expect, it, vi } from 'vitest';
import { ConnectProviderModal } from './ConnectProviderModal';

vi.mock('../api/systemAdminCommands', () => ({
  testStorageProviderConnectionApi: vi.fn(),
  connectStorageProviderApi: vi.fn(),
  exchangeOneDriveCodeApi: vi.fn(),
  getGoogleDriveOAuthConfigApi: vi.fn().mockResolvedValue({ configured: false }),
  exchangeGoogleDriveCodeApi: vi.fn(),
}));

import { connectStorageProviderApi, testStorageProviderConnectionApi } from '../api/systemAdminCommands';

const baseInput = {
  endpoint: 'https://s3.ap-southeast-2.amazonaws.com',
  bucket: 'clouddms-test',
  region: 'ap-southeast-2',
  accessKey: 'AKIAEXAMPLE',
  secretKey: 'secret-example',
  capacityGb: '50',
};

function openS3Tab() {
  render(<ConnectProviderModal isOpen onClose={vi.fn()} onSuccess={vi.fn()} />);
  fireEvent.click(screen.getByText('Amazon S3'));
}

function fillS3Form() {
  fireEvent.change(screen.getByLabelText('Endpoint'), { target: { value: baseInput.endpoint } });
  fireEvent.change(screen.getByLabelText('Bucket'), { target: { value: baseInput.bucket } });
  fireEvent.change(screen.getByLabelText('Region'), { target: { value: baseInput.region } });
  fireEvent.change(screen.getByLabelText('Access Key ID'), { target: { value: baseInput.accessKey } });
  fireEvent.change(screen.getByLabelText('Secret Access Key'), { target: { value: baseInput.secretKey } });
  fireEvent.change(screen.getByLabelText('Dung lượng trần'), { target: { value: baseInput.capacityGb } });
}

function submitForm() {
  const form = document.querySelector('form') as HTMLFormElement;
  fireEvent.submit(form);
}

describe('ConnectProviderModal - Amazon S3', () => {
  it('hiện tab Amazon S3, sáu ô nhập và nút Lưu & Kích Hoạt', () => {
    openS3Tab();
    expect(screen.getByLabelText('Endpoint')).toBeInTheDocument();
    expect(screen.getByLabelText('Bucket')).toBeInTheDocument();
    expect(screen.getByLabelText('Region')).toBeInTheDocument();
    expect(screen.getByLabelText('Access Key ID')).toBeInTheDocument();
    expect(screen.getByLabelText('Secret Access Key')).toBeInTheDocument();
    expect(screen.getByLabelText('Dung lượng trần')).toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'Lưu & Kích Hoạt' })).toBeInTheDocument();
  });

  it('lưu gửi đúng payload', async () => {
    const mockApi = vi.mocked(connectStorageProviderApi);
    mockApi.mockResolvedValue({});

    openS3Tab();
    fillS3Form();
    submitForm();

    await waitFor(() => {
      expect(mockApi).toHaveBeenCalledTimes(1);
    });
    const call = mockApi.mock.calls[0][0] as any;
    expect(call.type).toBe(3);
    expect(JSON.parse(call.configJson)).toEqual({
      endpoint: 'https://s3.ap-southeast-2.amazonaws.com',
      bucket: 'clouddms-test',
      region: 'ap-southeast-2',
      accessKey: 'AKIAEXAMPLE',
      secretKey: 'secret-example',
      capacityBytes: 53687091200,
      forcePathStyle: false,
    });
  });

  it('form sai thì không gọi API', async () => {
    const mockApi = vi.mocked(connectStorageProviderApi);
    mockApi.mockClear();

    openS3Tab();
    fillS3Form();
    fireEvent.change(screen.getByLabelText('Dung lượng trần'), { target: { value: '' } });
    submitForm();

    expect(await screen.findByText('Dung lượng phải là số nguyên GB lớn hơn 0 (ví dụ: 50).')).toBeInTheDocument();
    expect(mockApi).not.toHaveBeenCalled();
  });

  it('hiện ước tính chi phí', () => {
    openS3Tab();
    fireEvent.change(screen.getByLabelText('Dung lượng trần'), { target: { value: '50' } });
    expect(screen.getByText(/1.25/)).toBeInTheDocument();
  });

  it('loi PermanentRedirect thi hien o chon path-style', async () => {
    const mockTest = vi.mocked(testStorageProviderConnectionApi);
    mockTest.mockResolvedValue({
      success: false,
      message: 'Lỗi kiểm tra kết nối: The bucket you are attempting to access must be addressed using the specified endpoint. (PermanentRedirect)',
    } as any);

    openS3Tab();
    fillS3Form();
    expect(screen.queryByLabelText(/path-style/)).not.toBeInTheDocument();

    fireEvent.click(screen.getByText('Kiểm tra kết nối'));

    expect(await screen.findByLabelText(/path-style/)).toBeInTheDocument();
  });

  it('lat o chon roi thu lai thi gui forcePathStyle: true', async () => {
    const mockTest = vi.mocked(testStorageProviderConnectionApi);
    mockTest.mockClear();
    mockTest.mockResolvedValue({
      success: false,
      message: 'Lỗi kiểm tra kết nối: The bucket you are attempting to access must be addressed using the specified endpoint. (PermanentRedirect)',
    } as any);

    openS3Tab();
    fillS3Form();
    fireEvent.click(screen.getByText('Kiểm tra kết nối'));
    const checkbox = await screen.findByLabelText(/path-style/);

    fireEvent.click(checkbox);
    fireEvent.click(screen.getByText('Kiểm tra kết nối'));

    await waitFor(() => {
      expect(mockTest).toHaveBeenCalledTimes(2);
    });
    const secondCall = mockTest.mock.calls[1][0] as any;
    expect(JSON.parse(secondCall.configJson).forcePathStyle).toBe(true);
  });

  it('loi khac thi khong hien o chon path-style', async () => {
    const mockTest = vi.mocked(testStorageProviderConnectionApi);
    mockTest.mockResolvedValue({
      success: false,
      message: 'Lỗi kiểm tra kết nối: SignatureDoesNotMatch',
    } as any);

    openS3Tab();
    fillS3Form();
    fireEvent.click(screen.getByText('Kiểm tra kết nối'));

    await screen.findByText(/SignatureDoesNotMatch/);
    expect(screen.queryByLabelText(/path-style/)).not.toBeInTheDocument();
  });
});
