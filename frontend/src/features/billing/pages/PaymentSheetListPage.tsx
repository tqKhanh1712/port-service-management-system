import { useState } from "react";
import { Button, Card, Flex, Select, Table, Typography } from "antd";
import { PlusOutlined } from "@ant-design/icons";
import { Link } from "react-router-dom";
import { Can } from "@/features/auth";
import { PageHeader } from "@/shared/components/page/PageHeader";
import { ProblemAlert } from "@/shared/components/feedback/ProblemAlert";
import { formatDate, formatNumber } from "@/shared/lib/format";
import { usePaymentSheets } from "../hooks/useBilling";
import { statusOptions } from "@/shared/lib/statusLabels";
import { StatusTag } from "@/shared/components/status/StatusTag";

export function PaymentSheetListPage() {
  const [page, setPage] = useState(0);
  const [status, setStatus] = useState<string>();
  const sheets = usePaymentSheets(status, page, 20);
  return (
    <>
      <PageHeader
        title="Thanh toán"
        subtitle="Bảng thanh toán từ hợp đồng và kỳ sản lượng đã khóa."
        extra={
          <Can permission="PaymentSheet.Create">
            <Link to="/billing/new">
              <Button type="primary" icon={<PlusOutlined />}>
                Lập bảng
              </Button>
            </Link>
          </Can>
        }
      />
      {sheets.isError && <ProblemAlert error={sheets.error} style={{ marginBottom: 16 }} />}
      <Card size="small">
        <Flex gap={10} align="center" wrap style={{ marginBottom: 12 }}>
          <Typography.Text type="secondary">
            <label htmlFor="billing-status">Trạng thái:</label>
          </Typography.Text>
          <Select
            id="billing-status"
            aria-label="Lọc trạng thái bảng thanh toán"
            value={status ?? "ALL"}
            style={{ width: 220 }}
            options={[{ value: "ALL", label: "Tất cả" }, ...statusOptions("PAYMENT_SHEET")]}
            onChange={(value) => {
              setStatus(value === "ALL" ? undefined : value);
              setPage(0);
            }}
          />
        </Flex>
        <Table
          rowKey="id"
          size="middle"
          loading={sheets.isFetching}
          scroll={{ x: "max-content" }}
          dataSource={sheets.data?.items ?? []}
          pagination={{
            current: page + 1,
            pageSize: 20,
            total: sheets.data?.total ?? 0,
            showSizeChanger: false,
            onChange: (value) => setPage(value - 1),
          }}
          columns={[
            {
              title: "Số bảng",
              render: (_, row) => <Link to={`/billing/${row.id}`}>{row.number}</Link>,
            },
            {
              title: "Kỳ",
              render: (_, row) => `${formatDate(row.periodFrom)} – ${formatDate(row.periodTo)}`,
            },
            {
              title: "Trạng thái",
              render: (_, row) => <StatusTag kind="PAYMENT_SHEET" status={row.status} />,
            },
            {
              title: "Tổng thanh toán",
              align: "right",
              render: (_, row) => (
                <span className="pf-money">
                  {formatNumber(row.grandTotal)} {row.currency}
                </span>
              ),
            },
          ]}
        />
      </Card>
    </>
  );
}
