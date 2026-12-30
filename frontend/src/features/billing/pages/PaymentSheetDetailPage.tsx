import { useState } from "react";
import { useQuery, useQueryClient } from "@tanstack/react-query";
import {
  App,
  Alert,
  Button,
  Card,
  Col,
  Descriptions,
  Flex,
  Form,
  Input,
  InputNumber,
  Modal,
  Row,
  Select,
  Space,
  Spin,
  Table,
  Tooltip,
} from "antd";
import { DownloadOutlined, EyeOutlined, HistoryOutlined, ReloadOutlined } from "@ant-design/icons";
import { Link, useNavigate, useParams } from "react-router-dom";
import { useSession } from "@/features/auth";
import { WorkflowProgressCard } from "@/features/workflow";
import { SigningPanel } from "@/features/esign";
import { DateTimeText } from "@/shared/components/data/DateText";
import { DocumentHeader } from "@/shared/components/document/DocumentHeader";
import { ProblemAlert } from "@/shared/components/feedback/ProblemAlert";
import { formatDate, formatNumber } from "@/shared/lib/format";
import { errorMessage } from "@/shared/lib/problem";
import { useIdempotentMutation } from "@/shared/hooks/useIdempotentMutation";
import { billingApi } from "../api/billing";
import { StatusTag } from "@/shared/components/status/StatusTag";

const actionNames: Record<string, string> = {
  "request-correction": "Ghi nhận sai lệch",
  recalculate: "Tính lại bảng thanh toán",
  reconcile: "Xác nhận đối soát",
  submit: "Trình duyệt",
  issue: "Phát hành",
  adjustments: "Tạo bảng điều chỉnh",
  "adjustment-lines": "Thêm dòng điều chỉnh",
};

const INTEGER_UOMS = new Set(["CONT20", "CONT40", "CONT45", "TEU", "TRIP", "SET"]);
const isIntegerUom = (uom?: string | null) =>
  Boolean(uom && INTEGER_UOMS.has(uom.trim().toUpperCase()));

