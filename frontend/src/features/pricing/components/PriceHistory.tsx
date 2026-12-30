import { useQuery } from "@tanstack/react-query";
import { Table } from "antd";

import { uomLabel } from "@/features/catalog/api/catalog";
import { DateTimeText } from "@/shared/components/data/DateText";
import { MoneyText } from "@/shared/components/data/MoneyText";
import { ProblemAlert } from "@/shared/components/feedback/ProblemAlert";
import { StatusTag } from "@/shared/components/status/StatusTag";

import { fetchPriceHistory, type PriceAudit } from "../api/priceLists";

const ACTIONS: Record<string, string> = {
  CREATED: "Tạo bản nháp",
  CREATED_FROM_ADDENDUM: "Tạo từ phụ lục đã duyệt",
  HEADER_UPDATED: "Sửa thông tin",
  LINES_REPLACED: "Sửa dòng giá",
  SUBMITTED: "Gửi duyệt",
  APPROVED: "Phê duyệt",
  EFFECTIVE: "Bắt đầu hiệu lực",
  SUPERSEDED: "Thay thế bởi phiên bản mới",
  EXPIRED: "Hết hiệu lực",
  REJECTED: "Từ chối",
  REVISION_REQUESTED: "Yêu cầu chỉnh sửa",
  REVISED: "Sửa lại",
  CANCELLED: "Hủy bản nháp",
  BILLING_USED: "Sử dụng lập thanh toán",
  VALIDITY_SHORTENED: "Cắt hiệu lực cho phiên bản mới",
};

export function PriceHistory({ id }: { id: string }) {
  const query = useQuery({ queryKey: ["price-history", id], queryFn: () => fetchPriceHistory(id) });
  if (query.isError) return <ProblemAlert error={query.error} />;
  return (
    <Table<PriceAudit>
      rowKey="id"
      size="small"
      loading={query.isLoading}
      dataSource={query.data ?? []}
      pagination={{ pageSize: 10 }}
      scroll={{ x: 600 }}
      columns={[
        {
          title: "Thời điểm",
          dataIndex: "at",
          render: (at: string) => <DateTimeText value={at} />,
        },
        { title: "Người thực hiện", dataIndex: "actorName" },
        {
          title: "Thao tác",
          render: (_, row) => ACTIONS[row.action] ?? row.action,
        },
        {
          title: "Trạng thái",
          render: (_, row) => (
            <>
              {row.beforeSnapshot && row.beforeSnapshot.status !== row.snapshot.status && (
                <>
                  <StatusTag kind="PRICE_LIST" status={row.beforeSnapshot.status} /> →{" "}
                </>
              )}
              <StatusTag kind="PRICE_LIST" status={row.snapshot.status} />
            </>
          ),
        },
        { title: "Ghi chú / Lý do", dataIndex: "comment" },
      ]}
      expandable={{
        expandedRowRender: (row) => (
          <Table
            rowKey="service_code"
            size="small"
            pagination={false}
            dataSource={row.snapshot.lines}
            columns={[
              { title: "Dịch vụ", dataIndex: "service_code" },
              {
                title: "Đơn giá đã lưu",
                dataIndex: "unit_price",
                render: (value: number) => (
                  <MoneyText value={value} currency={row.snapshot.currency} />
                ),
              },
              { title: "ĐVT", dataIndex: "uom", render: (value: string) => uomLabel(value) },
              { title: "SL tối thiểu", dataIndex: "min_qty" },
            ]}
          />
        ),
      }}
    />
  );
}
