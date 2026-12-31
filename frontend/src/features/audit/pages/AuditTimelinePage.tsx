import { useMemo, useState } from "react";
import {
  Alert,
  Button,
  Card,
  DatePicker,
  Descriptions,
  Drawer,
  Empty,
  Flex,
  Pagination,
  Segmented,
  Space,
  Table,
  Tag,
  Timeline,
  Typography,
} from "antd";
import { Link, useParams } from "react-router-dom";
import dayjs, { type Dayjs } from "dayjs";

import { useSession } from "@/features/auth";
import { useVolumePeriod, useActiveContracts } from "@/features/volume/hooks/useVolume";
import { DateTimeText, DateText } from "@/shared/components/data/DateText";
import { PageHeader } from "@/shared/components/page/PageHeader";
import { errorMessage } from "@/shared/lib/problem";

import type { AuditEntry, AuditKind } from "../api/audit";
import { useAuditEntry, useAuditTimeline, useVerifyAuditChain } from "../hooks/useAudit";
import {
  auditActionLabel,
  auditEntityTypeLabel,
  auditFieldLabel,
  auditKindColor,
  auditKindLabel,
  auditStatusLabel,
  formatAuditDiffValue,
} from "../lib/auditLabels";

const statusLabels: Record<string, { label: string; color: string }> = {
  OPEN: { label: "Đang mở", color: "blue" },
  LOCKED: { label: "Đã khóa", color: "success" },
  REOPENED: { label: "Đã mở lại", color: "warning" },
};

