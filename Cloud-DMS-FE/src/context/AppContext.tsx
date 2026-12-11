import React, { createContext, useContext, useState, useEffect, useCallback, ReactNode, useRef } from 'react';
import { NavItem } from '@/features/tenants/types';
import { ToastMessage } from '@/types/common.types';
import { useAuth } from '@/context/AuthContext';
import { notificationApi, NotificationDto } from '@/features/notifications';
import { quotaApi } from '@/features/quota/api/quotaApi';
import { signalRService } from '@/services/signalrService';

// =========================================================================================
// APP CONTEXT — LAYOUT SHELL TOÀN CỤC
// ─────────────────────────────────────────────────────────────────────────────────────────
// Chứa state và logic phục vụ BỘ KHUNG GIAO DIỆN CỐ ĐỊNH của toàn bộ app:
//   Sidebar · TopHeader · NotificationDrawer · ToastContainer · Impersonation Banner
//
// KHÔNG chứa dữ liệu nghiệp vụ của từng role (tenant, departments, users...).
// Mọi role (SystemAdmin, TenantAdmin, DepartmentAdmin, User) đều dùng chung context này.
//
// Mental Model: tương tự Global App Shell State — phần layout dùng chung không thuộc về
// bất kỳ feature nào. Tương đương `_Layout.cshtml` state trong ASP.NET Core MVC.
// =========================================================================================

export interface AppContextType {
  // ─────────────────────────────────────────────────────────────
  // [SIDEBAR] Điều hướng menu bên trái
  // Tiêu thụ: Sidebar.tsx — highlight item đang active, badge quota
  // ─────────────────────────────────────────────────────────────
  activeNav: NavItem;
  setActiveNav: (nav: NavItem) => void;
  handleSelectNav: (nav: NavItem) => void;

  // Badge số đỏ trên mục "Hạn mức & Duyệt Quota" trong Sidebar
  pendingQuotaCount: number;
  refreshPendingQuotaCount: () => Promise<void>;

  // ─────────────────────────────────────────────────────────────
  // [TOPHEADER] Thanh tiêu đề phía trên
  // Tiêu thụ: TopHeader.tsx — ô tìm kiếm toàn cục
  // ─────────────────────────────────────────────────────────────
  searchQuery: string;
  setSearchQuery: (q: string) => void;

  // ─────────────────────────────────────────────────────────────
  // [MOBILE] Nút hamburger ☰ trên màn hình nhỏ
  // Tiêu thụ: Sidebar.tsx (mobile overlay), TopHeader.tsx
  // ─────────────────────────────────────────────────────────────
  isMobileMenuOpen: boolean;
  setIsMobileMenuOpen: (open: boolean) => void;

  // ─────────────────────────────────────────────────────────────
  // [NOTIFICATION DRAWER] Ngăn kéo thông báo (trượt từ phải)
  // Tiêu thụ: TopHeader.tsx (icon 🔔 + badge), NotificationDrawer.tsx
  // ─────────────────────────────────────────────────────────────
  isNotificationOpen: boolean;
  setIsNotificationOpen: (open: boolean) => void;
  notificationCount: number;              // → chấm đỏ trên 🔔
  notifications: NotificationDto[];
  notificationsLoading: boolean;
  notificationsHasMore: boolean;
  refreshNotifications: () => Promise<void>;
  loadMoreNotifications: () => Promise<void>;
  markNotificationRead: (id: string) => Promise<void>;
  markAllNotificationsRead: () => Promise<void>;
  deleteNotification: (id: string) => Promise<void>;

  // Click vào thông báo → điều hướng đến màn liên quan
  navigateFromNotification: (notif: NotificationDto) => boolean;

  // ─────────────────────────────────────────────────────────────
  // [TOAST CONTAINER] Pop-up nổi góc dưới/trên màn hình
  // Tiêu thụ: ToastContainer.tsx (được render trong MainLayout)
  // ─────────────────────────────────────────────────────────────
  toasts: ToastMessage[];
  addToast: (
    type: 'success' | 'warning' | 'info' | 'error',
    message: string,
    options?: { actionLabel?: string; onAction?: () => void; durationMs?: number }
  ) => void;
  handleDismissToast: (id: string) => void;

