vi.mock("../hooks/useNotificationRealtime", () => ({ useNotificationRealtime: vi.fn() }));
import { screen, waitFor, within } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { renderWithProviders } from "@/test/render";
import { NotificationBell } from "./NotificationBell";
const api = vi.hoisted(() => ({
  fetchNotifications: vi.fn(),
  fetchUnreadCount: vi.fn(),
  markRead: vi.fn(),
  markAllRead: vi.fn(),
}));
vi.mock("../api/notifications", () => api);
const item = {
  id: "n1",
  type: "workflow.StepAssigned",
  title: "Cần duyệt",
  body: "Nội dung",
  link: "/review/CONTRACT/0192f0a1-0000-7000-8000-000000000001",
  createdAt: "2026-11-17T00:00:00Z",
  readAt: null,
};
beforeEach(() => {
  vi.resetAllMocks();
  api.fetchUnreadCount.mockResolvedValue(1);
  api.fetchNotifications.mockResolvedValue({ items: [item], total: 11, page: 0, size: 10 });
  api.markRead.mockResolvedValue(undefined);
  api.markAllRead.mockResolvedValue(undefined);
});
async function open() {
  const user = userEvent.setup();
  renderWithProviders(<NotificationBell />);
  await user.click(await screen.findByRole("button", { name: "Thông báo: 1 chưa đọc" }));
  return user;
}
it("lists notifications, badge, verified link and zero-based pagination", async () => {
  const user = await open();
  expect(await screen.findByText("Cần duyệt")).toBeInTheDocument();
  expect(within(screen.getByRole("article")).getByText("Chưa đọc")).toBeInTheDocument();
  expect(screen.getByRole("link", { name: "Xem chi tiết" })).toHaveAttribute("href", item.link);
  await user.click(screen.getByTitle("2"));
  await waitFor(() => expect(api.fetchNotifications).toHaveBeenCalledWith(1, 10, "all"));
});
it("marks one read and refreshes list and count", async () => {
  const user = await open();
  await screen.findByText("Cần duyệt");
  api.fetchUnreadCount.mockResolvedValue(0);
  api.fetchNotifications.mockResolvedValue({
    items: [{ ...item, readAt: item.createdAt }],
    total: 1,
    page: 0,
    size: 10,
  });
  await user.click(screen.getByRole("button", { name: "Đánh dấu đã đọc" }));
  await waitFor(() => expect(api.markRead).toHaveBeenCalledWith("n1", expect.anything()));
  expect(await screen.findByRole("button", { name: "Thông báo: 0 chưa đọc" })).toBeInTheDocument();
  await waitFor(() => expect(within(screen.getByRole("article")).queryByText("Chưa đọc")).not.toBeInTheDocument());
});
it("marks all read and refreshes", async () => {
  const user = await open();
  await screen.findByText("Cần duyệt");
  api.fetchUnreadCount.mockResolvedValue(0);
  await user.click(screen.getByRole("button", { name: "Đánh dấu tất cả đã đọc" }));
  await waitFor(() => expect(api.markAllRead).toHaveBeenCalled());
  expect(await screen.findByRole("button", { name: "Thông báo: 0 chưa đọc" })).toBeInTheDocument();
});
it("shows empty state", async () => {
  api.fetchNotifications.mockResolvedValue({ items: [], total: 0, page: 0, size: 10 });
  await open();
  expect(await screen.findByText("Chưa có thông báo")).toBeInTheDocument();
});
it("shows loading state", async () => {
  api.fetchNotifications.mockReturnValue(new Promise(() => {}));
  await open();
  expect(await screen.findByRole("status", { name: "Đang tải thông báo" })).toBeInTheDocument();
});
it("shows API errors and retries without displaying a false zero count", async () => {
  api.fetchNotifications.mockRejectedValue(new Error("API unavailable"));
  const user = await open();
  expect(await screen.findByRole("alert")).toBeInTheDocument();
  api.fetchNotifications.mockResolvedValue({ items: [], total: 0, page: 0, size: 10 });
  await user.click(screen.getByRole("button", { name: "Tải lại thông báo" }));
  expect(await screen.findByText("Chưa có thông báo")).toBeInTheDocument();
});
it("keeps mutation failure visible", async () => {
  api.markRead.mockRejectedValue(new Error("Update failed"));
  const user = await open();
  await screen.findByText("Cần duyệt");
  await user.click(screen.getByRole("button", { name: "Đánh dấu đã đọc" }));
  expect(await screen.findByRole("alert")).toBeInTheDocument();
  expect(within(screen.getByRole("article")).getByText("Chưa đọc")).toBeInTheDocument();
});

