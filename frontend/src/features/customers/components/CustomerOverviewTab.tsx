import {
  Alert,
  Button,
  Card,
  Col,
  Empty,
  List,
  Row,
  Skeleton,
  Statistic,
  Tag,
  Typography,
} from "antd";
import { Link } from "react-router-dom";

import { DateRangeText } from "@/shared/components/data/DateText";
import { MoneyText } from "@/shared/components/data/MoneyText";
import { StatusTag } from "@/shared/components/status/StatusTag";
import { errorMessage } from "@/shared/lib/problem";
import { statusLabel } from "@/shared/lib/statusLabels";

import type { OverviewWarning } from "../api/customers";
import { useCustomerOverview } from "../hooks/useCustomers";
import { warningText } from "../lib/overviewWarnings";

import { CustomerPaymentStatus } from "./CustomerPaymentStatus";
import { CustomerRelatedState } from "./CustomerRelatedState";

const KPI_STATUSES = ["ACTIVE", "UNDER_REVIEW", "DRAFT", "EXPIRED"];

function warningLink(warning: OverviewWarning): string | null {
  if (warning.documentType === "CONTRACT") return `/contracts/${warning.documentId}`;
  if (warning.documentType === "PRICE_LIST") return `/pricing/${warning.documentId}`;
  return null;
}

export function CustomerOverviewTab({ customerId }: { customerId: string }) {
  const query = useCustomerOverview(customerId);
  if (query.isLoading) return <Skeleton active paragraph={{ rows: 6 }} />;
  if (query.isError || !query.data)
    return (
      <Alert
        type="error"
        showIcon
        title="Không tải được tổng quan"
        description={errorMessage(query.error)}
        action={
          <Button loading={query.isFetching} onClick={() => void query.refetch()}>
            Thử lại
          </Button>
        }
      />
    );

  const { sections, warnings, issues } = query.data;
  const contracts = sections.contracts;
  const priceLists = sections.priceLists;
  const payments = sections.paymentSheets;

  return (
    <div className="cus-overview" style={{ display: "flex", flexDirection: "column", gap: 16 }}>
      {issues.map((issue) => (
        <CustomerRelatedState
          key={issue.section}
          {...issue}
          retry={() => void query.refetch()}
          loading={query.isFetching}
        />
      ))}

      {warnings.length > 0 && (
        <Card size="small" title={`Cần chú ý (${warnings.length})`}>
          <List
            size="small"
            dataSource={warnings}
            renderItem={(warning) => {
              const link = warningLink(warning);
              const text = warningText(warning);
              return (
                <List.Item>
                  <Tag color={warning.daysLeft <= 7 ? "red" : "orange"}>
                    {warning.daysLeft <= 0 ? "Hôm nay" : `${warning.daysLeft} ngày`}
                  </Tag>
                  {link ? <Link to={link}>{text}</Link> : text}
                </List.Item>
              );
            }}
          />
        </Card>
      )}

      {contracts && (
        <Row gutter={[12, 12]}>
          <Col xs={12} md={4}>
            <Card size="small">
              <Statistic title="Tổng hợp đồng" value={contracts.total} />
            </Card>
          </Col>
          {KPI_STATUSES.map((status) => (
            <Col xs={12} md={5} key={status}>
              <Card size="small">
                <Statistic
                  title={statusLabel("CONTRACT", status)}
                  value={contracts.byStatus[status] ?? 0}
                />
              </Card>
            </Col>
          ))}
        </Row>
      )}

      <Row gutter={[16, 16]}>
        {contracts && (
          <Col xs={24} lg={14}>
            <Card size="small" title="Hợp đồng gần đây">
              <List
                size="small"
                dataSource={contracts.items}
                locale={{
                  emptyText: (
                    <Empty image={Empty.PRESENTED_IMAGE_SIMPLE} description="Chưa có hợp đồng." />
                  ),
                }}
                renderItem={(contract) => (
                  <List.Item extra={<StatusTag kind="CONTRACT" status={contract.status} />}>
                    <List.Item.Meta
                      title={<Link to={`/contracts/${contract.id}`}>{contract.number}</Link>}
                      description={
                        <>
                          <DateRangeText from={contract.effectiveFrom} to={contract.effectiveTo} />
                          {contract.value != null && (
                            <>
                              {" · "}
                              <MoneyText
                                short
                                value={contract.value}
                                currency={contract.currency}
                              />
                            </>
                          )}
                        </>
                      }
                    />
                  </List.Item>
                )}
              />
            </Card>
          </Col>
        )}
        {priceLists && (
          <Col xs={24} lg={10}>
            <Card size="small" title="Bảng giá đang hiệu lực">
              <List
                size="small"
                dataSource={priceLists.effective}
                locale={{
                  emptyText: (
                    <Empty
                      image={Empty.PRESENTED_IMAGE_SIMPLE}
                      description="Chưa có bảng giá riêng đang hiệu lực."
                    />
                  ),
                }}
                renderItem={(list) => (
                  <List.Item>
                    <List.Item.Meta
                      title={
                        <Link to={`/pricing/${list.id}`}>
                          {list.code} · v{list.listVersion}
                        </Link>
                      }
                      description={
                        <>
                          {list.serviceType} ·{" "}
                          <DateRangeText from={list.validFrom} to={list.validTo} />
                        </>
                      }
                    />
                  </List.Item>
                )}
              />
            </Card>
          </Col>
        )}
        {payments && (
          <Col xs={24}>
            <Card size="small" title="Bảng thanh toán gần đây">
              <Row gutter={[16, 16]} style={{ marginBottom: 16 }}>
                <Col xs={24} md={8}>
                  <Statistic title="Tổng bảng thanh toán" value={payments.total} />
                </Col>
                <Col xs={24} md={16}>
                  <Typography.Text type="secondary">Giá trị chưa thanh toán</Typography.Text>
                  <div>
                    {payments.outstandingTotal ? (
                      <MoneyText
                        strong
                        value={payments.outstandingTotal.amount}
                        currency={payments.outstandingTotal.currency}
                      />
                    ) : (
                      <Typography.Text>
                        Không có tổng tiền chung; xem giá trị và loại tiền trên từng bảng.
                      </Typography.Text>
                    )}
                  </div>
                </Col>
              </Row>
              <List
                size="small"
                dataSource={payments.latest}
                locale={{
                  emptyText: (
                    <Empty
                      image={Empty.PRESENTED_IMAGE_SIMPLE}
                      description="Chưa có bảng thanh toán."
                    />
                  ),
                }}
                renderItem={(sheet) => (
                  <List.Item extra={<CustomerPaymentStatus status={sheet.status} />}>
                    <List.Item.Meta
                      title={sheet.number}
                      description={<MoneyText value={sheet.total} currency={sheet.currency} />}
                    />
                  </List.Item>
                )}
              />
            </Card>
          </Col>
        )}
      </Row>
    </div>
  );
}