export function PaymentSheetDetailPage() {
  const { id } = useParams();
  const { me, hasPermission } = useSession();
  const isDirector = me.roles.includes("DIRECTOR");
  const { message } = App.useApp();
  const cache = useQueryClient();
  const navigate = useNavigate();
  const [operation, setOperation] = useState<string>();
  const [pdfLoading, setPdfLoading] = useState(false);

  const [form] = Form.useForm();
  const selectedOriginalLineId = Form.useWatch<string | undefined>("originalLineId", form);
  const detail = useQuery({
    queryKey: ["billing", "detail", id],
    queryFn: () => billingApi.detail(id!),
    enabled: !!id,
    refetchInterval: 5000,
  });
  const parentId = detail.data?.sheet.adjustsSheetId;
  const recalculation = useQuery({
    queryKey: ["billing", "recalculation-preview", id],
    queryFn: () =>
      billingApi.createOptions(detail.data!.sheet.contractId, detail.data!.sheet.periodId),
    enabled: operation === "recalculate" && !!detail.data,
    staleTime: 0,
  });
  const original = useQuery({
    queryKey: ["billing", "detail", parentId],
    queryFn: () => billingApi.detail(parentId!),
    enabled: !!parentId,
  });
  const selectedOriginalLine = original.data?.lines.find(
    (line) => line.id === selectedOriginalLineId,
  );
  const adjustmentRequireInteger = isIntegerUom(selectedOriginalLine?.uomSnapshot);
  const mutation = useIdempotentMutation(
    (input: { operation: string; values: Record<string, unknown>; lineId?: string }, key) =>
      billingApi.action(id!, input.operation, input.values, key, input.lineId),
    {
      onSuccess: (data) => {
        setOperation(undefined);
        message.success("Đã cập nhật bảng thanh toán");
        void cache.invalidateQueries({ queryKey: ["billing"] });
        void cache.invalidateQueries({ queryKey: ["payment-sheet"] });
        void cache.invalidateQueries({ queryKey: ["workflow"] });
        if (data.sheet.id !== id) navigate(`/billing/${data.sheet.id}`);
      },
      onError: () => {
        void detail.refetch();
      },
    },
  );
  if (detail.isLoading) return <Spin />;
  if (detail.isError) return <ProblemAlert error={detail.error} />;
  if (!detail.data) return null;
  const { sheet, lines } = detail.data;
  const editable = ["CALCULATED", "RECONCILED", "REVISION"].includes(sheet.status);
  const immutable = ["APPROVED", "SIGNING", "SIGNED", "ISSUED"].includes(sheet.status);
  const open = (action: string) => {
    mutation.resetKey();

    form.resetFields();
    form.setFieldsValue({
      expectedVersion: sheet.version,

      reason: "",
      effect: "CREDIT",
      quantity: 1,
    });
    setOperation(action);
  };
  const previewPdf = async () => {
    const tab = window.open("about:blank", "_blank");
    if (tab) tab.opener = null;
    setPdfLoading(true);
    try {
      const blob = await billingApi.signedOrOriginalPdf(sheet);
      const url = URL.createObjectURL(blob);
      if (tab) tab.location.href = url;
      else window.open(url, "_blank");
      setTimeout(() => URL.revokeObjectURL(url), 60_000);
    } catch (error) {
      tab?.close();
      message.error(errorMessage(error));
    } finally {
      setPdfLoading(false);
    }
  };
  const download = async () => {
    setPdfLoading(true);
    try {
      const blob = await billingApi.signedOrOriginalPdf(sheet);
      const url = URL.createObjectURL(blob);
      const link = document.createElement("a");
      link.href = url;
      link.download = `${sheet.number}${sheet.signedFileId ? "_da_ky" : ""}.pdf`;
      link.click();
      setTimeout(() => URL.revokeObjectURL(url), 1000);
    } catch (error) {
      message.error(errorMessage(error));
    } finally {
      setPdfLoading(false);
    }
  };
  const hasSideColumn = Boolean(sheet.workflowInstanceId);

  return (
    <>
      <DocumentHeader
        backTo={{ path: "/billing", label: "Thanh toán" }}
        title={sheet.number}
        tags={<StatusTag kind="PAYMENT_SHEET" status={sheet.status} />}
        subtitle={[
          sheet.kind === "ADJUSTMENT"
            ? `Bảng điều chỉnh ${sheet.adjustmentEffect === "CREDIT" ? "giảm" : "tăng"}`
            : "Bảng thanh toán",
          detail.data.customerName,
          `${formatDate(sheet.periodFrom)} – ${formatDate(sheet.periodTo)}`,
        ]
          .filter(Boolean)
          .join(" · ")}
        actions={
          <Space>
            {(hasPermission("Audit.Read") || hasPermission("Audit.ReadAll")) && (
              <Link to={`/audit/PAYMENT_SHEET/${sheet.id}`}>
                <Button icon={<HistoryOutlined />}>Lịch sử thay đổi</Button>
              </Link>
            )}
            <Button icon={<ReloadOutlined />} onClick={() => void detail.refetch()}>
              Tải lại
            </Button>
          </Space>
        }
      />
      <Row gutter={[16, 16]} align="top">
        <Col xs={24} xl={hasSideColumn ? 16 : 24}>
          <Flex vertical gap={16}>
            <Card size="small" title="Thông tin bảng thanh toán">
              <Descriptions
                size="small"
                column={{ xs: 1, sm: 2 }}
                items={[
            {
              key: "contract",
              label: "Hợp đồng",
              children: hasPermission("Contract.Read") ? (
                <Link to={`/contracts/${sheet.contractId}`}>
                  {detail.data.contractNumber ?? sheet.contractId}
                </Link>
              ) : (
                (detail.data.contractNumber ?? sheet.contractId)
              ),
            },
            {
              key: "customer",
              label: "Khách hàng",
              children: detail.data.customerName ? (
                hasPermission("Customer.Read") ? (
                  <Link to={`/customers/${sheet.customerId}`}>{detail.data.customerName}</Link>
                ) : (
                  detail.data.customerName
                )
              ) : (
                "—"
              ),
            },
            {
              key: "period",
              label: "Kỳ",
              children: `${formatDate(sheet.periodFrom)} – ${formatDate(sheet.periodTo)}`,
            },
            {
              key: "status",
              label: "Trạng thái",
              children: (
                <StatusTag kind="PAYMENT_SHEET" status={sheet.status} />
              ),
            },
            {
              key: "subtotal",
              label: "Thành tiền",
              children: `${formatNumber(sheet.subtotal)} ${sheet.currency}`,
            },
            {
              key: "tax",
              label: "Thuế",
              children: `${formatNumber(sheet.taxTotal)} ${sheet.currency}`,
            },
            {
              key: "total",
              label: "Tổng thanh toán",
              children: `${formatNumber(sheet.grandTotal)} ${sheet.currency}`,
            },
            {
              key: "createdBy",
              label: "Người lập bảng",
              children: detail.data.createdByName ?? "—",
            },
            {
              key: "reconciledBy",
              label: "Xác nhận đối soát",
              children: detail.data.reconciledByName
                ? `${detail.data.reconciledByName} (Đã xác nhận đối soát)`
                : "Chưa xác nhận đối soát",
            },
            ...(parentId
              ? [
                  {
                    key: "parent",
                    label: "Bảng gốc",
                    children: (
                      <Link to={`/billing/${parentId}`}>
                        {original.data?.sheet.number ?? "Xem bảng gốc"}
                      </Link>
                    ),
                  },
                ]
              : []),
          ]}
        />
        {detail.data.pendingCorrection && (
          <Alert
            showIcon
            type="warning"
            title="Đang có yêu cầu ghi nhận sai lệch – cần sửa dữ liệu nguồn và tính lại bảng thanh toán trước khi đối soát."
            description={
              <>
                <div>
                  <strong>Lý do:</strong> {detail.data.pendingCorrection.reason}
                </div>
                <div>
                  <strong>Người ghi nhận:</strong>{" "}
                  {detail.data.pendingCorrection.requestedBy ?? "—"} ·{" "}
                  <DateTimeText value={detail.data.pendingCorrection.requestedAt} />
                </div>
              </>
            }
            style={{ marginBottom: 16 }}
          />
        )}
        {immutable && (
          <Alert
            showIcon
            type="info"
            title="Bảng đã duyệt được giữ nguyên. Nếu có sai sót, lập bảng điều chỉnh tham chiếu bảng gốc."
            style={{ marginBottom: 16 }}
          />
        )}
        <Table
          rowKey="id"
          pagination={false}
          scroll={{ x: 1000 }}
          dataSource={lines}
          columns={[
            { title: "Dịch vụ", dataIndex: "serviceNameSnapshot" },
            {
              title: "Khoảng tính phí",
              render: (_, row) => `${formatDate(row.segmentFrom)} – ${formatDate(row.segmentTo)}`,
            },
            { title: "SL thực tế", render: (_, row) => formatNumber(row.actualQuantity) },
            {
              title: "SL tính phí",
              render: (_, row) => `${formatNumber(row.billedQuantity)} ${row.uomSnapshot}`,
            },
            { title: "Đơn giá", render: (_, row) => formatNumber(row.unitPriceSnapshot) },
            ...(lines.some((l) => l.manualDelta !== 0)
              ? [
                  {
                    title: "Chỉnh tay",
                    render: (_: unknown, row: (typeof lines)[number]) => (
                      <span title={row.manualReason ?? undefined}>{formatNumber(row.manualDelta)}</span>
                    ),
                  },
                ]
              : []),
            { title: "Thành tiền", render: (_, row) => formatNumber(row.amount) },
            {
              title: "Thuế",
              render: (_, row) =>
                row.taxRateSnapshot !== undefined
                  ? `${formatNumber(row.taxAmount)} (${formatNumber(Math.round(row.taxRateSnapshot * 10000) / 100)}%)`
                  : formatNumber(row.taxAmount),
            },
          ]}
        />
        <Space wrap style={{ marginTop: 16 }}>
          <Button icon={<EyeOutlined />} loading={pdfLoading} onClick={() => void previewPdf()}>
            Xem PDF {sheet.signedFileId ? "đã ký" : immutable ? "bảng tính" : "dự thảo"}
          </Button>
          <Button icon={<DownloadOutlined />} loading={pdfLoading} onClick={() => void download()}>
            Tải PDF {sheet.signedFileId ? "đã ký" : immutable ? "bảng tính" : "dự thảo"}
          </Button>
          {editable && sheet.kind === "ORIGINAL" && hasPermission("PaymentSheet.Create") && (
            <>
              <Button onClick={() => open("request-correction")}>Ghi nhận sai lệch</Button>
              <Button
                type={detail.data.pendingCorrection ? "primary" : "default"}
                onClick={() => open("recalculate")}
              >
                Tính lại bảng thanh toán
              </Button>
            </>
          )}
          {editable && sheet.kind === "ADJUSTMENT" && hasPermission("PaymentSheet.Adjust") && (
            <Button onClick={() => open("adjustment-lines")}>Thêm dòng điều chỉnh</Button>
          )}
          {editable && sheet.status !== "RECONCILED" && hasPermission("PaymentSheet.Reconcile") && (
            <Tooltip
              title={
                detail.data.pendingCorrection
                  ? "Đang có ghi nhận sai lệch – cần tính lại bảng thanh toán trước khi xác nhận đối soát"
                  : undefined
              }
            >
              <Button
                type={detail.data.pendingCorrection ? "default" : "primary"}
                disabled={!lines.length || !!detail.data.pendingCorrection}
                onClick={() => open("reconcile")}
              >
                Xác nhận đối soát
              </Button>
            </Tooltip>
          )}
          {sheet.status === "RECONCILED" && hasPermission("PaymentSheet.Submit") && (
            <Button type="primary" onClick={() => open("submit")}>
              Trình duyệt
            </Button>
          )}
          {sheet.status === "SIGNED" && hasPermission("PaymentSheet.Publish") && (
            <Button type="primary" onClick={() => open("issue")}>
              Phát hành
            </Button>
          )}
          {sheet.kind === "ORIGINAL" &&
            ["APPROVED", "SIGNED", "ISSUED"].includes(sheet.status) &&
            hasPermission("PaymentSheet.Adjust") && (
              <Button onClick={() => open("adjustments")}>Tạo bảng điều chỉnh</Button>
            )}
        </Space>
      </Card>
            {immutable && (
              <Card size="small" title="Ký điện tử">
                <SigningPanel
                  documentType="PAYMENT_SHEET"
                  documentId={sheet.id}
                  canSend={sheet.status === "APPROVED" && isDirector}
                />
              </Card>
            )}
          </Flex>
        </Col>
        {hasSideColumn && (
          <Col xs={24} xl={8}>
            <Flex vertical gap={16} className="pf-doc-side">
              <WorkflowProgressCard
                documentType="PAYMENT_SHEET"
                documentId={sheet.id}
                invalidate={[["billing"], ["payment-sheet"]]}
              />
            </Flex>
          </Col>
        )}
      </Row>
      <Modal
        title={operation ? actionNames[operation] : ""}
        open={!!operation}
        onCancel={() => setOperation(undefined)}
        confirmLoading={mutation.isPending}
        okButtonProps={{
          disabled:
            operation === "recalculate" &&
            (recalculation.isFetching || recalculation.isError || !recalculation.data),
        }}
        okText="Xác nhận"
        cancelText="Hủy"
        onOk={() => form.submit()}
      >
        {mutation.isError && <ProblemAlert error={mutation.error} />}
        <Form
          form={form}
          layout="vertical"
          onFinish={(values) => mutation.mutate({ operation: operation!, values })}
        >
          <Form.Item name="expectedVersion" hidden>
            <InputNumber />
          </Form.Item>
          {operation === "adjustments" && (
            <Form.Item name="effect" label="Hướng điều chỉnh" rules={[{ required: true }]}>
              <Select
                options={[
                  { value: "CREDIT", label: "Giảm công nợ (CREDIT)" },
                  { value: "DEBIT", label: "Tăng công nợ (DEBIT)" },
                ]}
              />
            </Form.Item>
          )}
          {["request-correction", "recalculate", "adjustments"].includes(operation ?? "") && (
            <Form.Item
              name="reason"
              label="Lý do"
              rules={[
                { required: true },
                {
                  validator: (_, value) =>
                    value?.trim().length >= 10
                      ? Promise.resolve()
                      : Promise.reject(new Error("Nhập lý do ít nhất 10 ký tự")),
                },
              ]}
            >
              <Input.TextArea />
            </Form.Item>
          )}
          {operation === "adjustment-lines" && (
            <>
              {original.isError && <ProblemAlert error={original.error} />}
              <Form.Item name="originalLineId" label="Dòng phí gốc" rules={[{ required: true }]}>
                <Select
                  loading={original.isFetching}
                  options={original.data?.lines
                    .filter((line) => !lines.some((item) => item.adjustsLineId === line.id))
                    .map((line) => ({
                      value: line.id,
                      label: `${line.serviceNameSnapshot} · ${formatDate(line.segmentFrom)} · ${formatNumber(line.amount)} ${sheet.currency}`,
                    }))}
                />
              </Form.Item>
              <Form.Item
                name="quantity"
                label={
                  selectedOriginalLine
                    ? `Sản lượng điều chỉnh (${selectedOriginalLine.uomSnapshot})`
                    : "Sản lượng điều chỉnh (số dương)"
                }
                dependencies={["originalLineId"]}
                rules={[
                  {
                    required: true,
                    type: "number",
                    min: adjustmentRequireInteger ? 1 : 0.001,
                    message: adjustmentRequireInteger
                      ? "Nhập số nguyên dương (>= 1)"
                      : "Nhập số lượng > 0",
                  },
                  {
                    validator: (_, value) => {
                      if (
                        adjustmentRequireInteger &&
                        value !== undefined &&
                        value !== null &&
                        !Number.isInteger(Number(value))
                      ) {
                        return Promise.reject(
                          new Error(
                            `Đơn vị tính ${selectedOriginalLine?.uomSnapshot ?? ""} chỉ cho phép nhập số nguyên dương (1, 2, 3...)`,
                          ),
                        );
                      }
                      return Promise.resolve();
                    },
                  },
                ]}
              >
                <InputNumber
                  min={adjustmentRequireInteger ? 1 : 0.001}
                  step={adjustmentRequireInteger ? 1 : 0.5}
                  precision={adjustmentRequireInteger ? undefined : 3}
                  style={{ width: "100%" }}
                  placeholder={
                    adjustmentRequireInteger
                      ? "Nhập số nguyên (1, 2, 3...)"
                      : "Nhập sản lượng điều chỉnh"
                  }
                />
              </Form.Item>
            </>
          )}
          {operation === "request-correction" && (
            <Alert
              type="info"
              showIcon
              title="Ghi rõ sản lượng hoặc đơn giá bị sai và căn cứ đối chiếu. Liên hệ bộ phận phụ trách để chỉnh sửa; thao tác này chỉ lưu nội dung sai lệch, chưa gửi thông báo. Sau khi chỉnh sửa, hãy tính lại bảng thanh toán rồi đối soát."
            />
          )}
          {operation === "recalculate" && (
            <>
              <Alert
                type="warning"
                showIcon
                title="Đây là kết quả tính thử, chưa thay đổi bảng thanh toán. Chỉ lưu khi bạn bấm Xác nhận; sau đó cần đối soát lại bảng."
              />
              {recalculation.isError && <ProblemAlert error={recalculation.error} />}
              <Table
                size="small"
                loading={recalculation.isFetching}
                pagination={false}
                rowKey={(row) => `${row.serviceCode}:${row.segmentFrom}:${row.segmentTo}`}
                dataSource={recalculation.data?.volumes ?? []}
                columns={[
                  {
                    title: "Dịch vụ / từ ngày",
                    render: (_, row) => `${row.serviceCode} · ${formatDate(row.segmentFrom)}`,
                  },
                  {
                    title: "SL mới",
                    render: (_, row) =>
                      row.billedQuantity !== row.quantity
                        ? `${formatNumber(row.quantity)} (tính phí: ${formatNumber(row.billedQuantity)})`
                        : formatNumber(row.quantity),
                  },
                  { title: "Tiền mới trước thuế", render: (_, row) => formatNumber(row.amount) },
                ]}
              />
              <p>
                Tổng hiện tại:{" "}
                <strong>
                  {formatNumber(sheet.grandTotal)} {sheet.currency}
                </strong>
              </p>
              <p>
                Tổng dự kiến:{" "}
                <strong>
                  {recalculation.data
                    ? formatNumber(
                        recalculation.data.volumes.reduce(
                          (sum, row) => sum + row.amount + row.taxAmount,
                          0,
                        ),
                      )
                    : "—"}{" "}
                  {sheet.currency}
                </strong>
              </p>
            </>
          )}
          {operation === "reconcile" && (
            <p>
              Bạn đã đối chiếu sản lượng, đơn giá, thuế và tổng tiền với hồ sơ liên quan? Xác nhận
              để hoàn tất đối soát và chuyển sang bước trình duyệt.
            </p>
          )}
          {operation === "submit" && (
            <p>
              Gửi vào quy trình phê duyệt đã cấu hình. Trong khi duyệt, bảng không được chỉnh sửa
              trực tiếp.
            </p>
          )}
          {operation === "issue" && (
            <p>Phát hành bảng đã ký hoàn tất. Chứng từ và các dòng phí được giữ nguyên.</p>
          )}
        </Form>
      </Modal>
    </>
  );
}
