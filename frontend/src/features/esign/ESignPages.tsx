import { useEffect, useRef, useState, useDeferredValue } from "react";
import { useQuery, useQueryClient } from "@tanstack/react-query";
import {
  Alert,
  App,
  Button,
  Card,
  Descriptions,
  Empty,
  Input,
  Modal,
  Select,
  Space,
  Table,
  Tag,
  Timeline,
  Typography,
} from "antd";
import { FileProtectOutlined, ReloadOutlined } from "@ant-design/icons";
import { useSearchParams } from "react-router-dom";
import { useSession } from "@/features/auth";
import { http } from "@/shared/lib/http";
import { errorMessage } from "@/shared/lib/problem";
import { idempotencyHeader, useIdempotentMutation } from "@/shared/hooks/useIdempotentMutation";
import { DateTimeText } from "@/shared/components/data/DateText";
import { PageHeader } from "@/shared/components/page/PageHeader";
import { StatusTag } from "@/shared/components/status/StatusTag";
import { documentTypeLabel, statusLabel } from "@/shared/lib/statusLabels";
import { WorkflowProgressCard } from "@/features/workflow";
import { OtpSigningModal } from "./OtpSigningModal";
import { SIGNING_OTP_HEADER } from "./otp";

type Session = {
  id: string;
  documentType: string;
  documentId: string;
  status: string;
  attempt: number;
  lastError: string | null;
  createdAt: string;
  expiresAt: string;
  fileSha256: string;
  signedFileSha256: string | null;
  signedFileId: string | null;
  signers: { name: string; email: string; order: number }[];
  timeline: {
    id: number;
    source: string;
    fromStatus: string | null;
    toStatus: string;
    applied: boolean;
    at: string;
  }[];
};
const labels: Record<string, string> = {
  PENDING_SEND: "Chờ gửi ký",
  SENDING: "Đang gửi",
  PENDING_MANUAL_RETRY: "Cần xử lý",
  IN_PROGRESS: "Đang ký",
  SIGNED: "Đã ký",
  FAILED: "Ký thất bại",
  CANCELLED: "Đã hủy",
  EXPIRED: "Hết hạn",
};
const color: Record<string, string> = {
  SIGNED: "green",
  FAILED: "red",
  CANCELLED: "default",
  EXPIRED: "orange",
  PENDING_MANUAL_RETRY: "volcano",
  IN_PROGRESS: "blue",
  SENDING: "cyan",
};
const badge = (status: string) => <Tag color={color[status]}>{labels[status] ?? status}</Tag>;

