import { useCallback, useEffect, useMemo } from "react";
import { useQuery } from "@tanstack/react-query";
import { Alert, Button, Card, Descriptions, Empty, Space, Spin, Table, Tabs, Tag, Typography } from "antd";
import { DownloadOutlined, ExportOutlined, ReloadOutlined } from "@ant-design/icons";

import { billingApi, type PaymentSheetLine } from "@/features/billing/api/billing";
import { uomLabel } from "@/features/catalog/api/catalog";
import { fetchAddendum, fetchAddendumPdf } from "@/features/contracts/api/addenda";
import { fetchContract, fetchContractPdf } from "@/features/contracts/api/contracts";
import { fetchSignedOrDocumentPdf } from "@/features/contracts/api/pdf";
import { InlinePdfReviewPanel } from "@/features/contracts/components/InlinePdfReviewPanel";
import { fetchPriceList, type PriceLine } from "@/features/pricing/api/priceLists";
import { ScopeTag } from "@/features/pricing/components/ScopeTag";
import { DateRangeText } from "@/shared/components/data/DateText";
import { MoneyText } from "@/shared/components/data/MoneyText";
import { formatDate, formatNumber } from "@/shared/lib/format";
import { errorMessage } from "@/shared/lib/problem";

interface Props {
  documentType: string;
  documentId: string;
  documentNumber?: string | null;
}

export function ReviewDocumentPreview({ documentType, documentId, documentNumber }: Props) {
  if (documentType === "CONTRACT") {
    return <ContractReviewPreview documentId={documentId} fallbackNumber={documentNumber} />;
  }
  if (documentType === "ADDENDUM") {
    return <AddendumReviewPreview documentId={documentId} fallbackNumber={documentNumber} />;
  }
  if (documentType === "PAYMENT_SHEET") {
    return <PaymentSheetReviewPreview documentId={documentId} fallbackNumber={documentNumber} />;
  }
  if (documentType === "PRICE_LIST") {
    return <PriceListReviewPreview documentId={documentId} />;
  }
  return null;
}

function ContractReviewPreview({
  documentId,
  fallbackNumber,
}: {
  documentId: string;
  fallbackNumber?: string | null;
}) {
  const query = useQuery({
    queryKey: ["review-preview-contract", documentId],
    queryFn: () => fetchContract(documentId),
    retry: false,
  });

  const signingState = query.data?.signingState ?? "NOT_REQUIRED";
  const loadPdf = useCallback(
    () =>
      fetchSignedOrDocumentPdf("CONTRACT", documentId, signingState, () =>
        fetchContractPdf(documentId),
      ),
    [documentId, signingState],
  );

  if (query.isPending) {
    return (
      <Card size="small" title="Xem nhanh hợp đồng">
        <div style={{ textAlign: "center", padding: "32px 0" }}>
          <Spin tip="Đang tải hợp đồng..." />
        </div>
      </Card>
    );
  }
  if (query.isError || !query.data) return null;

  return (
    <InlinePdfReviewPanel
      documentType="CONTRACT"
      documentId={documentId}
      documentNumber={query.data.number || fallbackNumber || "Hợp đồng"}
      loadPdf={loadPdf}
      requiresESign={query.data.requiresESign}
      versionKey={`${query.data.version ?? 0}-${query.data.signingState}`}
      allowCommenting={query.data.status !== "CANCELLED"}
      height={620}
    />
  );
}

function AddendumReviewPreview({
  documentId,
  fallbackNumber,
}: {
  documentId: string;
  fallbackNumber?: string | null;
}) {
  const query = useQuery({
    queryKey: ["review-preview-addendum", documentId],
    queryFn: () => fetchAddendum(documentId),
    retry: false,
  });

  const signingState = query.data?.signingState ?? "NOT_REQUIRED";
  const loadPdf = useCallback(
    () =>
      fetchSignedOrDocumentPdf("ADDENDUM", documentId, signingState, () =>
        fetchAddendumPdf(documentId),
      ),
    [documentId, signingState],
  );

  if (query.isPending) {
    return (
      <Card size="small" title="Xem nhanh phụ lục">
        <div style={{ textAlign: "center", padding: "32px 0" }}>
          <Spin tip="Đang tải phụ lục..." />
        </div>
      </Card>
    );
  }
  if (query.isError || !query.data) return null;

  return (
    <InlinePdfReviewPanel
      documentType="ADDENDUM"
      documentId={documentId}
      documentNumber={query.data.number || fallbackNumber || "Phụ lục"}
      loadPdf={loadPdf}
      requiresESign={query.data.requiresESign}
      versionKey={`${query.data.version ?? 0}-${query.data.signingState}`}
      allowCommenting={query.data.status !== "CANCELLED"}
      height={620}
    />
  );
}