export function AuditTimelinePage() {
  const { documentType, documentId } = useParams();
  const session = useSession();
  const canVerify = session.hasPermission("System.Admin");

  // Lấy dữ liệu kỳ sản lượng nếu xem audit kỳ
  const isVolumePeriod = documentType === "VOLUME_PERIOD" && !!documentId;
  const periodQuery = useVolumePeriod(isVolumePeriod ? documentId : undefined);
  const contractsQuery = useActiveContracts(isVolumePeriod && session.hasPermission("Volume.Read"));
  const backLink = (() => {
    if (!documentId) return undefined;
    if (documentType === "CONTRACT" && session.hasPermission("Contract.Read")) {
      return { to: `/contracts/${documentId}`, label: "Về chi tiết hợp đồng" };
    }
    if (documentType === "ADDENDUM" && session.hasPermission("Contract.Read")) {
      return { to: `/addenda/${documentId}`, label: "Về chi tiết phụ lục" };
    }
    if (documentType === "CUSTOMER" && session.hasPermission("Customer.Read")) {
      return { to: `/customers/${documentId}`, label: "Về chi tiết khách hàng" };
    }
    if (documentType === "PRICE_LIST" && session.hasPermission("PriceList.Read")) {
      return { to: `/pricing/${documentId}`, label: "Về chi tiết bảng giá" };
    }
    if (documentType === "PAYMENT_SHEET" && session.hasPermission("PaymentSheet.Read")) {
      return { to: `/billing/${documentId}`, label: "Về bảng thanh toán" };
    }
    return undefined;
  })();

  const [page, setPage] = useState(1);
  const timeline = useAuditTimeline(documentType, documentId, page, 50);
  const [filter, setFilter] = useState<AuditKind | "ALL">("ALL");
  const [selectedId, setSelectedId] = useState<number>();
  const [verifyOpen, setVerifyOpen] = useState(false);
  const entries = useMemo(
    () => (timeline.data?.items ?? []).filter((entry) => filter === "ALL" || entry.kind === filter),
    [filter, timeline.data],
  );

  // Tìm hợp đồng liên quan kỳ
  const matchedContract = useMemo(() => {
    if (!periodQuery.data?.contractId || !contractsQuery.data) return undefined;
    return contractsQuery.data.find((c) => c.contractId === periodQuery.data?.contractId);
  }, [periodQuery.data?.contractId, contractsQuery.data]);

  if (timeline.isLoading) return <Card loading />;
  if (timeline.isError) {
    return <Alert type="error" showIcon message="Không tải được nhật ký thao tác" description={errorMessage(timeline.error)} />;
  }

  const documentName = documentType ? auditEntityTypeLabel(documentType) : "Hồ sơ";

  return (
    <>
      <PageHeader
        title={`Nhật ký theo dõi: ${documentName}`}
        subtitle={`Mã hồ sơ: ${documentId ?? "—"}`}
        extra={
          <Space wrap>
            {canVerify && <Button onClick={() => setVerifyOpen(true)}>Kiểm tra toàn vẹn nhật ký</Button>}
            {backLink && (
              <Link to={backLink.to}>
                <Button>{backLink.label}</Button>
              </Link>
            )}
            {isVolumePeriod && (
              <Link to={`/volume?periodId=${encodeURIComponent(documentId!)}`}>
                <Button type="primary">Về kỳ sản lượng</Button>
              </Link>
            )}
          </Space>
        }
      />

      {/* Card tóm tắt ngữ cảnh Hồ sơ & Hợp đồng */}
      {isVolumePeriod && periodQuery.data && (
        <Card size="small" style={{ marginBottom: 16 }}>
          <Descriptions column={{ xs: 1, sm: 2, md: 4 }} size="small" title="Thông tin kỳ & Hợp đồng áp dụng">
            <Descriptions.Item label="Thời gian kỳ">
              <b><DateText value={periodQuery.data.periodFrom} /></b> đến <b><DateText value={periodQuery.data.periodTo} /></b>
            </Descriptions.Item>
            <Descriptions.Item label="Trạng thái kỳ">
              <Tag color={statusLabels[periodQuery.data.status]?.color ?? "default"}>
                {statusLabels[periodQuery.data.status]?.label ?? periodQuery.data.status}
              </Tag>
            </Descriptions.Item>
            <Descriptions.Item label="Số hợp đồng">
              <Typography.Text strong copyable>
                {matchedContract?.contractNumber ?? periodQuery.data.contractId}
              </Typography.Text>
            </Descriptions.Item>
            <Descriptions.Item label="Khách hàng">
              {matchedContract?.customerName ?? "—"}
            </Descriptions.Item>
            {matchedContract && (
              <Descriptions.Item label="Hiệu lực HĐ" span={2}>
                <DateText value={matchedContract.effectiveFrom} /> ~ <DateText value={matchedContract.effectiveTo} />
              </Descriptions.Item>
            )}
            <Descriptions.Item label="Số lần khóa kỳ">
              {periodQuery.data.lockSeq} lần
            </Descriptions.Item>
            {periodQuery.data.lastReopenReason && (
              <Descriptions.Item label="Lý do mở lại gần nhất" span={2}>
                <Typography.Text type="warning">{periodQuery.data.lastReopenReason}</Typography.Text>
              </Descriptions.Item>
            )}
          </Descriptions>
        </Card>
      )}

      <Card>
        <Flex justify="space-between" align="center" wrap gap={12} style={{ marginBottom: 16 }}>
          <Segmented
            value={filter}
            onChange={(value) => setFilter(value as AuditKind | "ALL")}
            options={[
              { label: "Tất cả", value: "ALL" },
              { label: "Nghiệp vụ", value: "BUSINESS" },
              { label: "Kỹ thuật", value: "TECHNICAL" },
              { label: "Bảo mật", value: "SECURITY" },
            ]}
          />
          <Typography.Text type="secondary">{timeline.data?.total ?? entries.length} bản ghi</Typography.Text>
        </Flex>
        {entries.length === 0 ? (
          <Empty description="Chưa có nhật ký hoạt động nào" />
        ) : (
          <Timeline
            items={entries.map((entry) => ({
              color: auditKindColor(entry.kind),
              children: (
                <Card size="small" hoverable onClick={() => setSelectedId(entry.id)}>
                  <Flex justify="space-between" gap={12} wrap>
                    <Space wrap>
                      <Tag color={auditKindColor(entry.kind)}>{auditKindLabel(entry.kind)}</Tag>
                      <Typography.Text strong>{auditActionLabel(entry.action)}</Typography.Text>
                    </Space>
                    <DateTimeText value={entry.occurredAt} />
                  </Flex>
                  <Typography.Text type="secondary" style={{ marginTop: 4, display: "block" }}>
                    Người thực hiện: <b>{entry.actorNameSnapshot}</b> · Đối tượng: <b>{auditEntityTypeLabel(entry.entityType)}</b>
                  </Typography.Text>
                  {(entry.fromStatus || entry.toStatus) && (
                    <Typography.Paragraph style={{ marginBottom: 0, marginTop: 4 }}>
                      Thay đổi trạng thái:{" "}
                      <Tag>{auditStatusLabel(entry.entityType, entry.fromStatus)}</Tag> →{" "}
                      <Tag color="blue">{entry.toStatus ? auditStatusLabel(entry.entityType, entry.toStatus) : "—"}</Tag>
                    </Typography.Paragraph>
                  )}
                  {entry.note && (
                    <Typography.Paragraph ellipsis={{ rows: 2 }} style={{ marginBottom: 0, marginTop: 4 }}>
                      Ghi chú: {entry.note}
                    </Typography.Paragraph>
                  )}
                </Card>
              ),
            }))}
          />
        )}
        {(timeline.data?.total ?? 0) > 50 && (
          <Pagination
            current={page}
            pageSize={50}
            total={timeline.data?.total}
            onChange={setPage}
            style={{ marginTop: 16, textAlign: "right" }}
          />
        )}
      </Card>
      <AuditDetailDrawer id={selectedId} onClose={() => setSelectedId(undefined)} />
      {canVerify && <VerifyDrawer open={verifyOpen} onClose={() => setVerifyOpen(false)} />}
    </>
  );
}