export function SigningPanel({
  documentType = "CONTRACT",
  documentId,
  canSend = false,
}: {
  documentType?: string;
  documentId: string;
  canSend?: boolean;
}) {
  const { hasPermission } = useSession();
  const { message } = App.useApp();
  const cache = useQueryClient();
  const [selected, setSelected] = useState<string>();
  const [cancelId, setCancelId] = useState<string>();
  const [reason, setReason] = useState("");
  const [page, setPage] = useState(1);
  const [otpOpen, setOtpOpen] = useState(false);
  const query = useQuery({
    queryKey: ["signing", documentType, documentId, page],
    queryFn: () =>
      http
        .get<{ items: Session[]; total: number }>("/v1/signing-sessions", {
          params: { documentType, documentId, page: page - 1, size: 10 },
        })
        .then((r) => r.data),
    refetchInterval: 5000,
  });
  const refresh = () => {
    void cache.invalidateQueries({ queryKey: ["signing"] });
    void cache.invalidateQueries({ queryKey: ["contracts"] });
    void cache.invalidateQueries({ queryKey: ["contract"] });
    void cache.invalidateQueries({ queryKey: ["addendum"] });
    void cache.invalidateQueries({ queryKey: ["billing"] });
    void cache.invalidateQueries({ queryKey: ["payment-sheet"] });
    void cache.invalidateQueries({ queryKey: ["esign-documents"] });
  };
  const cancel = useIdempotentMutation(
    (input: { id: string; reason: string }, key) =>
      http.post(
        `/v1/signing-sessions/${input.id}/cancel`,
        { reason: input.reason },
        idempotencyHeader(key),
      ),
    {
      onSuccess: () => {
        message.success("Đã hủy phiên ký");
        setCancelId(undefined);
        refresh();
      },
      onError: (e) => message.error(errorMessage(e)),
    },
  );
  const send = useIdempotentMutation(
    (otpChallengeId: string, key) => {
      const endpoint =
        documentType === "CONTRACT"
          ? `/v1/contracts/${documentId}/send-esign`
          : documentType === "ADDENDUM"
            ? `/v1/addenda/${documentId}/send-esign`
            : `/v1/payment-sheets/${documentId}/send-esign`;
      return http.post(endpoint, null, {
        headers: {
          ...idempotencyHeader(key).headers,
          [SIGNING_OTP_HEADER]: otpChallengeId,
        },
      });
    },
    {
      onSuccess: () => {
        setOtpOpen(false);
        message.success("Đã xác thực OTP và gửi yêu cầu ký");
        refresh();
      },
      onError: (e) => message.error(errorMessage(e)),
    },
  );
  const rows = query.data?.items ?? [];
  const current = rows.find((r) => r.id === selected) ?? rows[0];
  const active = rows.some((r) =>
    ["PENDING_SEND", "SENDING", "IN_PROGRESS", "PENDING_MANUAL_RETRY"].includes(r.status),
  );
  const download = async (id: string, kind: string) => {
    const tab = window.open("about:blank", "_blank");
    if (tab) tab.opener = null;
    try {
      const { data } = await http.get<{ url: string }>(`/v1/signing-sessions/${id}/files/${kind}`);
      if (tab) tab.location.href = data.url;
      else message.info("Cho phép mở cửa sổ mới để tải tệp");
    } catch (e) {
      tab?.close();
      message.error(errorMessage(e));
    }
  };
  return (
    <Space orientation="vertical" size={12} style={{ width: "100%" }}>
      <Alert
        type="info"
        showIcon
        style={{ padding: "8px 12px" }}
        title={
          documentType === "CONTRACT" ||
          documentType === "ADDENDUM" ||
          documentType === "PAYMENT_SHEET"
            ? "Ban Giám đốc xác thực OTP SMS để ký điện tử"
            : "Ký điện tử giả lập"
        }
        description="Bản ký mô phỏng (Simulator): theo dõi phiên ký, xem/tải PDF gốc & bản đã đóng mộc tròn đỏ, không phải chữ ký số pháp lý."
      />
      <Card
        size="small"
        title="Phiên ký của hồ sơ"
        extra={
          <Space size="small">
            <Button size="small" icon={<ReloadOutlined />} onClick={() => void query.refetch()}>
              Làm mới
            </Button>
            {canSend &&
              (documentType === "CONTRACT" ||
                documentType === "PAYMENT_SHEET" ||
                documentType === "ADDENDUM") && (
              <Button
                size="small"
                type="primary"
                icon={<FileProtectOutlined aria-hidden />}
                loading={send.isPending}
                disabled={page !== 1 || active || !query.data || query.isError}
                onClick={() => {
                  if (send.isSuccess) send.resetKey();
                  setOtpOpen(true);
                }}
              >
                Ký điện tử
              </Button>
            )}
          </Space>
        }
      >
        {query.isError ? (
          <Alert
            type="error"
            title="Không tải được phiên ký"
            description={errorMessage(query.error)}
          />
        ) : (
          <Table<Session>
            rowKey="id"
            size="small"
            loading={query.isLoading}
            dataSource={rows}
            scroll={{ x: 620 }}
            pagination={{
              current: page,
              pageSize: 10,
              total: query.data?.total ?? 0,
              onChange: setPage,
              showSizeChanger: false,
              size: "small",
              hideOnSinglePage: true,
            }}
            locale={{ emptyText: <Empty description="Hồ sơ chưa có phiên ký" /> }}
            columns={[
              { title: "Tạo lúc", dataIndex: "createdAt", render: (v) => <DateTimeText value={v} /> },
              { title: "Trạng thái", dataIndex: "status", render: badge },
              { title: "Lần gửi", dataIndex: "attempt", width: 100 },
              {
                title: "Thao tác",
                width: 180,
                render: (_, row) => (
                  <Space size="small">
                    <Button size="small" onClick={() => setSelected(row.id)}>
                      Chi tiết
                    </Button>
                    {hasPermission("ESign.Cancel") &&
                      ["PENDING_SEND", "IN_PROGRESS", "PENDING_MANUAL_RETRY"].includes(
                        row.status,
                      ) && (
                        <Button
                          danger
                          size="small"
                          onClick={() => {
                            cancel.resetKey();
                            setReason("");
                            setCancelId(row.id);
                          }}
                        >
                          Hủy ký
                        </Button>
                      )}
                  </Space>
                ),
              },
            ]}
          />
        )}
      </Card>
      {current && (
        <Card size="small" title="Chi tiết phiên ký" extra={badge(current.status)}>
          <Descriptions
            size="small"
            column={{ xs: 1, lg: 2 }}
            items={[
              {
                key: "id",
                label: "Mã phiên",
                children: <Typography.Text copyable>{current.id}</Typography.Text>,
              },
              {
                key: "expires",
                label: "Hạn ký",
                children: <DateTimeText value={current.expiresAt} />,
              },
              {
                key: "signers",
                label: "Người ký",
                span: 2,
                children: (
                  <Space orientation="vertical" size={2}>
                    {current.signers.map((s) => (
                      <div key={s.order}>
                        {s.name} · {s.email}
                      </div>
                    ))}
                  </Space>
                ),
              },
              {
                key: "hash",
                label: "SHA-256 gốc",
                span: 2,
                children: (
                  <Typography.Text style={{ overflowWrap: "anywhere" }} copyable>
                    {current.fileSha256}
                  </Typography.Text>
                ),
              },
              ...(current.signedFileSha256
                ? [
                    {
                      key: "signedHash",
                      label: "SHA-256 bản ký",
                      span: 2,
                      children: (
                        <Typography.Text style={{ overflowWrap: "anywhere" }} copyable>
                          {current.signedFileSha256}
                        </Typography.Text>
                      ),
                    },
                  ]
                : []),
            ]}
          />
          {current.lastError && (
            <Alert
              type="warning"
              showIcon
              title="Thông tin xử lý"
              description={current.lastError}
              style={{ margin: "12px 0" }}
            />
          )}
          <Space wrap style={{ margin: "12px 0 16px" }}>
            <Button onClick={() => void download(current.id, "original")}>PDF gốc</Button>
            {current.signedFileId && (
              <Button onClick={() => void download(current.id, "signed")}>PDF đã ký</Button>
            )}
          </Space>
          <Timeline
            items={current.timeline.map((e) => ({
              key: e.id,
              color: e.applied ? "blue" : "gray",
              content: (
                <>
                  <b>{labels[e.toStatus] ?? e.toStatus}</b>{" "}
                  {!e.applied && <Tag>Bỏ qua cập nhật cũ</Tag>}
                  <div>
                    <DateTimeText value={e.at} showSeconds />
                  </div>
                </>
              ),
            }))}
          />
        </Card>
      )}
      <Modal
        open={!!cancelId}
        title="Hủy phiên ký"
        okText="Xác nhận hủy ký"
        cancelText="Đóng"
        okButtonProps={{ danger: true, disabled: !reason.trim() }}
        confirmLoading={cancel.isPending}
        onCancel={() => setCancelId(undefined)}
        onOk={() => cancel.mutate({ id: cancelId!, reason: reason.trim() })}
      >
        <p>Hồ sơ được giữ ở trạng thái đã duyệt và có thể gửi ký lại.</p>
        <Input.TextArea
          aria-label="Lý do hủy ký"
          value={reason}
          onChange={(e) => setReason(e.target.value)}
          maxLength={2000}
          showCount
          rows={4}
        />
      </Modal>
      <OtpSigningModal
        open={otpOpen}
        documentType={documentType}
        documentId={documentId}
        title="Xác thực OTP trước khi gửi ký điện tử"
        confirmLabel="Xác nhận OTP & Gửi ký"
        onCancel={() => setOtpOpen(false)}
        onVerified={async (challengeId) => {
          await send.mutateAsync(challengeId);
        }}
      />
    </Space>
  );
}

