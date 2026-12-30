import { http } from "@/shared/lib/http";
import type { PageResponse } from "@/shared/types/api";

export type NotificationReadFilter = "all" | "unread" | "read";

export interface NotificationItem {
  id: string;
  type: string;
  title: string;
  body: string;
  link: string | null;
  createdAt: string;
  readAt: string | null;
}
export async function fetchNotifications(
  page: number,
  size: number,
  filter: NotificationReadFilter = "all",
) {
  return (
    await http.get<PageResponse<NotificationItem>>("/v1/notifications", {
      params: { page, size, ...(filter === "all" ? {} : { filter }) },
    })
  ).data;
}
export async function fetchUnreadCount() {
  return (await http.get<{ count: number }>("/v1/notifications/unread-count")).data.count;
}
export async function markRead(id: string) {
  await http.put(`/v1/notifications/${encodeURIComponent(id)}/read`);
}
export async function markAllRead() {
  await http.put("/v1/notifications/read-all");
}
export async function markDocumentNotificationsRead(
  documentId: string,
  onDone?: () => void,
): Promise<void> {
  if (!documentId) return;
  try {
    const page = await fetchNotifications(0, 50, "unread");
    const matching = (page.items ?? []).filter(
      (item) => !item.readAt && item.link && item.link.includes(documentId),
    );
    if (matching.length === 0) return;
    await Promise.allSettled(matching.map((item) => markRead(item.id)));
    onDone?.();
  } catch {
    // Best-effort: never disrupt primary document workflows.
  }
}
