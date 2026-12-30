import { useEffect, useRef, type CSSProperties } from "react";
import { useQuery, useQueryClient } from "@tanstack/react-query";
import { Alert, Button, Card, Descriptions, Empty, Space, Tag, Timeline, Typography } from "antd";
import { ReloadOutlined } from "@ant-design/icons";

import { DateTimeText } from "@/shared/components/data/DateText";
import { http } from "@/shared/lib/http";

type SigningSessionSummary = {
  id: string;
  documentType: string;
  documentId: string;
  status: string;
  attempt: number;
  lastError: string | null;
  createdAt: string;
  expiresAt: string;
  fileSha256: string;
  signedFileSha256: string | null;
  signedFileId: string | null;
  signers: { name: string; email: string; order: number }[];
  timeline: {
    id: number;
    source: string;
    fromStatus: string | null;
    toStatus: string;
    applied: boolean;
    at: string;
  }[];
};

const ESIGN_DOC_TYPES = new Set(["CONTRACT", "ADDENDUM", "PAYMENT_SHEET"]);
const ACTIVE_STATUSES = new Set([
  "PENDING_SEND",
  "SENDING",
  "IN_PROGRESS",
  "PENDING_MANUAL_RETRY",
]);

const STATUS_LABELS: Record<string, string> = {
  PENDING_SEND: "Chờ gửi ký",
  SENDING: "Đang gửi",
  PENDING_MANUAL_RETRY: "Cần xử lý",
  IN_PROGRESS: "Đang ký",
  SIGNED: "Đã ký",
  FAILED: "Ký thất bại",
  CANCELLED: "Đã hủy",
  EXPIRED: "Hết hạn",
};

const STATUS_COLORS: Record<string, string> = {
  SIGNED: "green",
  FAILED: "red",
  CANCELLED: "default",
  EXPIRED: "orange",
  PENDING_MANUAL_RETRY: "volcano",
  IN_PROGRESS: "blue",
  SENDING: "cyan",
  PENDING_SEND: "default",
};

interface Props {
  documentType: string;
  documentId: string;
  workflowStatus: string;
  alwaysShow?: boolean;
  style?: CSSProperties;
}

export function SigningStatusSideCard({
  documentType,
  documentId,
  workflowStatus,
  alwaysShow = true,
  style,
}: Props) {
  const cache = useQueryClient();
  const prevStatusRef = useRef<string | undefined>(undefined);
  const supported = ESIGN_DOC_TYPES.has(documentType);

  const query = useQuery({
    queryKey: ["review-signing", documentType, documentId],
    queryFn: () =>
      http
        .get<{ items: SigningSessionSummary[]; total: number }>("/v1/signing-sessions", {
          params: { documentType, documentId, page: 0, size: 5 },
        })
        .then((r) => r.data),
    enabled: supported && !!documentId,
    retry: false,
    refetchInterval: (q) => {
      const latest = q.state.data?.items?.[0];
      if (latest && ACTIVE_STATUSES.has(latest.status)) return 2000;
      if (!latest && workflowStatus === "APPROVED") return 2000;
      return false;
    },
  });

  const current = query.data?.items?.[0];

  useEffect(() => {
    const prev = prevStatusRef.current;
    prevStatusRef.current = current?.status;
    if (prev && prev !== "SIGNED" && current?.status === "SIGNED") {
      void cache.invalidateQueries({ queryKey: ["review-preview-contract", documentId] });
      void cache.invalidateQueries({ queryKey: ["review-preview-addendum", documentId] });
      void cache.invalidateQueries({ queryKey: ["review-preview-billing", documentId] });
      void cache.invalidateQueries({ queryKey: ["review-preview-billing-pdf", documentId] });
      void cache.invalidateQueries({ queryKey: ["contract", documentId] });
      void cache.invalidateQueries({ queryKey: ["contracts"] });
      void cache.invalidateQueries({ queryKey: ["addendum", documentId] });
      void cache.invalidateQueries({ queryKey: ["billing"] });
      void cache.invalidateQueries({ queryKey: ["payment-sheet"] });
    }
  }, [cache, current?.status, documentId]);

  if (!supported) return null;
  if (!alwaysShow && (query.isError || !current)) return null;

  return (
    <Card
      size="small"
      title="Chi tiết phiên ký"
      style={{ display: "flex", flexDirection: "column", ...style }}
      styles={{
        body: {
          flex: 1,
          display: "flex",
          flexDirection: "column",
          justifyContent: !current ? "center" : "flex-start",
        },
      }}
      extra={
        <Space size={6}>
          {current ? (
            <Tag color={STATUS_COLORS[current.status]} style={{ marginInlineEnd: 0 }}>
              {STATUS_LABELS[current.status] ?? current.status}
            </Tag>
          ) : (
            <Tag color="default" style={{ marginInlineEnd: 0 }}>
              Chờ ký số
            </Tag>
          )}
          <Button
            type="text"
            size="small"
            aria-label="Làm mới phiên ký"
            icon={<ReloadOutlined spin={query.isFetching} />}
            onClick={() => void query.refetch()}
          />
        </Space>
      }
    >
      {!current ? (
        <Empty
          image={Empty.PRESENTED_IMAGE_SIMPLE}
          description={
            <Typography.Text type="secondary" style={{ fontSize: 12 }}>
              Chưa phát hành phiên ký. Sau khi Ban Giám đốc xác thực OTP Duyệt &amp; Ký, tiến trình
              ký điện tử sẽ tự động hiển thị tại đây.
            </Typography.Text>
          }
        />
      ) : (
        <>
          <Descriptions
            size="small"
            column={1}
            items={[
              {
                key: "id",
                label: "Mã phiên",
                children: (
                  <Typography.Text copyable style={{ fontSize: 12 }}>
                    {current.id}
                  </Typography.Text>
                ),
              },
              {
                key: "expires",
                label: "Hạn ký",
                children: <DateTimeText value={current.expiresAt} />,
              },
              {
                key: "signers",
                label: "Người ký",
                children: (
                  <Space orientation="vertical" size={2}>
                    {current.signers.map((s) => (
                      <div key={s.order} style={{ fontSize: 12 }}>
                        {s.name} · {s.email}
                      </div>
                    ))}
                  </Space>
                ),
              },
              ...(current.signedFileSha256
                ? [
                    {
                      key: "signedHash",
                      label: "SHA-256 bản ký",
                      children: (
                        <Typography.Text
                          copyable={{ text: current.signedFileSha256 }}
                          style={{ fontSize: 12, overflowWrap: "anywhere" }}
                        >
                          {current.signedFileSha256}
                        </Typography.Text>
                      ),
                    },
                  ]
                : []),
            ]}
          />
          {current.lastError && (
            <Alert
              type="warning"
              showIcon
              title="Thông tin xử lý"
              description={current.lastError}
              style={{ marginTop: 12 }}
            />
          )}
          {current.timeline.length > 0 && (
            <div style={{ marginTop: 16 }}>
              <Timeline
                items={current.timeline.map((e) => ({
                  key: e.id,
                  color: e.toStatus === "SIGNED" ? "green" : e.applied ? "blue" : "gray",
                  content: (
                    <>
                      <b>{STATUS_LABELS[e.toStatus] ?? e.toStatus}</b>{" "}
                      {!e.applied && <Tag>Bỏ qua cập nhật cũ</Tag>}
                      <div style={{ fontSize: 12, color: "rgba(0,0,0,0.45)" }}>
                        <DateTimeText value={e.at} showSeconds />
                      </div>
                    </>
                  ),
                }))}
              />
            </div>
          )}
        </>
      )}
    </Card>
  );
}
