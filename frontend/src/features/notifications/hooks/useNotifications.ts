import { useMutation, useQuery, useQueryClient } from "@tanstack/react-query";
import type { NotificationReadFilter } from "../api/notifications";
import { fetchNotifications, fetchUnreadCount, markRead, markAllRead } from "../api/notifications";

export function useNotifications(
  userId: string,
  page: number,
  open: boolean,
  filter: NotificationReadFilter = "all",
) {
  const client = useQueryClient();
  const key = ["notifications", userId] as const;
  const refresh = () => client.invalidateQueries({ queryKey: key });
  const count = useQuery({
    queryKey: [...key, "count"],
    queryFn: fetchUnreadCount,
    refetchInterval: 60_000,
  });
  const list = useQuery({
    queryKey: [...key, "list", filter, page],
    queryFn: () => fetchNotifications(page, 10, filter),
    enabled: open,
    refetchInterval: open ? 60_000 : false,
  });
  const read = useMutation({ mutationFn: markRead, onSuccess: refresh });
  const readAll = useMutation({ mutationFn: markAllRead, onSuccess: refresh });
  return { count, list, read, readAll, refresh };
}