  // ─────────────────────────────────────────────────────────────
  // [IMPERSONATION BANNER] Banner vàng "Đang đăng nhập ẩn danh vào Tenant X"
  // Tiêu thụ: MainLayout.tsx — hiển thị/ẩn banner + nút Thoát
  // ─────────────────────────────────────────────────────────────
  isImpersonating: boolean;
  setIsImpersonating: (v: boolean) => void;
  handleExitImpersonate: () => void;

  // ─────────────────────────────────────────────────────────────
  // [INVISIBLE / TRIGGER ẨN] Không có UI trực tiếp
  // quotaRefreshVersion: tăng lên → PendingQuotaTable.tsx tự re-fetch
  // ─────────────────────────────────────────────────────────────
  quotaRefreshVersion: number;
  bumpQuotaRefreshVersion: () => void;
}

const AppContext = createContext<AppContextType | undefined>(undefined);

export const AppProvider: React.FC<{ children: ReactNode }> = ({ children }) => {
  const { user: authUser } = useAuth();

  // ── SIDEBAR ─────────────────────────────────────────────────
  const getInitialNav = useCallback((role?: string): NavItem => {
    switch (role) {
      case 'SystemAdmin':
      case 'TenantAdmin':
      case 'DepartmentAdmin':
        return 'hub';
      default:
        return 'dashboard'; // User/Employee: My Drive
    }
  }, []);

  const [activeNav, setActiveNavState] = useState<NavItem>(() => getInitialNav(authUser?.role));

  useEffect(() => {
    if (authUser?.role) {
      setActiveNavState(getInitialNav(authUser.role));
    }
  }, [authUser?.role, getInitialNav]);

  const handleSelectNav = useCallback((nav: NavItem) => {
    setActiveNavState(nav);
  }, []);

  const setActiveNav = useCallback((nav: NavItem) => {
    setActiveNavState(nav);
  }, []);

  // ── TOPHEADER ────────────────────────────────────────────────
  const [searchQuery, setSearchQuery] = useState('');

  // ── MOBILE MENU ──────────────────────────────────────────────
  const [isMobileMenuOpen, setIsMobileMenuOpen] = useState(false);

  // ── TOAST CONTAINER ──────────────────────────────────────────
  const [toasts, setToasts] = useState<ToastMessage[]>([]);

  const addToast = useCallback((
    type: 'success' | 'warning' | 'info' | 'error',
    message: string,
    options?: { actionLabel?: string; onAction?: () => void; durationMs?: number }
  ) => {
    const id = `${Date.now()}-${Math.random()}`;
    setToasts((prev) => [
      ...prev,
      {
        id,
        type,
        message,
        actionLabel: options?.actionLabel,
        onAction: options?.onAction,
      },
    ]);
    setTimeout(() => {
      setToasts((prev) => prev.filter((t) => t.id !== id));
    }, options?.durationMs ?? 4000);
  }, []);

  const handleDismissToast = useCallback((id: string) => {
    setToasts((prev) => prev.filter((t) => t.id !== id));
  }, []);

  // ── IMPERSONATION BANNER ─────────────────────────────────────
  const [isImpersonating, setIsImpersonating] = useState(false);

  const handleExitImpersonate = useCallback(() => {
    setIsImpersonating(false);
    addToast('info', 'Exited impersonation mode. Returned to System Admin session.');
  }, [addToast]);

  // ── NOTIFICATION DRAWER ──────────────────────────────────────
  const [isNotificationOpen, setIsNotificationOpen] = useState(false);
  const [notificationCount, setNotificationCount] = useState(0);
  const [notifications, setNotifications] = useState<NotificationDto[]>([]);
  const [notificationsLoading, setNotificationsLoading] = useState(false);
  const [notificationsHasMore, setNotificationsHasMore] = useState(false);
  const notificationsPageRef = useRef(1);

  const refreshNotifications = useCallback(async () => {
    setNotificationsLoading(true);
    try {
      const [page, count] = await Promise.all([
        notificationApi.list(1, 20),
        notificationApi.unreadCount(),
      ]);
      notificationsPageRef.current = 1;
      setNotifications(page.items);
      setNotificationsHasMore(page.hasNextPage);
      setNotificationCount(count);
    } catch {
      // Giữ nguyên nếu lỗi mạng
    } finally {
      setNotificationsLoading(false);
    }
  }, []);

  const loadMoreNotifications = useCallback(async () => {
    const nextPage = notificationsPageRef.current + 1;
    setNotificationsLoading(true);
    try {
      const page = await notificationApi.list(nextPage, 20);
      notificationsPageRef.current = nextPage;
      setNotifications((prev) => [...prev, ...page.items]);
      setNotificationsHasMore(page.hasNextPage);
    } catch {
      // Giữ nguyên
    } finally {
      setNotificationsLoading(false);
    }
  }, []);

  const markNotificationRead = useCallback(async (id: string) => {
    // Cập nhật lạc quan — rollback nếu API lỗi
    setNotifications((prev) =>
      prev.map((n) => (n.id === id && !n.isRead ? { ...n, isRead: true } : n))
    );
    setNotificationCount((prev) => Math.max(0, prev - 1));
    try {
      await notificationApi.markRead(id);
    } catch {
      setNotifications((prev) =>
        prev.map((n) => (n.id === id ? { ...n, isRead: false } : n))
      );
      setNotificationCount((prev) => prev + 1);
    }
  }, []);

  const markAllNotificationsRead = useCallback(async () => {
    try {
      await notificationApi.markAllRead();
      setNotifications((prev) => prev.map((n) => ({ ...n, isRead: true })));
      setNotificationCount(0);
      addToast('success', 'Đã đánh dấu tất cả là đã đọc.');
    } catch {
      addToast('error', 'Không thể đánh dấu tất cả đã đọc.');
    }
  }, [addToast]);

  const deleteNotification = useCallback(async (id: string) => {
    // Xoá lạc quan — rollback nếu API lỗi
    const removed = notifications.find((n) => n.id === id);
    setNotifications((prev) => prev.filter((n) => n.id !== id));
    if (removed && !removed.isRead) {
      setNotificationCount((prev) => Math.max(0, prev - 1));
    }
    try {
      await notificationApi.deleteOne(id);
    } catch {
      if (removed) {
        setNotifications((prev) => [removed, ...prev]);
        if (!removed.isRead) setNotificationCount((prev) => prev + 1);
      }
      addToast('error', 'Không thể xoá thông báo.');
    }
  }, [notifications, addToast]);

  // ── QUOTA BADGE + QUOTA REFRESH TRIGGER ─────────────────────
  const [pendingQuotaCount, setPendingQuotaCount] = useState(0);
  const [quotaRefreshVersion, setQuotaRefreshVersion] = useState(0);

  const bumpQuotaRefreshVersion = useCallback(() => {
    setQuotaRefreshVersion((v) => v + 1);
  }, []);

  const refreshPendingQuotaCount = useCallback(async () => {
    const role = authUser?.role;
    if (role !== 'SystemAdmin' && role !== 'TenantAdmin' && role !== 'DepartmentAdmin') {
      setPendingQuotaCount(0);
      return;
    }
    try {
      const items = await quotaApi.getPendingForMe();
      setPendingQuotaCount(items.length);
    } catch {
      // Giữ số hiện tại nếu lỗi mạng hoặc feature bị tắt
    }
  }, [authUser?.role]);

  // ── NAVIGATE FROM NOTIFICATION ───────────────────────────────
  const navigateFromNotification = useCallback((notif: NotificationDto): boolean => {
    const role = authUser?.role;
    if (!role) return false;

    const isQuotaType =
      notif.type === 'QuotaRequest' ||
      notif.type === 'QuotaRequestUpdated' ||
      notif.type === 'QuotaIncreased' ||
      notif.type === 'QuotaDecreased' ||
      notif.type === 'QuotaLocked' ||
      notif.type === 'QuotaUnlocked' ||
      Boolean(notif.relatedQuotaRequestId);

    if (isQuotaType) {
      if (role === 'SystemAdmin' || role === 'TenantAdmin') {
        handleSelectNav('quota-requests');
        return true;
      }
      if (role === 'DepartmentAdmin' || role === 'Employee' || role === 'User') {
        handleSelectNav('storage-providers');
        return true;
      }
    }

    if (notif.type === 'StorageProviderAlert' && role === 'SystemAdmin') {
      handleSelectNav('storage-providers');
      return true;
    }

    if (notif.type === 'HandoverReceived' && (role === 'Employee' || role === 'User')) {
      handleSelectNav('shared');
      return true;
    }

    return false;
  }, [authUser?.role, handleSelectNav]);

  const navigateFromNotificationRef = useRef(navigateFromNotification);
  useEffect(() => {
    navigateFromNotificationRef.current = navigateFromNotification;
  }, [navigateFromNotification]);

  const refreshPendingQuotaCountRef = useRef(refreshPendingQuotaCount);
  useEffect(() => {
    refreshPendingQuotaCountRef.current = refreshPendingQuotaCount;
  }, [refreshPendingQuotaCount]);

  // ── SIGNALR + INITIAL LOAD ───────────────────────────────────
  // Kết nối nền — đẩy ReceiveNotification và cập nhật quota badge realtime
  // Không có UI trực tiếp; kết quả của nó hiện ra trên: 🔔 badge, toast, PendingQuotaTable
  useEffect(() => {
    if (!authUser) {
      signalRService.stop();
      setPendingQuotaCount(0);
      return;
    }

    // Lấy số thông báo chưa đọc + quota chờ duyệt lúc khởi động
    const fetchInitialUnread = async () => {
      try {
        const count = await notificationApi.unreadCount();
        setNotificationCount(count);
      } catch {
        // Giữ số cũ
      }
    };
    fetchInitialUnread();
    refreshPendingQuotaCountRef.current();

    signalRService.start();

    const unsubscribe = signalRService.onNotificationReceived((newNotif) => {
      setNotificationCount((prev) => prev + 1);
      setNotifications((prev) => [newNotif, ...prev]);

      const isQuotaEvent =
        newNotif.type === 'QuotaRequest' ||
        newNotif.type === 'QuotaRequestUpdated' ||
        newNotif.type === 'QuotaIncreased' ||
        newNotif.type === 'QuotaDecreased' ||
        newNotif.type === 'QuotaLocked' ||
        newNotif.type === 'QuotaUnlocked' ||
        Boolean(newNotif.relatedQuotaRequestId);

      if (isQuotaEvent) {
        setQuotaRefreshVersion((v) => v + 1);
        refreshPendingQuotaCountRef.current();
      }

      const toastType: 'success' | 'warning' | 'info' =
        newNotif.type === 'QuotaLocked' || newNotif.type === 'QuotaDecreased'
          ? 'warning'
          : newNotif.type === 'QuotaUnlocked' || newNotif.type === 'QuotaIncreased'
            ? 'success'
            : 'info';

      const canQuickNavigate =
        isQuotaEvent ||
        newNotif.type === 'StorageProviderAlert' ||
        newNotif.type === 'HandoverReceived';

      addToast(
        toastType,
        `${newNotif.title}: ${newNotif.content}`,
        canQuickNavigate
          ? {
              actionLabel: newNotif.type === 'QuotaRequest' ? 'Duyệt ngay' : 'Xem chi tiết',
              onAction: () => navigateFromNotificationRef.current(newNotif),
              durationMs: 6500,
            }
          : undefined
      );
    });

    return () => {
      unsubscribe();
    };
  }, [authUser, addToast]);

  return (
    <AppContext.Provider
      value={{
        // Sidebar
        activeNav,
        setActiveNav,
        handleSelectNav,
        pendingQuotaCount,
        refreshPendingQuotaCount,
        // TopHeader
        searchQuery,
        setSearchQuery,
        // Mobile
        isMobileMenuOpen,
        setIsMobileMenuOpen,
        // Notification Drawer
        isNotificationOpen,
        setIsNotificationOpen,
        notificationCount,
        notifications,
        notificationsLoading,
        notificationsHasMore,
        refreshNotifications,
        loadMoreNotifications,
        markNotificationRead,
        markAllNotificationsRead,
        deleteNotification,
        navigateFromNotification,
        // Toast
        toasts,
        addToast,
        handleDismissToast,
        // Impersonation Banner
        isImpersonating,
        setIsImpersonating,
        handleExitImpersonate,
        // Invisible triggers
        quotaRefreshVersion,
        bumpQuotaRefreshVersion,
      }}
    >
      {children}
    </AppContext.Provider>
  );
};

export const useAppContext = () => {
  const context = useContext(AppContext);
  if (!context) {
    throw new Error('useAppContext must be used within an AppProvider');
  }
  return context;
};

/** Hook an toàn — trả về undefined khi dùng ngoài AppProvider (hiếm gặp) */
export const useOptionalAppContext = () => useContext(AppContext);
