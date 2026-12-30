import { useState } from "react";
import { useQuery } from "@tanstack/react-query";
import { Alert, Button, Collapse, Empty, Pagination, Spin, Tag, Timeline } from "antd";
import { http } from "@/shared/lib/http";
import { DateTimeText } from "@/shared/components/data/DateText";
import { errorMessage } from "@/shared/lib/problem";
import type { PageResponse } from "@/shared/types/api";

type Entry = {
  id: string;
  action: string;
  occurredAt: string;
  actorName: string;
  reason: string | null;
  before: Record<string, unknown> | null;
  after: Record<string, unknown>;
  changedFields: string[];
};
const labels: Record<string, string> = {
  CREATED: "Tạo khách hàng",
  UPDATED: "Cập nhật thông tin",
  SUSPENDED: "Tạm ngưng",
  REACTIVATED: "Kích hoạt lại",
  name: "Tên khách hàng",
  taxCode: "Mã số thuế",
  address: "Địa chỉ",
  representative: "Người đại diện",
  contacts: "Người liên hệ",
  status: "Trạng thái",
  statusReason: "Lý do",
};
const value = (v: unknown) =>
  v == null ? "Chưa có" : typeof v === "object" ? JSON.stringify(v, null, 2) : String(v);
export function CustomerHistoryTab({ customerId }: { customerId: string }) {
  const [page, setPage] = useState(1);
  const query = useQuery({
    queryKey: ["customer", customerId, "history", page],
    queryFn: () =>
      http
        .get<PageResponse<Entry>>(`/v1/customers/${customerId}/history`, {
          params: { page: page - 1, size: 10 },
        })
        .then((r) => r.data),
  });
  if (query.isLoading) return <Spin />;
  if (query.isError)
    return (
      <Alert
        type="error"
        showIcon
        title="Không tải được lịch sử"
        description={errorMessage(query.error)}
        action={<Button onClick={() => void query.refetch()}>Thử lại</Button>}
      />
    );
  if (!query.data?.items.length) return <Empty description="Chưa có lịch sử thay đổi" />;
  return (
    <>
      <Timeline
        items={query.data.items.map((entry) => ({
          key: entry.id,
          color: entry.action === "SUSPENDED" ? "orange" : "blue",
          content: (
            <>
              <strong>{labels[entry.action] ?? entry.action}</strong>
              <div>
                <DateTimeText value={entry.occurredAt} /> · {entry.actorName}
              </div>
              {entry.reason && <p>Lý do: {entry.reason}</p>}
              <div>
                {entry.changedFields.map((f) => (
                  <Tag key={f}>{labels[f] ?? f}</Tag>
                ))}
              </div>
              <Collapse
                size="small"
                style={{ marginTop: 12 }}
                items={[
                  {
                    key: "changes",
                    label: "Xem nội dung trước / sau",
                    children: entry.changedFields.map((f) => (
                      <div key={f} style={{ marginBottom: 16 }}>
                        <b>{labels[f] ?? f}</b>
                        <div
                          style={{
                            display: "grid",
                            gridTemplateColumns: "repeat(auto-fit,minmax(180px,1fr))",
                            gap: 12,
                          }}
                        >
                          {[entry.before?.[f], entry.after[f]].map((v, i) => (
                            <div key={i}>
                              <small>{i === 0 ? "Trước thay đổi" : "Sau thay đổi"}</small>
                              <pre
                                style={{
                                  whiteSpace: "pre-wrap",
                                  overflowWrap: "anywhere",
                                  background: "#f4f7fb",
                                  padding: 12,
                                  borderRadius: 8,
                                }}
                              >
                                {value(v)}
                              </pre>
                            </div>
                          ))}
                        </div>
                      </div>
                    )),
                  },
                ]}
              />
            </>
          ),
        }))}
      />
      <Pagination
        current={page}
        total={query.data.total}
        pageSize={10}
        onChange={setPage}
        showSizeChanger={false}
      />
    </>
  );
}
