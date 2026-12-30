import { issueFromError } from "../lib/relatedData";
import { useState } from "react";
import { Empty, Table, Typography } from "antd";
import { MoneyText } from "@/shared/components/data/MoneyText";
import { CustomerPaymentStatus } from "./CustomerPaymentStatus";
import type { CustomerPaymentSheet } from "../api/customers";
import { useCustomerPaymentSheets } from "../hooks/useCustomers";
import { CustomerRelatedState } from "./CustomerRelatedState";

export function CustomerPaymentSheetsTab({ customerId }: { customerId: string }) {
  const [page, setPage] = useState(1);
  const query = useCustomerPaymentSheets(customerId, page - 1);
  if (query.isError)
    return (
      <CustomerRelatedState
        section="paymentSheets"
        reason={issueFromError(query.error)}
        retry={() => void query.refetch()}
        loading={query.isFetching}
      />
    );
  return (
    <Table<CustomerPaymentSheet>
      rowKey="id"
      size="small"
      loading={query.isLoading}
      dataSource={query.data?.items ?? []}
      scroll={{ x: 480 }}
      pagination={{
        current: page,
        pageSize: 10,
        total: query.data?.total ?? 0,
        onChange: setPage,
        showSizeChanger: false,
      }}
      locale={{
        emptyText: (
          <Empty image={Empty.PRESENTED_IMAGE_SIMPLE} description="Chưa có bảng thanh toán." />
        ),
      }}
      columns={[
        {
          title: "Số bảng thanh toán",
          dataIndex: "number",
          render: (number: string) => <Typography.Text strong>{number}</Typography.Text>,
        },
        {
          title: "Giá trị",
          key: "total",
          align: "right",
          render: (_, row) => <MoneyText value={row.total} currency={row.currency} />,
        },
        {
          title: "Trạng thái",
          dataIndex: "status",
          render: (status: string) => <CustomerPaymentStatus status={status} />,
        },
      ]}
    />
  );
}