export function ESignPage() {
  const [params, setParams] = useSearchParams();
  const id = params.get("documentId");
  const { me, hasPermission } = useSession();
  const isDirector = me.roles.includes("DIRECTOR");
  const requestedType = params.get("documentType");
  const documentType: "CONTRACT" | "ADDENDUM" | "PAYMENT_SHEET" =
    requestedType === "PAYMENT_SHEET" ||
    (!hasPermission("Contract.Read") && hasPermission("PaymentSheet.Read"))
      ? "PAYMENT_SHEET"
      : requestedType === "ADDENDUM"
        ? "ADDENDUM"
        : "CONTRACT";
  const isPayment = documentType === "PAYMENT_SHEET";
  const isAddendum = documentType === "ADDENDUM";
  const canRead = hasPermission(isPayment ? "PaymentSheet.Read" : "Contract.Read");
  const canReadCustomers = hasPermission("Customer.Read");
  const customerId = params.get("customerId") ?? undefined;
  const [search, setSearch] = useState("");
  const autoSelectRef = useRef(false);
  const queryText = useDeferredValue(search);
  const defaultType: "CONTRACT" | "PAYMENT_SHEET" =
    !hasPermission("Contract.Read") && hasPermission("PaymentSheet.Read")
      ? "PAYMENT_SHEET"
      : "CONTRACT";
  const updateParams = (
    next: { documentType?: string; customerId?: string; documentId?: string },
    replace = false,
  ) => {
    const out: Record<string, string> = {};
    if (next.documentType) out.documentType = next.documentType;
    if (next.customerId) out.customerId = next.customerId;
    if (next.documentId) out.documentId = next.documentId;
    setParams(out, { replace });
  };
  const customersQuery = useQuery({
    queryKey: ["esign-customers"],
    queryFn: () =>
      http
        .get<{ items: { id: string; code: string; name: string }[] }>("/v1/customers", {
          params: { size: 100 },
        })
        .then((r) => r.data.items),
    enabled: canReadCustomers,
    staleTime: 60_000,
  });
  const customerNameById = new Map((customersQuery.data ?? []).map((c) => [c.id, c.name]));
  const documents = useQuery({
    queryKey: ["esign-documents", documentType, queryText, customerId ?? "", customersQuery.data?.length ?? 0],
    queryFn: async () => {
      if (isPayment) {
        const { data } = await http.get<{ items: (PaymentSheet & { customerId?: string })[] }>(
          "/v1/payment-sheets",
          {
            params: { size: 100, q: queryText || undefined },
          },
        );
        return data.items
          .filter((s) => !customerId || s.customerId === customerId)
          .sort((a, b) => {
            const rank = (st: string) =>
              st === "ISSUED" || st === "SIGNED" ? 0 : st === "SIGNING" || st === "APPROVED" ? 1 : 2;
            return rank(a.status) - rank(b.status);
          })
          .map((s) => {
            const cust = s.customerId ? customerNameById.get(s.customerId) : undefined;
            return {
              value: s.id,
              label: `${s.number}${cust ? ` · ${cust}` : ""} · ${statusLabel("PAYMENT_SHEET", s.status)}`,
            };
          });
      }
      if (isAddendum) {
        const [{ data }, contractsRes] = await Promise.all([
          http.get<{
            items: { id: string; contractId: string; number: string; status: string }[];
          }>("/v1/addenda", { params: { size: 100, q: queryText || undefined } }),
          customerId || canReadCustomers
            ? http.get<{
                items: {
                  contract: { id: string; customerId: string };
                  customerName?: string | null;
                }[];
              }>("/v1/contracts", { params: { size: 100 } })
            : Promise.resolve({ data: { items: [] } }),
        ]);
        const contractMap = new Map(
          contractsRes.data.items.map((r) => [
            r.contract.id,
            {
              customerId: r.contract.customerId,
              customerName: r.customerName ?? customerNameById.get(r.contract.customerId),
            },
          ]),
        );
        return data.items
          .filter((a) => !customerId || contractMap.get(a.contractId)?.customerId === customerId)
          .map((a) => {
            const cust = contractMap.get(a.contractId)?.customerName;
            return {
              value: a.id,
              label: `${a.number}${cust ? ` · ${cust}` : ""} · ${statusLabel("ADDENDUM", a.status)}`,
            };
          });
      }
      const { data } = await http.get<{
        items: {
          contract: { id: string; number: string; title: string; customerId?: string };
          customerName?: string | null;
        }[];
      }>("/v1/contracts", {
        params: { size: 100, q: queryText || undefined, customerId: customerId || undefined },
      });
      return data.items.map((r) => {
        const cust =
          r.customerName ??
          (r.contract.customerId ? customerNameById.get(r.contract.customerId) : undefined);
        return {
          value: r.contract.id,
          label: `${r.contract.number}${cust ? ` · ${cust}` : ""} · ${r.contract.title}`,
        };
      });
    },
    enabled: canRead,
  });
  useEffect(() => {
    if (!autoSelectRef.current || !customerId || id || documents.isFetching || !documents.data?.length) return;
    autoSelectRef.current = false;
    const out: Record<string, string> = {
      documentType,
      customerId,
      documentId: documents.data[0].value,
    };
    setParams(out, { replace: true });
  }, [customerId, id, documentType, documents.isFetching, documents.data, setParams]);
  const hasActiveFilter = Boolean(
    customerId || id || search || documentType !== defaultType,
  );
  const resetFilters = () => {
    autoSelectRef.current = false;
    setSearch("");
    setParams({});
  };
  const detail = useQuery({
    queryKey: [isAddendum ? "addendum" : "contract", id],
    queryFn: () =>
      http
        .get<{ status: string; requiresESign: boolean; signingState: string }>(
          isAddendum ? `/v1/addenda/${id}` : `/v1/contracts/${id}`,
        )
        .then((r) => r.data),
    enabled: !!id && !isPayment && canRead,
    refetchInterval: 5000,
  });
  return (
    <>
      <PageHeader
        title="Ký điện tử"
        subtitle="Theo dõi từ hồ sơ đã duyệt đến bản PDF đã ký. Bảng thanh toán được phát hành ở bước riêng."
      />
      <Space orientation="vertical" size={16} style={{ width: "100%" }}>
        <Card size="small">
        <Space orientation="vertical" style={{ width: "100%" }} size={12}>
          <Space wrap size={12}>
            <Select
              aria-label="Loại hồ sơ ký"
              style={{ width: 220 }}
              value={documentType}
              options={[
                ...(hasPermission("Contract.Read")
                  ? [
                      { value: "CONTRACT", label: "Hợp đồng" },
                      { value: "ADDENDUM", label: "Phụ lục hợp đồng" },
                    ]
                  : []),
                ...(hasPermission("PaymentSheet.Read")
                  ? [{ value: "PAYMENT_SHEET", label: "Bảng thanh toán" }]
                  : []),
              ]}
              onChange={(value) => {
                setSearch("");
                autoSelectRef.current = Boolean(customerId);
                updateParams({ documentType: value, customerId });
              }}
            />
            {canReadCustomers && (
              <Select
                allowClear
                showSearch
                optionFilterProp="label"
                aria-label="Lọc theo khách hàng"
                placeholder="Tất cả khách hàng"
                style={{ width: 440, maxWidth: "100%" }}
                popupMatchSelectWidth={false}
                loading={customersQuery.isLoading}
                value={customerId}
                options={(customersQuery.data ?? []).map((c) => ({
                  value: c.id,
                  label: `${c.code} · ${c.name}`,
                }))}
                onChange={(value) => {
                  setSearch("");
                  autoSelectRef.current = Boolean(value);
                  updateParams({ documentType, customerId: value });
                }}
              />
            )}
            <Button disabled={!hasActiveFilter} onClick={resetFilters}>
              Xóa lọc
            </Button>
          </Space>
          <Select
            allowClear
            showSearch
            filterOption={false}
            onSearch={setSearch}
            aria-label="Hồ sơ cần theo dõi"
            placeholder={
              isPayment
                ? "Tìm bảng thanh toán theo số"
                : isAddendum
                  ? "Tìm phụ lục hợp đồng theo số"
                  : "Chọn hợp đồng cần theo dõi"
            }
            style={{ width: "100%", maxWidth: 650 }}
            loading={documents.isLoading}
            value={id ?? undefined}
            options={documents.data}
            onChange={(value) => {
              autoSelectRef.current = false;
              updateParams({ documentType, customerId, documentId: value });
            }}
          />
          {documents.isError && <Alert type="error" title={errorMessage(documents.error)} />}
        </Space>
      </Card>
      {!canRead ? (
        <Alert type="warning" title="Bạn không có quyền xem loại hồ sơ này" />
      ) : id && isPayment ? (
        <PaymentSheetSigning key={id} id={id} />
      ) : id ? (
        <>
          {detail.isError && <Alert type="error" title={errorMessage(detail.error)} />}
          <SigningPanel
            key={id}
            documentType={isAddendum ? "ADDENDUM" : "CONTRACT"}
            documentId={id}
            canSend={
              isDirector &&
              !!detail.data?.requiresESign &&
              detail.data?.status === "APPROVED" &&
              detail.data?.signingState !== "SIGNED"
            }
          />
        </>
      ) : (
        <Card size="small">
          <Empty description="Chọn hồ sơ để xem nội dung và các phiên ký" />
        </Card>
      )}
      </Space>
    </>
  );
}

