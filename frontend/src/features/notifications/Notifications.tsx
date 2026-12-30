import { Badge, Button, Empty, Flex, Popover, Spin, Typography } from "antd";
import { BellOutlined } from "@ant-design/icons";
import { useMutation, useQuery, useQueryClient } from "@tanstack/react-query";
import { Link } from "react-router-dom";

import { fetchNotifications, markNotificationRead } from "./api";

export function Notifications() {
  const client = useQueryClient();
  const query = useQuery({
    queryKey: ["pricing-notifications"],
    queryFn: fetchNotifications,
    refetchInterval: 60_000,
  });
  const read = useMutation({
    mutationFn: markNotificationRead,
    onSuccess: () => client.invalidateQueries({ queryKey: ["pricing-notifications"] }),
  });
  return (
    <Popover
      trigger="click"
      placement="bottomRight"
      title="Thông báo"
      content={
        <div style={{ width: 340, maxHeight: 420, overflowY: "auto" }}>
          {query.isLoading ? (
            <Spin />
          ) : query.isError ? (
            <Typography.Text type="secondary">
              Chưa tải được thông báo.{" "}
              <Button size="small" onClick={() => void query.refetch()}>
                Thử lại
              </Button>
            </Typography.Text>
          ) : query.data?.items.length ? (
            <Flex vertical gap={12}>
              {query.data.items.map((n) => (
                <div key={n.id}>
                  <Link
                    to={n.href}
                    onClick={() => {
                      if (!n.readAt) read.mutate(n.id);
                    }}
                  >
                    <Typography.Text strong={!n.readAt}>{n.title}</Typography.Text>
                  </Link>
                  <div>
                    <Typography.Text type="secondary">{n.body}</Typography.Text>
                  </div>
                </div>
              ))}
            </Flex>
          ) : (
            <Empty image={Empty.PRESENTED_IMAGE_SIMPLE} description="Chưa có thông báo" />
          )}
        </div>
      }
    >
      <Badge count={query.data?.unread ?? 0} size="small">
        <Button type="text" shape="circle" icon={<BellOutlined />} aria-label="Thông báo" />
      </Badge>
    </Popover>
  );
}