function AuditDetailDrawer({ id, onClose }: { id: number | undefined; onClose: () => void }) {
  const query = useAuditEntry(id);
  const session = useSession();
  const isAdmin = session.hasPermission("System.Admin");

  return (
    <Drawer
      open={id !== undefined}
      onClose={onClose}
      title="Chi tiết nhật ký hoạt động"
      width={680}
      styles={{ wrapper: { maxWidth: "100vw" } }}
    >
      {query.isLoading && <Card loading />}
      {query.isError && <Alert type="error" message={errorMessage(query.error)} />}
      {query.data && <AuditEntryDetails entry={query.data} showTechnicalDetails={isAdmin} />}
    </Drawer>
  );
}

export function AuditEntryDetails({ entry, showTechnicalDetails = false }: { entry: AuditEntry; showTechnicalDetails?: boolean }) {
  return (
    <Space direction="vertical" size="middle" style={{ width: "100%" }}>
      <Descriptions
        column={1}
        size="small"
        bordered
        styles={{ label: { width: 170 }, content: { overflowWrap: "anywhere", wordBreak: "break-word" } }}
      >
        <Descriptions.Item label="Phân loại">
          <Tag color={auditKindColor(entry.kind)}>{auditKindLabel(entry.kind)}</Tag>
        </Descriptions.Item>
        <Descriptions.Item label="Hành động">{auditActionLabel(entry.action)}</Descriptions.Item>
        <Descriptions.Item label="Người thực hiện">{entry.actorNameSnapshot}</Descriptions.Item>
        <Descriptions.Item label="Thời gian thực hiện">
          <DateTimeText value={entry.occurredAt} />
        </Descriptions.Item>
        <Descriptions.Item label="Đối tượng">
          {auditEntityTypeLabel(entry.entityType)} ({entry.entityId})
        </Descriptions.Item>
        {(entry.fromStatus || entry.toStatus) && (
          <Descriptions.Item label="Trạng thái">
            {auditStatusLabel(entry.entityType, entry.fromStatus)} →{" "}
            <b>{entry.toStatus ? auditStatusLabel(entry.entityType, entry.toStatus) : "—"}</b>
          </Descriptions.Item>
        )}
        {entry.note && <Descriptions.Item label="Ghi chú nghiệp vụ">{entry.note}</Descriptions.Item>}
        {showTechnicalDetails && (
          <>
            <Descriptions.Item label="Mã băm hiện tại (Hash)">
              <Typography.Text code copyable style={{ wordBreak: "break-all" }}>
                {entry.hash}
              </Typography.Text>
            </Descriptions.Item>
            <Descriptions.Item label="Mã băm trước đó (Prev Hash)">
              <Typography.Text code copyable style={{ wordBreak: "break-all" }}>
                {entry.prevHash}
              </Typography.Text>
            </Descriptions.Item>
          </>
        )}
      </Descriptions>

      {/* So sánh trực quan Dữ liệu Trước và Sau thay đổi */}
      <ChangeDiffView before={entry.before} after={entry.after} />

      {entry.payload ? (
        <Card size="small" title="Thông tin bổ sung">
          <pre style={{ margin: 0, whiteSpace: "pre-wrap", overflowWrap: "anywhere", fontSize: "12px" }}>
            {JSON.stringify(entry.payload, null, 2)}
          </pre>
        </Card>
      ) : null}
    </Space>
  );
}