type PaymentSheet = {
  id: string;
  number: string;
  status: string;
  periodFrom: string;
  periodTo: string;
  currency: string;
  subtotal: number;
  taxTotal: number;
  grandTotal: number;
  version: number;
  requiresESign: boolean;
  revision: number;
  workflowInstanceId: string | null;
};
type PaymentLine = {
  id: string;
  lineNo: number;
  serviceNameSnapshot: string;
  serviceCode: string;
  uomSnapshot: string;
  billedQuantity: number;
  unitPriceSnapshot: number;
  manualDelta: number;
  manualReason: string | null;
  amount: number;
  taxAmount: number;
};

export function PaymentSheetSigning({ id }: { id: string }) {
  const { me, hasPermission } = useSession();
  const isDirector = me.roles.includes("DIRECTOR");
  const { message } = App.useApp();
  const cache = useQueryClient();
  const [confirm, setConfirm] = useState<"reconcile" | "submit" | "publish">();
  const detail = useQuery({
    queryKey: ["payment-sheet", id],
    queryFn: () =>
      http
        .get<{ sheet: PaymentSheet; lines: PaymentLine[] }>(`/v1/payment-sheets/${id}`)
        .then((r) => r.data),
    refetchInterval: 5000,
  });
  const action = useIdempotentMutation(
    (input: { action: string; version: number }, key) =>
      http.post(`/v1/payment-sheets/${id}/${input.action === "publish" ? "issue" : input.action}`, { expectedVersion: input.version }, {
        headers: { ...idempotencyHeader(key).headers, "If-Match": `"${input.version}"` },
      }),
    {
      onSuccess: () => {
        message.success("Đã cập nhật bảng thanh toán");
        setConfirm(undefined);
        void cache.invalidateQueries({ queryKey: ["payment-sheet", id] });
        void cache.invalidateQueries({ queryKey: ["workflow"] });
        void cache.invalidateQueries({ queryKey: ["esign-documents"] });
      },
      onError: (e) => {
        message.error(errorMessage(e));
        void detail.refetch();
      },
    },
  );
  if (detail.isError)
    return (
      <Alert
        type="error"
        title="Không tải được bảng thanh toán"
        description={errorMessage(detail.error)}
      />
    );
  const sheet = detail.data?.sheet;
  if (!sheet) return <Card loading />;
  const money = (n: number) =>
    new Intl.NumberFormat("vi-VN", { style: "currency", currency: sheet.currency }).format(n);
  const names = { reconcile: "Xác nhận đối soát", submit: "Trình duyệt", publish: "Phát hành" };
  const open = (value: typeof confirm) => {
    action.resetKey();
    setConfirm(value);
  };
  return (
    <Space orientation="vertical" size={20} style={{ width: "100%" }}>
      <Card
        title={sheet.number}
        extra={<StatusTag kind="PAYMENT_SHEET" status={sheet.status} />}
      >
        <Descriptions
          column={{ xs: 1, sm: 2, lg: 3 }}
          items={[
            {
              key: "period",
              label: "Kỳ thanh toán",
              children: `${sheet.periodFrom} → ${sheet.periodTo}`,
            },
            { key: "revision", label: "Phiên bản hồ sơ", children: sheet.revision },
            {
              key: "required",
              label: "Yêu cầu ký",
              children: sheet.requiresESign ? "Bắt buộc ký trước phát hành" : "Không yêu cầu ký",
            },
            { key: "subtotal", label: "Trước thuế", children: money(sheet.subtotal) },
            { key: "tax", label: "Thuế", children: money(sheet.taxTotal) },
            {
              key: "total",
              label: "Tổng thanh toán",
              children: (
                <Typography.Text strong style={{ fontSize: 20, color: "var(--pf-brand)" }}>
                  {money(sheet.grandTotal)}
                </Typography.Text>
              ),
            },
          ]}
        />
        <Table<PaymentLine>
          size="small"
          rowKey="id"
          dataSource={detail.data?.lines}
          pagination={false}
          scroll={{ x: 800 }}
          columns={[
            {
              title: "Dịch vụ",
              dataIndex: "serviceNameSnapshot",
              render: (value, row) => (
                <>
                  <strong>{value}</strong>
                  <div>
                    {row.serviceCode} · {row.uomSnapshot}
                  </div>
                </>
              ),
            },
            { title: "Sản lượng", dataIndex: "billedQuantity", align: "right" },
            { title: "Đơn giá", dataIndex: "unitPriceSnapshot", align: "right", render: money },
            {
              title: "Điều chỉnh",
              dataIndex: "manualDelta",
              align: "right",
              render: (value, row) => (
                <span title={row.manualReason ?? undefined}>{money(value)}</span>
              ),
            },
            { title: "Thành tiền", dataIndex: "amount", align: "right", render: money },
            { title: "Thuế", dataIndex: "taxAmount", align: "right", render: money },
          ]}
        />
        <Space wrap style={{ marginTop: 16 }}>
          {["CALCULATED", "REVISION"].includes(sheet.status) &&
            hasPermission("PaymentSheet.Reconcile") && (
              <Button onClick={() => open("reconcile")}>Xác nhận đối soát</Button>
            )}
          {sheet.status === "RECONCILED" && hasPermission("PaymentSheet.Submit") && (
            <Button type="primary" onClick={() => open("submit")}>
              Trình duyệt
            </Button>
          )}
          {(sheet.status === "SIGNED" || (!sheet.requiresESign && sheet.status === "APPROVED")) &&
            hasPermission("PaymentSheet.Publish") && (
              <Button type="primary" onClick={() => open("publish")}>
                Phát hành
              </Button>
            )}
        </Space>
      </Card>
      {sheet.workflowInstanceId && (
        <WorkflowProgressCard
          documentType="PAYMENT_SHEET"
          documentId={id}
          showReviewLink={false}
          invalidate={[["payment-sheet", id], ["esign-documents"]]}
        />
      )}
      <SigningPanel
        documentType="PAYMENT_SHEET"
        documentId={id}
        canSend={isDirector && sheet.status === "APPROVED" && sheet.requiresESign}
      />
      <Modal
        open={!!confirm}
        title={confirm ? names[confirm] : ""}
        okText="Xác nhận"
        cancelText="Đóng"
        confirmLoading={action.isPending}
        onCancel={() => setConfirm(undefined)}
        onOk={() => confirm && action.mutate({ action: confirm, version: sheet.version })}
      >
        {confirm === "reconcile"
          ? "Xác nhận đã đối soát sản lượng, đơn giá, điều chỉnh và thuế. Các dòng phí sẽ được khóa sau bước này."
          : confirm === "submit"
            ? "Hồ sơ được chụp thành bản cố định và chuyển đến Kế toán trưởng, sau đó Ban Giám đốc duyệt."
            : "Phát hành bảng thanh toán này? Nội dung đã duyệt và bản ký sẽ được giữ nguyên."}
      </Modal>
    </Space>
  );
}

