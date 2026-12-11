import React from 'react';
import { fireEvent, render, screen } from '@testing-library/react';
import { describe, expect, it, vi } from 'vitest';
import { QuotaUnitInput } from './QuotaUnitInput';
import { UNIT_BYTES } from '@/utils/quotaUnitUtils';

describe('QuotaUnitInput', () => {
  it('renders explicit zero and keeps blank distinct for opted-in callers', () => {
    const onChange = vi.fn(), onEmpty = vi.fn();
    const { rerender } = render(<QuotaUnitInput value={0} unit="GB" onChange={onChange} onEmpty={onEmpty} required />);
    expect(screen.getByRole('spinbutton')).toHaveValue(0);
    fireEvent.change(screen.getByRole('spinbutton'), { target: { value: '' } });
    expect(onEmpty).toHaveBeenCalledWith('GB'); expect(onChange).not.toHaveBeenCalled();
    rerender(<QuotaUnitInput value={null} unit="GB" onChange={onChange} onEmpty={onEmpty} required />);
    expect(screen.getByRole('spinbutton')).not.toBeValid();
    fireEvent.change(screen.getByRole('combobox'), { target: { value: 'MB' } });
    expect(onEmpty).toHaveBeenLastCalledWith('MB'); expect(onChange).not.toHaveBeenCalled();
  });

  it('converts units without changing bytes when preserving precision', () => {
    const onChange = vi.fn();
    render(<QuotaUnitInput value={513} unit="MB" onChange={onChange} preservePrecision />);
    fireEvent.change(screen.getByRole('combobox'), { target: { value: 'GB' } });
    expect(onChange).toHaveBeenCalledWith(513 / 1024, 'GB', 513 * UNIT_BYTES.MB);
  });

  it('supports existing numeric-only consumers', () => {
    const onChange = vi.fn(); render(<QuotaUnitInput value={2} unit="GB" onChange={onChange} />);
    fireEvent.change(screen.getByRole('spinbutton'), { target: { value: '' } });
    expect(onChange).toHaveBeenCalledWith(0, 'GB', 0);
  });

  it('enforces a confirmed maximum of zero', () => {
    render(<QuotaUnitInput value={1} unit="GB" maxBytes={0} onChange={vi.fn()} />);
    expect(screen.getByText(/Vượt quá dung lượng khả dụng/)).toBeInTheDocument();
  });
});