function PaymentSheetReviewPreview({
  documentId,
  fallbackNumber,
}: {
  documentId: string;
  fallbackNumber?: string | null;
}) {
  const detailQuery = useQuery({
    queryKey: ["review-preview-billing", documentId],
    queryFn: () => billingApi.detail(documentId),
    retry: false,
  });

  const sheet = detailQuery.data?.sheet;
  const pdfQuery = useQuery({
    queryKey: [
      "review-preview-billing-pdf",
      documentId,
      sheet?.status ?? "",
      sheet?.version ?? 0,
      sheet?.signedFileId ?? "",
    ],
    queryFn: () => billingApi.signedOrOriginalPdf(sheet!),
    enabled: !!sheet,
    staleTime: 0,
    gcTime: 0,
    retry: false,
  });

  const pdfUrl = useMemo(
    () => (pdfQuery.data ? URL.createObjectURL(pdfQuery.data) : null),
    [pdfQuery.data],
  );

  useEffect(() => {
    return () => {
      if (pdfUrl) URL.revokeObjectURL(pdfUrl);
    };
  }, [pdfUrl]);

  if (detailQuery.isPending) {
    return (
      <Card size="small" title="Chi tiết bảng thanh toán">
        <div style={{ textAlign: "center", padding: "32px 0" }}>
          <Spin tip="Đang tải chi tiết bảng thanh toán..." />
        </div>
      </Card>
    );
  }
  if (detailQuery.isError || !detailQuery.data || !sheet) return null;

  const docNo = sheet.number || fallbackNumber || "BangThanhToan";
  const downloadPdf = () => {
    if (!pdfUrl) return;
    const link = document.createElement("a");
    link.href = pdfUrl;
    link.download = `${docNo.replace(/\//g, "-")}.pdf`;
    document.body.appendChild(link);
    link.click();
    link.remove();
  };

  return (
    <Card
      size="small"
      title={`Chi tiết chứng từ (${docNo})`}
      extra={
        <Space size="small">
          <Button
            size="small"
            icon={<ReloadOutlined />}
            loading={detailQuery.isFetching || pdfQuery.isFetching}
            onClick={() => {
              void detailQuery.refetch().then(() => pdfQuery.refetch());
            }}
          >
            Tải lại PDF
          </Button>
          <Button size="small" icon={<DownloadOutlined />} disabled={!pdfUrl} onClick={downloadPdf}>
            Tải về
          </Button>
          <Button
            size="small"
            icon={<ExportOutlined />}
            disabled={!pdfUrl}
            onClick={() => pdfUrl && window.open(pdfUrl, "_blank", "noopener")}
          >
            Mở tab mới
          </Button>
        </Space>
      }
    >
      <Tabs
        defaultActiveKey="pdf"
        items={[
          {
            key: "pdf",
            label: "Bản PDF trực tiếp",
            children:
              pdfQuery.isPending || pdfQuery.isFetching ? (
                <div style={{ textAlign: "center", padding: "64px 0" }}>
                  <Spin tip="Đang tải bản PDF..." />
                </div>
              ) : pdfQuery.isError ? (
                <Alert
                  type="error"
                  showIcon
                  title="Không thể hiển thị PDF trực tiếp"
                  description={errorMessage(pdfQuery.error)}
                />
              ) : pdfUrl ? (
                <iframe
                  title={`Xem PDF ${docNo}`}
                  src={pdfUrl}
                  style={{
                    width: "100%",
                    height: 620,
                    border: "1px solid #d9d9d9",
                    borderRadius: 6,
                    background: "#f5f5f5",
                  }}
                />
              ) : null,
          },
          {
            key: "lines",
            label: `Bảng chi tiết dịch vụ (${detailQuery.data.lines.length})`,
            children: (
              <>
                <Descriptions
                  size="small"
                  column={{ xs: 1, sm: 3 }}
                  style={{ marginBottom: 12 }}
                  items={[
                    {
                      key: "period",
                      label: "Kỳ thanh toán",
                      children: `${formatDate(sheet.periodFrom)} – ${formatDate(sheet.periodTo)}`,
                    },
                    {
                      key: "subtotal",
                      label: "Thành tiền",
                      children: `${formatNumber(sheet.subtotal)} ${sheet.currency}`,
                    },
                    {
                      key: "total",
                      label: "Tổng thanh toán",
                      children: (
                        <Typography.Text strong>
                          {formatNumber(sheet.grandTotal)} {sheet.currency}
                        </Typography.Text>
                      ),
                    },
                  ]}
                />
                <Table<PaymentSheetLine>
                  rowKey="id"
                  size="small"
                  pagination={false}
                  scroll={{ x: 640 }}
                  dataSource={detailQuery.data.lines}
                  columns={[
                    { title: "Dịch vụ", dataIndex: "serviceNameSnapshot" },
                    {
                      title: "Khoảng tính phí",
                      key: "segment",
                      render: (_, line) =>
                        `${formatDate(line.segmentFrom)} – ${formatDate(line.segmentTo)}`,
                    },
                    {
                      title: "SL tính phí",
                      key: "qty",
                      align: "right",
                      render: (_, line) => `${formatNumber(line.billedQuantity)} ${line.uomSnapshot}`,
                    },
                    {
                      title: "Đơn giá",
                      dataIndex: "unitPriceSnapshot",
                      align: "right",
                      render: (v: number) => formatNumber(v),
                    },
                    {
                      title: "Thành tiền",
                      dataIndex: "amount",
                      align: "right",
                      render: (v: number) => formatNumber(v),
                    },
                    {
                      title: "Thuế",
                      key: "tax",
                      align: "right",
                      render: (_, line) =>
                        `${formatNumber(line.taxAmount)} (${Math.round((line.taxRateSnapshot ?? 0) * 100)}%)`,
                    },
                  ]}
                />
              </>
            ),
          },
        ]}
      />
    </Card>
  );
}