it("reports count failure instead of showing a fabricated zero", async () => {
  api.fetchUnreadCount.mockRejectedValue(new Error("Count failed"));
  const user = userEvent.setup();
  renderWithProviders(<NotificationBell />);
  await user.click(
    await screen.findByRole("button", { name: "Thông báo: không tải được số chưa đọc" }),
  );
  expect(await screen.findByRole("alert")).toBeInTheDocument();
});

it("switches filters, resets pagination and renders filter-specific empty states", async () => {
  const user = await open();
  await screen.findByText(item.title);
  await user.click(screen.getByTitle("2"));
  await waitFor(() => expect(api.fetchNotifications).toHaveBeenCalledWith(1, 10, "all"));
  api.fetchNotifications.mockResolvedValue({ items: [], total: 0, page: 0, size: 10 });
  const filters = within(screen.getByRole("radiogroup", { name: "Lọc thông báo" }));
  await user.click(filters.getByRole("radio", { name: "Đã đọc" }).closest("label")!);
  expect(await screen.findByText("Không có thông báo đã đọc")).toBeInTheDocument();
  expect(api.fetchNotifications).toHaveBeenLastCalledWith(0, 10, "read");
  expect(filters.getByRole("radio", { name: "Đã đọc" })).toBeChecked();
  await user.click(filters.getByRole("radio", { name: "Chưa đọc" }).closest("label")!);
  expect(await screen.findByText("Không có thông báo chưa đọc")).toBeInTheDocument();
  expect(api.fetchNotifications).toHaveBeenLastCalledWith(0, 10, "unread");
  await user.click(filters.getByRole("radio", { name: "Tất cả" }).closest("label")!);
  expect(await screen.findByText("Chưa có thông báo")).toBeInTheDocument();
  expect(api.fetchNotifications).toHaveBeenLastCalledWith(0, 10, "all");
});

it.each(["one", "all"])("updates the Unread list and badge after marking %s read", async (scope) => {
  const user = await open();
  await user.click(screen.getByRole("radio", { name: "Chưa đọc" }).closest("label")!);
  await screen.findByRole("article");
  api.fetchNotifications.mockResolvedValue({ items: [], total: 0, page: 0, size: 10 });
  api.fetchUnreadCount.mockResolvedValue(0);
  await user.click(screen.getByRole("button", {
    name: scope === "one" ? "Đánh dấu đã đọc" : "Đánh dấu tất cả đã đọc",
  }));
  expect(await screen.findByText("Không có thông báo chưa đọc")).toBeInTheDocument();
  expect(await screen.findByRole("button", { name: "Thông báo: 0 chưa đọc" })).toBeInTheDocument();
  expect(api.fetchNotifications).toHaveBeenLastCalledWith(0, 10, "unread");
});

it("moves to the last valid page when marking the last unread row on a page", async () => {
  const user = await open();
  await user.click(screen.getByRole("radio", { name: "Chưa đọc" }).closest("label")!);
  await screen.findByText(item.title);
  await user.click(screen.getByTitle("2"));
  await waitFor(() => expect(api.fetchNotifications).toHaveBeenCalledWith(1, 10, "unread"));
  await screen.findByRole("button", { name: "Đánh dấu đã đọc" });
  api.fetchNotifications.mockImplementation(async (page: number) => ({
    items: page === 0 ? [{ ...item, id: "remaining", title: "Thông báo còn lại" }] : [],
    total: 10,
    page,
    size: 10,
  }));
  await user.click(screen.getByRole("button", { name: "Đánh dấu đã đọc" }));
  expect(await screen.findByText("Thông báo còn lại")).toBeInTheDocument();
  expect(api.fetchNotifications).toHaveBeenLastCalledWith(0, 10, "unread");
});
