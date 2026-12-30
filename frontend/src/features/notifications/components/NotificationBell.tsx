import { useState } from "react";
import { Badge, Button, Empty, Flex, Pagination, Popover, Radio, Spin, Tag, Typography } from "antd";
import { BellOutlined, ReloadOutlined } from "@ant-design/icons";
import { Link } from "react-router-dom";
import { useSession } from "@/features/auth/session";
import { ProblemAlert } from "@/shared/components/feedback/ProblemAlert";
import { useNotificationRealtime } from "../hooks/useNotificationRealtime";
import { useNotifications } from "../hooks/useNotifications";
import type { NotificationReadFilter } from "../api/notifications";
import { notificationLink } from "../lib/notificationLink";

export function NotificationBell() {
  const { me } = useSession();
  useNotificationRealtime(me.id);
  const [open, setOpen] = useState(false);
  const [page, setPage] = useState(0);
  const [filter, setFilter] = useState<NotificationReadFilter>("all");
  const { count, list, read, readAll, refresh } = useNotifications(me.id, page, open, filter);
  const busy = read.isPending || readAll.isPending;
  return (
    <Popover
      trigger="click"
      placement="bottomRight"
      open={open}
      onOpenChange={(value) => {
        setOpen(value);
        if (value) void refresh();
      }}
      title="Thông báo"
      content={
        <div style={{ width: "min(360px, calc(100vw - 48px))" }}>
          <Flex justify="space-between" gap={8} style={{ marginBottom: 12 }}>
            <Button
              size="small"
              icon={<ReloadOutlined />}
              onClick={() => void refresh()}
              aria-label="Tải lại thông báo"
            />
            <Button
              size="small"
              disabled={busy || !count.data}
              loading={readAll.isPending}
              onClick={() =>
                readAll.mutate(undefined, {
                  onSuccess: () => {
                    if (page > 0) setPage(0);
                  },
                })
              }
            >
              Đánh dấu tất cả đã đọc
            </Button>
          </Flex>
          <Radio.Group
            role="radiogroup"
            aria-label="Lọc thông báo"
            size="small"
            optionType="button"
            value={filter}
            options={[
              { value: "all", label: "Tất cả" },
              { value: "unread", label: "Chưa đọc" },
              { value: "read", label: "Đã đọc" },
            ]}
            onChange={(event) => {
              setFilter(event.target.value);
              setPage(0);
            }}
            style={{ marginBottom: 8 }}
          />
          <ProblemAlert error={count.error || list.error || read.error || readAll.error} />
          {list.isPending ? (
            <div role="status" aria-label="Đang tải thông báo">
              <Spin />
            </div>
          ) : !list.isError && list.data?.items.length === 0 ? (
            <Empty
              description={
                filter === "unread"
                  ? "Không có thông báo chưa đọc"
                  : filter === "read"
                    ? "Không có thông báo đã đọc"
                    : "Chưa có thông báo"
              }
            />
          ) : (
            <div style={{ maxHeight: 400, overflowY: "auto" }}>
              {list.data?.items.map((item) => {
                const link = notificationLink(item.link);
                return (
                  <article
                    key={item.id}
                    aria-label={item.title}
                    style={{
                      padding: 12,
                      borderBottom: "1px solid #eee",
                      background: item.readAt ? undefined : "#e6f4ff",
                    }}
                  >
                    <Flex justify="space-between" gap={8}>
                      <Typography.Text strong={!item.readAt}>{item.title}</Typography.Text>
                      {!item.readAt && <Tag color="blue">Chưa đọc</Tag>}
                    </Flex>
                    <Typography.Paragraph style={{ marginBottom: 4 }}>
                      {item.body}
                    </Typography.Paragraph>
                    <Typography.Text type="secondary">
                      {new Date(item.createdAt).toLocaleString("vi-VN")}
                    </Typography.Text>
                    <Flex gap={8} style={{ marginTop: 8 }}>
                      {link ? (
                        <Link
                          to={link}
                          onClick={() => {
                            if (!item.readAt) read.mutate(item.id);
                            setOpen(false);
                          }}
                        >
                          Xem chi tiết
                        </Link>
                      ) : (
                        <Typography.Text type="secondary">
                          Không có liên kết khả dụng
                        </Typography.Text>
                      )}
                      {!item.readAt && (
                        <Button
                          size="small"
                          disabled={busy}
                          loading={read.isPending && read.variables === item.id}
                          onClick={() =>
                            read.mutate(item.id, {
                              onSuccess: () => {
                                if (filter === "unread" && page > 0 && list.data?.items.length === 1) {
                                  setPage(page - 1);
                                }
                              },
                            })
                          }
                        >
                          Đánh dấu đã đọc
                        </Button>
                      )}
                    </Flex>
                  </article>
                );
              })}
            </div>
          )}
          {!!list.data?.total && (
            <Pagination
              size="small"
              current={page + 1}
              pageSize={10}
              total={list.data.total}
              showSizeChanger={false}
              onChange={(next) => setPage(next - 1)}
              style={{ marginTop: 12 }}
            />
          )}
        </div>
      }
    >
      <Badge count={count.isError ? undefined : count.data} size="small">
        <Button
          type="text"
          shape="circle"
          icon={<BellOutlined />}
          aria-label={
            count.isError
              ? "Thông báo: không tải được số chưa đọc"
              : `Thông báo: ${count.data ?? "đang tải"} chưa đọc`
          }
        />
      </Badge>
    </Popover>
  );
}
