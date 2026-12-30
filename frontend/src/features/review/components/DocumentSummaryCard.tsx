import type { CSSProperties } from "react";
import { Button, Card, Descriptions, Flex, Tag, Typography } from "antd";
import { ExportOutlined } from "@ant-design/icons";

import type { InstanceView } from "@/features/workflow";
import { DateTimeText } from "@/shared/components/data/DateText";
import { MoneyText } from "@/shared/components/data/MoneyText";
import { DocumentLink } from "@/shared/components/document/DocumentLink";
import { documentTypeLabel } from "@/shared/lib/statusLabels";

export function DocumentSummaryCard({
  instance,
  style,
}: {
  instance: InstanceView;
  style?: CSSProperties;
}) {
  const doc = instance.document;
  return (
    <Card
      size="small"
      title="Tóm tắt hồ sơ"
      style={{ display: "flex", flexDirection: "column", ...style }}
      styles={{
        body: {
          flex: 1,
          display: "flex",
          flexDirection: "column",
          justifyContent: "space-between",
          gap: 14,
          padding: 16,
        },
      }}
      extra={
        <DocumentLink type={instance.documentType} id={instance.documentId}>
          <Button size="small" type="link" icon={<ExportOutlined />}>
            Mở hồ sơ gốc
          </Button>
        </DocumentLink>
      }
    >
      <div
        style={{
          background: "#f8fafc",
          border: "1px solid var(--pf-border)",
          borderRadius: 8,
          padding: "14px 16px",
        }}
      >
        <Flex justify="space-between" align="flex-start" gap={16} wrap>
          <div style={{ flex: 1, minWidth: 220 }}>
            <Flex align="center" gap={8} wrap style={{ marginBottom: 6 }}>
              <Tag color="blue" style={{ marginInlineEnd: 0 }}>
                {documentTypeLabel(instance.documentType)}
              </Tag>
              {doc.number && (
                <Typography.Text strong style={{ color: "var(--pf-brand)", fontSize: 13 }}>
                  {doc.number}
                </Typography.Text>
              )}
            </Flex>
            <Typography.Title level={5} style={{ margin: "0 0 4px", fontSize: 15, lineHeight: 1.4 }}>
              {doc.title ?? "—"}
            </Typography.Title>
            {doc.customerName && (
              <Typography.Text type="secondary" style={{ fontSize: 13 }}>
                Khách hàng:{" "}
                <Typography.Text strong style={{ fontSize: 13 }}>
                  {doc.customerName}
                </Typography.Text>
              </Typography.Text>
            )}
          </div>
          {doc.amount !== null && (
            <div style={{ textAlign: "right", flexShrink: 0 }}>
              <Typography.Text type="secondary" style={{ fontSize: 12, display: "block" }}>
                Giá trị hồ sơ
              </Typography.Text>
              <Typography.Text
                strong
                style={{ fontSize: 20, color: "var(--pf-brand)", lineHeight: 1.3 }}
              >
                <MoneyText value={doc.amount} currency={doc.currency} />
              </Typography.Text>
            </div>
          )}
        </Flex>
      </div>

      <Descriptions
        size="small"
        bordered
        column={{ xs: 1, sm: 2 }}
        items={[
          {
            key: "submitter",
            label: "Người gửi",
            children: instance.submitter.fullName ?? "—",
          },
          {
            key: "submittedAt",
            label: "Gửi lúc",
            children: <DateTimeText value={instance.submittedAt} />,
          },
          {
            key: "version",
            label: "Quy trình",
            children: `Phiên bản ${instance.definitionVersion}`,
          },
          {
            key: "round",
            label: "Vòng duyệt",
            children: `Vòng ${instance.round}`,
          },
        ]}
      />
    </Card>
  );
}
