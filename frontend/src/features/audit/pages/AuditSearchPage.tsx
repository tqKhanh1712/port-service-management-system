import { useState } from "react";
import { Alert, Button, Card, DatePicker, Drawer, Form, Input, Select, Space, Table, Tag } from "antd";
import dayjs from "dayjs";

import { DateTimeText } from "@/shared/components/data/DateText";
import { PageHeader } from "@/shared/components/page/PageHeader";
import { errorMessage } from "@/shared/lib/problem";
import { useSession } from "@/features/auth";

import { exportAudit, type AuditEntry, type AuditSearchParams } from "../api/audit";
import { useAuditSearch } from "../hooks/useAudit";
import { AuditEntryDetails, VerifyDrawer } from "./AuditTimelinePage";
import {
  auditActionLabel,
  auditActionOptionsForUser,
  auditEntityTypeLabel,
  auditEntityTypeOptionsForUser,
  auditKindColor,
  auditKindLabel,
} from "../lib/auditLabels";

interface SearchForm {
  entityType?: string;
  entityId?: string;
  actorId?: string;
  action?: string;
  correlationId?: string;
  dates?: [dayjs.Dayjs, dayjs.Dayjs];
}

export function AuditSearchPage() {
  const session = useSession();
  const canVerify = session.hasPermission("System.Admin");
  const entityTypeOptions = auditEntityTypeOptionsForUser(
    session.me.roles,
    session.me.permissions,
  );
  const [verifyOpen, setVerifyOpen] = useState(false);
  const [form] = Form.useForm<SearchForm>();
  const selectedEntityType = Form.useWatch("entityType", form);
  const actionOptions = auditActionOptionsForUser(
    session.me.roles,
    session.me.permissions,
    selectedEntityType,
  );
  const [params, setParams] = useState<AuditSearchParams>({});
  const [selected, setSelected] = useState<AuditEntry>();
  const [exportError, setExportError] = useState<string>();
  const [isExporting, setIsExporting] = useState(false);
  const query = useAuditSearch(params, Object.keys(params).some((key) => key !== "page" && key !== "size"));

  const download = async () => {
    setIsExporting(true);
    setExportError(undefined);
    try {
      const blob = await exportAudit(params);
      const url = URL.createObjectURL(blob);
      const link = document.createElement("a");
      link.href = url;
      link.download = `audit-export-${dayjs().format("YYYYMMDD-HHmmss")}.csv`;
      link.click();
      URL.revokeObjectURL(url);
    } catch (err) {
      setExportError(errorMessage(err) || "Không thể xuất tệp audit. Hãy kiểm tra lại khoảng thời gian và quyền truy cập.");
    } finally {
      setIsExporting(false);
    }
  };

  return (
    <>
      <PageHeader
        title="Tra cứu nhật ký"
        subtitle="Lọc theo đối tượng, người thực hiện, hành động, mã truy vết và thời gian."
        extra={
          canVerify && (
            <Button onClick={() => setVerifyOpen(true)}>
              Kiểm tra toàn vẹn nhật ký
            </Button>
          )
        }
      />
      <Card style={{ marginBottom: 16 }}>
        <Form
          form={form}
          layout="inline"
          style={{ rowGap: 12 }}
          onFinish={(values) => {
            const { dates, ...filters } = values;
            const next: AuditSearchParams = { ...filters, page: 1, size: 50 };
            if (dates?.[0] && dates[1]) {
              next.from = dates[0].startOf("day").toISOString();
              next.to = dates[1].endOf("day").toISOString();
            }
            setParams(next);
          }}
        >
          <Form.Item name="entityType" label="Loại hồ sơ">
            <Select
              allowClear
              showSearch
              optionFilterProp="label"
              options={entityTypeOptions}
              placeholder="Chọn loại hồ sơ"
              style={{ width: 280 }}
              popupMatchSelectWidth={false}
              onChange={() => form.setFieldValue("action", undefined)}
            />
          </Form.Item>
          <Form.Item name="entityId" label="Mã hồ sơ (ID)"><Input placeholder="UUID" /></Form.Item>
          <Form.Item name="actorId" label="Mã người dùng"><Input placeholder="UUID" /></Form.Item>
          <Form.Item name="action" label="Hành động">
            <Select
              allowClear
              showSearch
              optionFilterProp="label"
              options={actionOptions}
              placeholder="Chọn hành động"
              style={{ width: 280 }}
              popupMatchSelectWidth={false}
            />
          </Form.Item>
          <Form.Item name="correlationId" label="Mã truy vết"><Input placeholder="Nhập mã truy vết" /></Form.Item>
          <Form.Item name="dates" label="Khoảng thời gian" rules={[{ required: false }]}>
            <DatePicker.RangePicker />
          </Form.Item>
          <Form.Item>
            <Space>
              <Button type="primary" htmlType="submit">Tra cứu</Button>
              <Button onClick={() => { form.resetFields(); setParams({}); }}>Xóa lọc</Button>
              <Button
                onClick={() => void download()}
                loading={isExporting}
                disabled={!params.from || !params.to}
                title={!params.from || !params.to ? "Vui lòng chọn Khoảng thời gian và bấm Tra cứu trước khi xuất CSV" : "Xuất file CSV"}
              >
                Xuất CSV
              </Button>
            </Space>
          </Form.Item>
        </Form>
      </Card>
      {query.isError && <Alert type="error" showIcon message="Không tải được dữ liệu audit" description={errorMessage(query.error)} style={{ marginBottom: 16 }} />}
      {exportError && <Alert type="error" showIcon closable message={exportError} style={{ marginBottom: 16 }} />}
      <Card>
        <Table
          rowKey="id"
          loading={query.isLoading}
          dataSource={query.data?.items ?? []}
          scroll={{ x: "max-content" }}
          pagination={{
            current: query.data?.page ?? 1,
            pageSize: query.data?.size ?? 50,
            total: query.data?.total ?? 0,
            showSizeChanger: true,
            onChange: (page, size) => setParams((current) => ({ ...current, page, size })),
          }}
          onRow={(record) => ({ onClick: () => setSelected(record), style: { cursor: "pointer" } })}
          columns={[
            { title: "ID", dataIndex: "id", width: 80 },
            { title: "Thời gian", render: (_: unknown, record: AuditEntry) => <DateTimeText value={record.occurredAt} /> },
            {
              title: "Phân loại",
              render: (_: unknown, record: AuditEntry) => (
                <Tag color={auditKindColor(record.kind)} title={record.kind}>
                  {auditKindLabel(record.kind)}
                </Tag>
              ),
            },
            { title: "Người thực hiện", dataIndex: "actorNameSnapshot" },
            {
              title: "Hành động",
              render: (_: unknown, record: AuditEntry) => (
                <span title={record.action}>{auditActionLabel(record.action)}</span>
              ),
            },
            {
              title: "Đối tượng",
              render: (_: unknown, record: AuditEntry) => (
                <span title={`${record.entityType} / ${record.entityId}`}>
                  {auditEntityTypeLabel(record.entityType)} / {record.entityId}
                </span>
              ),
            },
          ]}
        />
      </Card>
      <Drawer
        open={!!selected}
        onClose={() => setSelected(undefined)}
        title={`Chi tiết nhật ký #${selected?.id ?? ""}`}
        width={680}
        styles={{ wrapper: { maxWidth: "100vw" } }}
      >
        {selected && <AuditEntryDetails entry={selected} showTechnicalDetails />}
      </Drawer>
      {canVerify && <VerifyDrawer open={verifyOpen} onClose={() => setVerifyOpen(false)} />}
    </>
  );
}
