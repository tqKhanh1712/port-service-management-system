import { http } from "@/shared/lib/http";

export interface PricingNotification {
  id: string;
  title: string;
  body: string;
  href: string;
  createdAt: string;
  readAt: string | null;
}

export function fetchNotifications(): Promise<{ items: PricingNotification[]; unread: number }> {
  return http.get("/v1/pricing-notifications").then((res) => res.data);
}

export function markNotificationRead(id: string): Promise<void> {
  return http.put(`/v1/pricing-notifications/${id}/read`).then(() => undefined);
}