function PriceListReviewPreview({ documentId }: { documentId: string }) {
  const query = useQuery({
    queryKey: ["review-preview-pricing", documentId],
    queryFn: () => fetchPriceList(documentId),
    retry: false,
  });

  if (query.isPending) {
    return (
      <Card size="small" title="Chi tiết dòng giá">
        <div style={{ textAlign: "center", padding: "32px 0" }}>
          <Spin tip="Đang tải bảng giá..." />
        </div>
      </Card>
    );
  }
  if (query.isError || !query.data) return null;

  const detail = query.data;

  return (
    <Card
      size="small"
      title={
        <Space wrap>
          <span>Chi tiết bảng giá ({detail.code} · v{detail.listVersion})</span>
          <ScopeTag scope={detail.scope} />
          <Tag>{detail.currency}</Tag>
        </Space>
      }
    >
      <Descriptions
        size="small"
        column={{ xs: 1, sm: 2 }}
        style={{ marginBottom: 12 }}
        items={[
          {
            key: "range",
            label: "Hiệu lực",
            children: <DateRangeText from={detail.validFrom} to={detail.validTo} />,
          },
          {
            key: "note",
            label: "Ghi chú",
            children: detail.note || "—",
          },
        ]}
      />
      <Table<PriceLine>
        rowKey="serviceCode"
        size="small"
        pagination={false}
        scroll={{ x: 560 }}
        dataSource={detail.lines}
        locale={{
          emptyText: <Empty image={Empty.PRESENTED_IMAGE_SIMPLE} description="Chưa có dòng giá." />,
        }}
        columns={[
          {
            title: "Dịch vụ",
            key: "service",
            render: (_, line) => (
              <div>
                <Typography.Text code>{line.serviceCode}</Typography.Text>
                {line.serviceName && (
                  <div>
                    <Typography.Text type="secondary">{line.serviceName}</Typography.Text>
                  </div>
                )}
              </div>
            ),
          },
          { title: "ĐVT", dataIndex: "uom", render: (uom: string) => uomLabel(uom) },
          {
            title: "Đơn giá",
            dataIndex: "unitPrice",
            align: "right",
            render: (price: number) => <MoneyText value={price} currency={detail.currency} />,
          },
          {
            title: "SL tối thiểu",
            dataIndex: "minQty",
            align: "right",
            render: (qty: number) => formatNumber(qty),
          },
          { title: "Ghi chú", dataIndex: "note", render: (v?: string | null) => v || "—" },
        ]}
      />
    </Card>
  );
}
