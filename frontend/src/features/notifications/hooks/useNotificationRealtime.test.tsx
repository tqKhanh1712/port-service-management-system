import { renderHook, act } from "@testing-library/react";
import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import type { ReactNode } from "react";
import { useNotifications } from "./useNotifications";
import { useNotificationRealtime } from "./useNotificationRealtime";
const fake = vi.hoisted(() => ({
  start: vi.fn(),
  stop: vi.fn(),
  on: vi.fn(),
  off: vi.fn(),
  onclose: vi.fn(),
  onreconnected: vi.fn(),
}));
vi.mock("@microsoft/signalr", () => ({
  LogLevel: { None: 6 },
  HubConnectionBuilder: class {
    withUrl() {
      return this;
    }
    configureLogging() {
      return this;
    }
    withAutomaticReconnect() {
      return this;
    }
    build() {
      return fake;
    }
  },
}));
vi.mock("@/features/auth/oidc", () => ({
  accessToken: vi.fn().mockResolvedValue("test-only"),
  renewToken: vi.fn(),
}));
beforeEach(() => {
  vi.useFakeTimers();
  vi.resetAllMocks();
  fake.start.mockResolvedValue(undefined);
  fake.stop.mockResolvedValue(undefined);
});
afterEach(() => vi.useRealTimers());
function setup(user = "user-a") {
  const client = new QueryClient();
  const invalidate = vi.spyOn(client, "invalidateQueries");
  const wrapper = ({ children }: { children: ReactNode }) => (
    <QueryClientProvider client={client}>{children}</QueryClientProvider>
  );
  const hook = renderHook(({ id }) => useNotificationRealtime(id), {
    initialProps: { id: user },
    wrapper,
  });
  return { ...hook, invalidate };
}
it("refreshes after connect, event and reconnect; stops on logout", async () => {
  const { invalidate, unmount } = setup();
  await act(async () => {});
  expect(invalidate).toHaveBeenCalledWith({ queryKey: ["notifications", "user-a"] });
  act(() => fake.on.mock.calls[0][1]({ notificationId: "id" }));
  act(() => fake.onreconnected.mock.calls[0][0]());
  expect(invalidate).toHaveBeenCalledTimes(3);
  unmount();
  expect(fake.stop).toHaveBeenCalled();
  expect(fake.off).toHaveBeenCalled();
});
it("retries initial failure without affecting polling and cancels retry on logout", async () => {
  fake.start.mockRejectedValue(new Error("offline"));
  const { unmount } = setup();
  await act(async () => {});
  await act(async () => {
    await vi.advanceTimersByTimeAsync(5000);
  });
  expect(fake.start).toHaveBeenCalledTimes(2);
  unmount();
  await act(async () => {
    await vi.advanceTimersByTimeAsync(10000);
  });
  expect(fake.start).toHaveBeenCalledTimes(2);
});
it("disposes old connection on user switch", async () => {
  const { rerender, unmount } = setup();
  await act(async () => {});
  rerender({ id: "user-b" });
  await act(async () => {});
  expect(fake.stop).toHaveBeenCalled();
  expect(fake.start).toHaveBeenCalledTimes(2);
  unmount();
});

vi.mock("../api/notifications", () => ({
  fetchUnreadCount: vi.fn().mockResolvedValue(0),
  fetchNotifications: vi.fn().mockResolvedValue({ items: [], total: 0, page: 0, size: 10 }),
  markRead: vi.fn(),
  markAllRead: vi.fn(),
}));
it("retains 60-second REST polling when realtime is offline", async () => {
  const api = await import("../api/notifications");
  vi.mocked(api.fetchUnreadCount).mockResolvedValue(0);
  vi.mocked(api.fetchNotifications).mockResolvedValue({ items: [], total: 0, page: 0, size: 10 });
  fake.start.mockRejectedValue(new Error("offline"));
  const client = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  const wrapper = ({ children }: { children: ReactNode }) => (
    <QueryClientProvider client={client}>{children}</QueryClientProvider>
  );
  const hook = renderHook(
    () => {
      useNotificationRealtime("user-a");
      return useNotifications("user-a", 0, true, "unread");
    },
    { wrapper },
  );
  await act(async () => {});
  await act(async () => {
    await vi.advanceTimersByTimeAsync(60001);
  });
  expect(api.fetchUnreadCount).toHaveBeenCalledTimes(2);
  expect(api.fetchNotifications).toHaveBeenCalledTimes(2);
  expect(api.fetchNotifications).toHaveBeenLastCalledWith(0, 10, "unread");
  hook.unmount();
});

it("refetches the active Read list and global count after a realtime event", async () => {
  const api = await import("../api/notifications");
  vi.mocked(api.fetchUnreadCount).mockResolvedValue(0);
  vi.mocked(api.fetchNotifications).mockResolvedValue({ items: [], total: 0, page: 0, size: 10 });
  const client = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  const wrapper = ({ children }: { children: ReactNode }) => (
    <QueryClientProvider client={client}>{children}</QueryClientProvider>
  );
  const hook = renderHook(() => {
    useNotificationRealtime("user-a");
    return useNotifications("user-a", 0, true, "read");
  }, { wrapper });
  await act(async () => {});
  vi.mocked(api.fetchUnreadCount).mockClear();
  vi.mocked(api.fetchNotifications).mockClear();
  await act(async () => fake.on.mock.calls[0][1]({ notificationId: "id" }));
  expect(api.fetchNotifications).toHaveBeenCalledWith(0, 10, "read");
  expect(api.fetchUnreadCount).toHaveBeenCalled();
  hook.unmount();
});
