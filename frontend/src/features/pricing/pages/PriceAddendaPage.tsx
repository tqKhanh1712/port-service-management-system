import { Alert, App, Button, Card, Flex, Table, Tag, Typography } from "antd";
import { useQuery } from "@tanstack/react-query";
import { Link, useSearchParams } from "react-router-dom";

import { Can } from "@/features/auth";
import { DateText } from "@/shared/components/data/DateText";
import { MoneyText } from "@/shared/components/data/MoneyText";
import { ProblemAlert } from "@/shared/components/feedback/ProblemAlert";
import { PageHeader } from "@/shared/components/page/PageHeader";
import { useIdempotentMutation } from "@/shared/hooks/useIdempotentMutation";
import { todayIso } from "@/shared/lib/format";
import { errorMessage } from "@/shared/lib/problem";

import { applyPriceAddendum, fetchPriceAddenda, type PricingAddendum } from "../api/addenda";
import { ContractSelect } from "../components/ScopeTargetSelect";

export function PriceAddendaPage() {
  const [params, setParams] = useSearchParams();
  const contractId = params.get("contractId");
  const { message } = App.useApp();
  const query = useQuery({
    queryKey: ["price-addenda", contractId],
    queryFn: () => fetchPriceAddenda(contractId!),
    enabled: !!contractId,
    refetchInterval: (q) =>
      q.state.data?.some((a) => a.status === "APPLIED" && !a.pricing) ? 2000 : false,
  });
  const apply = useIdempotentMutation((id: string, key) => applyPriceAddendum(id, key), {
    onSuccess: () => {
      message.success("Đã gửi áp dụng phụ lục. Kết quả giá sẽ được cập nhật tự động.");
      void query.refetch();
    },
    onError: (e) => message.error(errorMessage(e)),
  });

  return (
    <>
      <PageHeader
        title="Phụ lục đổi giá"
        subtitle="Theo dõi bảng giá sinh từ phụ lục đã được phê duyệt của hợp đồng."
        extra={
          <Link to="/pricing">
            <Button>Về bảng giá</Button>
          </Link>
        }
      />
      <Card size="small" style={{ marginBottom: 16 }}>
        <ContractSelect
          value={contractId}
          onChange={(id) => setParams(id ? { contractId: id } : {})}
        />
      </Card>
      <Alert
        type="info"
        showIcon
        style={{ marginBottom: 16 }}
        title="Chỉ phụ lục đã duyệt và đến ngày hiệu lực mới được áp dụng. Phụ lục chạm kỳ đã tính tiền sẽ cần hồ sơ điều chỉnh."
      />
      {query.isError && <ProblemAlert error={query.error} />}
      <Table<PricingAddendum>
        rowKey="id"
        loading={query.isLoading}
        dataSource={query.data ?? []}
        scroll={{ x: 800 }}
        columns={[
          { title: "Phụ lục", dataIndex: "number" },
          {
            title: "Hiệu lực từ",
            dataIndex: "effectiveFrom",
            render: (value: string) => <DateText value={value} />,
          },
          {
            title: "Xử lý giá",
            render: (_, row) =>
              row.pricing?.status === "NEEDS_ADJUSTMENT" ? (
                <Alert type="warning" title="Cần xử lý" description={row.pricing.detail} />
              ) : row.pricing?.status === "APPLIED" ? (
                <Tag color="green">Đã tạo bảng giá</Tag>
              ) : (
                <Tag>
                  {row.status === "APPROVED"
                    ? "Đã duyệt"
                    : row.status === "APPLIED"
                      ? "Đang đồng bộ giá"
                      : row.status}
                </Tag>
              ),
          },
          {
            title: "Bảng giá",
            render: (_, row) => (
              <Flex vertical>
                {row.pricing?.priceListIds.map((id, i) => (
                  <Link key={id} to={`/pricing/${id}`}>
                    Mở bảng giá {i + 1}
                  </Link>
                ))}
              </Flex>
            ),
          },
          {
            title: "Thao tác",
            render: (_, row) => (
              <Can permission="PriceList.Create">
                <Button
                  disabled={row.status !== "APPROVED" || row.effectiveFrom > todayIso()}
                  loading={apply.isPending}
                  onClick={() => {
                    apply.resetKey();
                    apply.mutate(row.id);
                  }}
                >
                  Áp dụng
                </Button>
              </Can>
            ),
          },
        ]}
        expandable={{
          expandedRowRender: (row) => (
            <Flex vertical gap={6}>
              {row.lines.map((l) => (
                <Typography.Text key={l.serviceCode}>
                  {l.serviceCode}: <MoneyText value={l.unitPrice} currency={l.currency} />
                </Typography.Text>
              ))}
            </Flex>
          ),
        }}
      />
    </>
  );
}