export function ESignAdminPage() {
  const { message } = App.useApp();
  const [page, setPage] = useState(1);
  const query = useQuery({
    queryKey: ["esign-admin", page],
    queryFn: () =>
      http
        .get<{ items: Session[]; hasMore: boolean }>("/v1/admin/signing-sessions", {
          params: { page: page - 1, size: 20 },
        })
        .then((r) => r.data),
    refetchInterval: 5000,
  });
  const retry = useIdempotentMutation(
    (id: string, key) =>
      http.post(`/v1/signing-sessions/${id}/retry`, null, idempotencyHeader(key)),
    {
      onSuccess: () => {
        message.success("Đã đưa phiên ký về hàng đợi gửi");
        void query.refetch();
      },
      onError: (e) => message.error(errorMessage(e)),
    },
  );
  return (
    <>
      <PageHeader
        title="Phiên ký cần xử lý"
        subtitle="Các phiên đã hết số lần gửi tự động. Kiểm tra dịch vụ ký trước khi thử lại; hồ sơ đã duyệt vẫn được giữ nguyên."
        extra={
          <Button icon={<ReloadOutlined />} onClick={() => void query.refetch()}>
            Làm mới
          </Button>
        }
      />
      <Card size="small">
        {query.isError ? (
          <Alert type="error" title={errorMessage(query.error)} />
        ) : (
          <Table<Session>
            rowKey="id"
            size="middle"
            loading={query.isLoading}
            dataSource={query.data?.items}
            scroll={{ x: 700 }}
            pagination={false}
            columns={[
              { title: "Mã phiên", dataIndex: "id" },
              {
                title: "Loại hồ sơ",
                dataIndex: "documentType",
                render: (value: string) => documentTypeLabel(value),
              },
              { title: "Lỗi gần nhất", dataIndex: "lastError" },
              { title: "Lần gửi", dataIndex: "attempt" },
              {
                title: "Thao tác",
                render: (_, row) => (
                  <Button
                    loading={retry.isPending}
                    disabled={retry.isPending}
                    onClick={() => {
                      retry.resetKey();
                      retry.mutate(row.id);
                    }}
                  >
                    Thử gửi lại
                  </Button>
                ),
              },
            ]}
          />
        )}
        <Space style={{ marginTop: 16 }}>
          <Button disabled={page === 1} onClick={() => setPage(page - 1)}>
            Trang trước
          </Button>
          <span>Trang {page}</span>
          <Button disabled={!query.data?.hasMore} onClick={() => setPage(page + 1)}>
            Trang sau
          </Button>
        </Space>
      </Card>
    </>
  );
}
