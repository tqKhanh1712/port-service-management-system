import { fetchNotifications, fetchUnreadCount, markRead, markAllRead } from "./notifications";
const http = vi.hoisted(() => ({ get: vi.fn(), put: vi.fn() }));
vi.mock("@/shared/lib/http", () => ({ http }));
beforeEach(() => vi.resetAllMocks());
it("uses exact backend paths and responses through shared authenticated HTTP", async () => {
  const page = { items: [], total: 0, page: 0, size: 10 };
  http.get.mockResolvedValueOnce({ data: page }).mockResolvedValueOnce({ data: { count: 7 } });
  expect(await fetchNotifications(0, 10)).toEqual(page);
  expect(http.get).toHaveBeenCalledWith("/v1/notifications", { params: { page: 0, size: 10 } });
  expect(await fetchUnreadCount()).toBe(7);
  http.put.mockResolvedValue({ status: 204 });
  await markRead("id");
  await markAllRead();
  expect(http.put.mock.calls).toEqual([
    ["/v1/notifications/id/read"],
    ["/v1/notifications/read-all"],
  ]);
});
it("propagates authentication errors to existing session handling", async () => {
  const error = { response: { status: 401 } };
  http.get.mockRejectedValue(error);
  await expect(fetchUnreadCount()).rejects.toBe(error);
});

it.each(["unread", "read"] as const)("requests the %s filter", async (filter) => {
  http.get.mockResolvedValue({ data: { items: [], total: 0, page: 1, size: 10 } });
  await fetchNotifications(1, 10, filter);
  expect(http.get).toHaveBeenCalledWith("/v1/notifications", { params: { page: 1, size: 10, filter } });
});