function ChangeDiffView({ before, after }: { before: unknown; after: unknown }) {
  if (!before && !after) return null;

  const bObj = (typeof before === "object" && before !== null ? before : {}) as Record<string, unknown>;
  const aObj = (typeof after === "object" && after !== null ? after : {}) as Record<string, unknown>;

  const allKeys = Array.from(new Set([...Object.keys(bObj), ...Object.keys(aObj)]));

  if (allKeys.length === 0) return null;

  const diffData = allKeys.map((key) => {
    const valBefore = bObj[key];
    const valAfter = aObj[key];
    const isDifferent = JSON.stringify(valBefore) !== JSON.stringify(valAfter);
    return {
      key,
      field: auditFieldLabel(key),
      valBefore: formatAuditDiffValue(valBefore),
      valAfter: formatAuditDiffValue(valAfter),
      isDifferent,
    };
  });

  return (
    <Card size="small" title="Chi tiết thay đổi dữ liệu">
      <Table
        size="small"
        pagination={false}
        tableLayout="fixed"
        scroll={{ x: true }}
        dataSource={diffData}
        rowKey="key"
        columns={[
          { title: "Thông tin", dataIndex: "field", width: "26%" },
          {
            title: "Trước khi thay đổi",
            dataIndex: "valBefore",
            width: "37%",
            render: (v) => (
              <Typography.Text type="secondary" style={{ overflowWrap: "anywhere", wordBreak: "break-word" }}>
                {v}
              </Typography.Text>
            ),
          },
          {
            title: "Sau khi thay đổi",
            dataIndex: "valAfter",
            width: "37%",
            render: (v, r) => (
              <Typography.Text
                strong={r.isDifferent}
                style={{
                  color: r.isDifferent ? "#1890ff" : undefined,
                  overflowWrap: "anywhere",
                  wordBreak: "break-word",
                }}
              >
                {v}
              </Typography.Text>
            ),
          },
        ]}
      />
    </Card>
  );
}

export function VerifyDrawer({ open, onClose }: { open: boolean; onClose: () => void }) {
  const verify = useVerifyAuditChain();
  const [dates, setDates] = useState<[Dayjs, Dayjs]>([dayjs().subtract(30, "day"), dayjs()]);
  const submit = () => {
    void verify.mutateAsync({
      from: dates[0].startOf("day").toISOString(),
      to: dates[1].endOf("day").toISOString(),
    });
  };
  return (
    <Drawer
      open={open}
      onClose={onClose}
      title="Kiểm tra toàn vẹn nhật ký (Hash-chain)"
      width={520}
      styles={{ wrapper: { maxWidth: "100vw" } }}
    >
      <Space direction="vertical" size="middle" style={{ width: "100%" }}>
        <Typography.Text type="secondary">
          Kiểm tra dữ liệu nhật ký trong khoảng thời gian đã chọn có bị chỉnh sửa trái phép hay không.
        </Typography.Text>
        <DatePicker.RangePicker
          value={dates}
          onChange={(value) => {
            if (value?.[0] && value[1]) setDates([value[0], value[1]]);
          }}
          disabledDate={(date) => date.isAfter(dayjs(), "day") || date.isBefore(dayjs().subtract(31, "day"), "day")}
          style={{ width: "100%" }}
        />
        <Button type="primary" onClick={submit} loading={verify.isPending}>Kiểm tra ngay</Button>
        {verify.isError && <Alert type="error" showIcon message="Không thể kiểm tra toàn vẹn nhật ký" description={errorMessage(verify.error)} />}
        {verify.data && (
          <Alert
            type={verify.data.valid ? "success" : "error"}
            showIcon
            message={verify.data.valid ? "Nhật ký toàn vẹn, không phát hiện chỉnh sửa trái phép" : "Phát hiện lỗi toàn vẹn dữ liệu"}
            description={
              verify.data.valid
                ? `Đã kiểm tra ${verify.data.checkedCount} bản ghi.`
                : !verify.data.actualHash
                  ? `Bản ghi mới nhất #${verify.data.firstBrokenId ?? "—"} không còn trong nhật ký.`
                  : `Bản ghi lỗi đầu tiên: #${verify.data.firstBrokenId ?? "—"}. Kỳ vọng: ${verify.data.expectedHash ?? "—"}, thực tế: ${verify.data.actualHash ?? "—"}.`
            }
          />
        )}
      </Space>
    </Drawer>
  );
}
