import { useState } from "react";
import { Alert, Button, Card, Descriptions, Form, Select, Space, Table, Typography } from "antd";
import { useQuery } from "@tanstack/react-query";
import { Link } from "react-router-dom";

import { ProblemAlert } from "@/shared/components/feedback/ProblemAlert";
import { PageHeader } from "@/shared/components/page/PageHeader";
import { formatDate, formatNumber } from "@/shared/lib/format";

import { billingApi, type PaymentSheetDetail } from "../api/billing";
import { useCreatePaymentSheet, usePaymentSheets } from "../hooks/useBilling";

interface FormValues {
  contractId: string;
  periodId: string;
}

export function CreatePaymentSheetPage() {
  const [created, setCreated] = useState<PaymentSheetDetail | null>(null);
  const create = useCreatePaymentSheet();
  const [form] = Form.useForm<FormValues>();
  const contractId = Form.useWatch("contractId", form);
  const periodId = Form.useWatch("periodId", form);
  const choices = useQuery({
    queryKey: ["billing", "choices", contractId],
    queryFn: () => billingApi.createOptions(contractId),
  });
  const options = useQuery({
    queryKey: ["billing", "create-options", contractId, periodId],
    queryFn: () => billingApi.createOptions(contractId, periodId),
    enabled: !!contractId && !!periodId,
  });
  const existing = usePaymentSheets(undefined, 0, 100);
  const contract = choices.data?.contracts.find((item) => item.id === contractId);
  const period = choices.data?.periods.find((item) => item.id === periodId);
  const volumeRows = options.data?.volumes ?? [];
  const serviceByCode = new Map<string, NonNullable<typeof options.data>["services"][number]>();
  for (const item of options.data?.services ?? []) {
    if (!serviceByCode.has(`${item.code}:${item.segmentFrom}:${item.segmentTo}`))
      serviceByCode.set(`${item.code}:${item.segmentFrom}:${item.segmentTo}`, item);
  }
  const missingPrice = volumeRows.some(
    (line) => !serviceByCode.has(`${line.serviceCode}:${line.segmentFrom}:${line.segmentTo}`),
  );
  const alreadyCreated =
    !!period &&
    existing.data?.items.some(
      (sheet) =>
        sheet.kind === "ORIGINAL" &&
        sheet.contractId === contractId &&
        sheet.periodId === period.id &&
        sheet.status !== "REJECTED",
    );

  return (
    <>
      <PageHeader
        title="Lập bảng thanh toán"
        subtitle="Chọn hợp đồng và kỳ; sản lượng, dịch vụ và bảng giá được lấy từ dữ liệu hệ thống."
        extra={
          <Link to="/billing">
            <Button>Hủy</Button>
          </Link>
        }
      />
      {options.isError && <ProblemAlert error={options.error} style={{ marginBottom: 16 }} />}
      {choices.isError && <ProblemAlert error={choices.error} style={{ marginBottom: 16 }} />}
      {create.isError && <ProblemAlert error={create.error} style={{ marginBottom: 16 }} />}
      {created && (
        <Card title={`Đã lập bảng ${created.sheet.number}`} style={{ marginBottom: 16 }}>
          <Typography.Paragraph>
            Thành tiền: {formatNumber(created.sheet.subtotal)} {created.sheet.currency} · Thuế:{" "}
            {formatNumber(created.sheet.taxTotal)} {created.sheet.currency} · Tổng:{" "}
            {formatNumber(created.sheet.grandTotal)} {created.sheet.currency}
          </Typography.Paragraph>
          <Table
            rowKey="id"
            pagination={false}
            scroll={{ x: "max-content" }}
            dataSource={created.lines}
            columns={[
              { title: "Dịch vụ", dataIndex: "serviceNameSnapshot" },
              {
                title: "Sản lượng",
                render: (_, row) => `${formatNumber(row.billedQuantity)} ${row.uomSnapshot}`,
              },
              {
                title: "Đơn giá",
                render: (_, row) =>
                  `${formatNumber(row.unitPriceSnapshot)} ${created.sheet.currency}`,
              },
              {
                title: "Thành tiền",
                render: (_, row) => `${formatNumber(row.amount)} ${created.sheet.currency}`,
              },
              {
                title: "Thuế",
                render: (_, row) => `${formatNumber(row.taxAmount)} ${created.sheet.currency}`,
              },
            ]}
          />
          <Link to={`/billing/${created.sheet.id}`}>Xem chi tiết bảng thanh toán</Link>
        </Card>
      )}
      <Card>
        <Alert
          type="info"
          showIcon
          style={{ marginBottom: 20 }}
          title="Chỉ lập bảng cho kỳ đã khóa và sản lượng đã xác nhận. Đơn giá được áp dụng theo hợp đồng và thời gian tính phí."
        />
        <Form<FormValues>
          form={form}
          layout="vertical"
          onFinish={(values) => {
            if (!period || missingPrice || volumeRows.length === 0 || alreadyCreated) return;
            create.mutate(
              {
                contractId: values.contractId,
                periodId: values.periodId,
                periodFrom: period.periodFrom,
                periodTo: period.periodTo,
                volumeLockSeq: period.lockSeq,
                lines: volumeRows.map((line) => ({
                  serviceCode: line.serviceCode,
                  from: line.segmentFrom,
                  to: line.segmentTo,
                  quantity: line.quantity,
                  priceListId: serviceByCode.get(
                    `${line.serviceCode}:${line.segmentFrom}:${line.segmentTo}`,
                  )!.priceListId,
                })),
              },
              { onSuccess: setCreated },
            );
          }}
        >
          <Form.Item name="contractId" label="Hợp đồng" rules={[{ required: true }]}>
            <Select
              loading={choices.isLoading}
              placeholder="Chọn hợp đồng"
              options={choices.data?.contracts.map((item) => ({
                value: item.id,
                label: `${item.number} · ${item.customerName}`,
              }))}
              onChange={() => {
                form.setFieldValue("periodId", undefined);
                setCreated(null);
                create.resetKey();
              }}
            />
          </Form.Item>
          <Form.Item name="periodId" label="Kỳ sản lượng đã khóa" rules={[{ required: true }]}>
            <Select
              onChange={() => {
                setCreated(null);
                create.resetKey();
              }}
              disabled={!contractId}
              loading={choices.isFetching}
              placeholder="Chọn kỳ"
              options={choices.data?.periods.map((item) => ({
                value: item.id,
                label: `${formatDate(item.periodFrom)} – ${formatDate(item.periodTo)} · khóa lần ${item.lockSeq}`,
              }))}
            />
          </Form.Item>
          {contract && period && (
            <>
              <Descriptions column={{ xs: 1, sm: 2 }} style={{ marginBottom: 12 }}>
                <Descriptions.Item label="Khách hàng">{contract.customerName}</Descriptions.Item>
                <Descriptions.Item label="Tiền tệ">{contract.currency}</Descriptions.Item>
                <Descriptions.Item label="Khoảng kỳ">
                  {formatDate(period.periodFrom)} – {formatDate(period.periodTo)}
                </Descriptions.Item>
                <Descriptions.Item label="Lần khóa">{period.lockSeq}</Descriptions.Item>
              </Descriptions>
              <Typography.Title level={5}>Sản lượng và giá sẽ dùng để lập bảng</Typography.Title>
              <Table
                rowKey={(row) => `${row.serviceCode}-${row.segmentFrom}-${row.segmentTo}`}
                pagination={false}
                scroll={{ x: "max-content" }}
                dataSource={volumeRows}
                columns={[
                  {
                    title: "Dịch vụ",
                    render: (_, row) =>
                      serviceByCode.get(`${row.serviceCode}:${row.segmentFrom}:${row.segmentTo}`)
                        ?.name ?? row.serviceCode,
                  },
                  {
                    title: "Khoảng tính phí",
                    render: (_, row) =>
                      `${formatDate(row.segmentFrom)} – ${formatDate(row.segmentTo)}`,
                  },
                  {
                    title: "SL thực tế",
                    render: (_, row) =>
                      `${formatNumber(row.quantity)} ${serviceByCode.get(`${row.serviceCode}:${row.segmentFrom}:${row.segmentTo}`)?.uom ?? ""}`,
                  },
                  { title: "SL tính phí", render: (_, row) => formatNumber(row.billedQuantity) },
                  {
                    title: "Bảng giá",
                    render: (_, row) =>
                      serviceByCode.get(`${row.serviceCode}:${row.segmentFrom}:${row.segmentTo}`)
                        ?.priceListCode ?? "Thiếu giá",
                  },
                  {
                    title: "Đơn giá",
                    render: (_, row) =>
                      serviceByCode.has(`${row.serviceCode}:${row.segmentFrom}:${row.segmentTo}`)
                        ? `${formatNumber(serviceByCode.get(`${row.serviceCode}:${row.segmentFrom}:${row.segmentTo}`)!.unitPrice)} ${contract.currency}`
                        : "—",
                  },
                ]}
              />
              {alreadyCreated && (
                <Alert
                  type="warning"
                  showIcon
                  style={{ marginTop: 16 }}
                  title="Kỳ này đã có bảng gốc; chọn kỳ khác để lập bảng mới."
                />
              )}
              {missingPrice && (
                <Alert
                  type="error"
                  showIcon
                  style={{ marginTop: 16 }}
                  title="Một dịch vụ chưa có giá hợp lệ trong kỳ."
                />
              )}
              {options.isSuccess && volumeRows.length === 0 && (
                <Alert
                  type="warning"
                  showIcon
                  style={{ marginTop: 16 }}
                  title="Kỳ này chưa có sản lượng để lập bảng."
                />
              )}
            </>
          )}
          <Space style={{ marginTop: 24 }}>
            <Button
              type="primary"
              htmlType="submit"
              loading={create.isPending}
              disabled={
                options.isFetching ||
                options.isError ||
                !!created ||
                !period ||
                missingPrice ||
                volumeRows.length === 0 ||
                alreadyCreated
              }
            >
              Lưu bảng tính
            </Button>
          </Space>
        </Form>
      </Card>
    </>
  );
}
