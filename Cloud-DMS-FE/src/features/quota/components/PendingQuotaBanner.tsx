import React from 'react';
import { Clock, ArrowRight } from 'lucide-react';

interface PendingQuotaBannerProps {
  count: number;
  title?: string;
  description?: string;
  buttonLabel?: string;
  onAction: () => void;
}

export const PendingQuotaBanner: React.FC<PendingQuotaBannerProps> = ({
  count,
  title,
  description,
  buttonLabel = 'Duyệt ngay',
  onAction,
}) => {
  if (count <= 0) return null;

  return (
    <div
      data-testid="pending-quota-banner"
      className="p-4 rounded-2xl bg-amber-50/90 border border-amber-200 flex items-center justify-between gap-4 flex-wrap animate-in fade-in"
    >
      <div className="flex items-center gap-3 min-w-0">
        <div className="w-10 h-10 rounded-xl bg-amber-100 text-amber-700 flex items-center justify-center shrink-0">
          <Clock className="w-5 h-5" />
        </div>
        <div className="min-w-0">
          <p className="text-xs sm:text-sm font-bold text-amber-900">
            {title ?? `Bạn có ${count} yêu cầu xin thêm dung lượng đang chờ phê duyệt`}
          </p>
          {description && (
            <p className="text-[11px] sm:text-xs text-amber-700 mt-0.5">{description}</p>
          )}
        </div>
      </div>

      <button
        type="button"
        onClick={onAction}
        className="inline-flex items-center gap-1.5 px-4 py-2 rounded-full bg-amber-600 hover:bg-amber-700 text-white text-xs font-semibold shadow-2xs transition-colors cursor-pointer shrink-0"
      >
        <span>{buttonLabel}</span>
        <ArrowRight className="w-3.5 h-3.5" />
      </button>
    </div>
  );
};
