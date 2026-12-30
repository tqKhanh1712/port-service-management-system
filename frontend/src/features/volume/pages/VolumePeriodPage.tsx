import { useCallback, useEffect, useMemo, useState } from "react";
import {
  App,
  Alert,
  Button,
  Card,
  Col,
  DatePicker,
  Descriptions,
  Divider,
  Empty,
  Form,
  Input,
  InputNumber,
  Modal,
  Popconfirm,
  Row,
  Select,
  Space,
  Spin,
  Switch,
  Table,
  Tag,
  Tooltip,
  Typography,
  Upload,
} from "antd";
import {
  ArrowLeftOutlined,
  CheckCircleOutlined,
  DeleteOutlined,
  DownloadOutlined,
  EditOutlined,
  FileExcelOutlined,
  FilePdfOutlined,
  HistoryOutlined,
  PlusOutlined,
  ReloadOutlined,
  SafetyCertificateOutlined,
  UploadOutlined,
  WarningOutlined,
} from "@ant-design/icons";
import { Link, useLocation, useNavigate, useParams, useSearchParams } from "react-router-dom";
import dayjs, { type Dayjs } from "dayjs";

import { usePermission } from "@/features/auth";
import { OtpSigningModal } from "@/features/esign";
import { DateTimeText } from "@/shared/components/data/DateText";
import { PageHeader } from "@/shared/components/page/PageHeader";
import { formatDate } from "@/shared/lib/format";
import { errorCodeOf, errorMessage } from "@/shared/lib/problem";

import {
  useAcquireVolumeHold,
  useBatchVolumeRecords,
  useCommitVolumeImport,
  useConfirmVolumeRecords,
  useCreateVolumePeriod,
  useDeleteVolumeRecord,
  useDiscardVolumeImport,
  useUpdateVolumeRecord,
  useUploadVolumeImport,
  useVolumePeriods,
  useLockVolumePeriod,
  useSignVolumePeriod,
  useReleaseVolumeHold,
  useReopenVolumePeriod,
  useVolumePeriod,
  useVolumeSummary,
  useActiveContracts,
} from "../hooks/useVolume";
import { useContract, useServices } from "@/features/contracts/hooks/useContracts";
import {
  fetchVolumePeriodPdf,
  type PeriodStatus,
  type RecordRequest,
  type VolumeImportBatch,
  type VolumeRecord,
  type VolumeRecordKind,
} from "../api/volume";

interface PeriodForm {
  contractId: string;
  customerId: string;
  dates: [Dayjs, Dayjs];
}

interface RecordForm {
  recordKind: VolumeRecordKind;
  parentRecordId?: string;
  serviceCode: string;
  occurredOn: Dayjs;
  quantity: number;
  uom: string;
  source: "MANUAL" | "IMPORT" | "API";
  reference?: string;
  note?: string;
}

const statusLabels = { OPEN: "Đang mở", LOCKED: "Đã khóa", REOPENED: "Đã mở lại" };

const INTEGER_UOMS = new Set(["CONT20", "CONT40", "CONT45", "TEU", "TRIP", "SET"]);
const isIntegerUom = (uom?: string | null) => Boolean(uom && INTEGER_UOMS.has(uom.trim().toUpperCase()));

const recordStatusConfig: Record<string, { label: string; color: string }> = {
  PENDING_RECONCILE: { label: "Chờ đối soát", color: "gold" },
  CONFIRMED: { label: "Đã xác nhận", color: "green" },
};

const contractNames: Record<string, string> = {
  "0192f0c0-0000-7000-8000-000000000101": "HD-2026-900101 – HĐ Khai thác cảng Biển Xanh",
  "0192f0c0-0000-7000-8000-000000000102": "HD-2026-900102 – HĐ Vận tải & Bốc xếp Sao Mai",
};

const customerNames: Record<string, string> = {
  "0192f0b0-0000-7000-8000-000000000001": "Công ty TNHH Vận tải Biển Xanh",
  "0192f0b0-0000-7000-8000-000000000002": "Công ty CP Logistics Sao Mai",
};

const availableContracts = [
  {
    contractId: "0192f0c0-0000-7000-8000-000000000101",
    contractNumber: "HD-2026-900101",
    customerId: "0192f0b0-0000-7000-8000-000000000001",
    label: "HD-2026-900101 – Cty TNHH Vận tải Biển Xanh",
    defaultDates: [dayjs("2026-12-01"), dayjs("2026-12-31")] as [Dayjs, Dayjs],
  },
  {
    contractId: "0192f0c0-0000-7000-8000-000000000102",
    contractNumber: "HD-2026-900102",
    customerId: "0192f0b0-0000-7000-8000-000000000002",
    label: "HD-2026-900102 – Cty CP Logistics Sao Mai",
    defaultDates: [dayjs("2026-12-01"), dayjs("2026-12-31")] as [Dayjs, Dayjs],
  },
];

interface ParsedPdfData {
  title: string;
  contractNumber?: string;
  contractId?: string;
  customerId?: string;
  dates?: [Dayjs, Dayjs];
  recordsCount: number;
}

function parsePdfVolumeText(text: string): ParsedPdfData {
  const contractMatch = text.match(/HD-2026-\d+/i) || text.match(/HD[-\s_]\d{4}[-\s_]\d+/i);
  const contractNumber = contractMatch ? contractMatch[0].replace(/\s/g, "") : undefined;

  const matchedContract = availableContracts.find(
    (c) =>
      (contractNumber && (c.contractNumber === contractNumber || c.label.includes(contractNumber))) ||
      (c.contractId && text.includes(c.contractId))
  );

  let dates: [Dayjs, Dayjs] | undefined;
  const isoDates = text.match(/(\d{4}-\d{2}-\d{2})[\s\S]*?(?:den|đến|to|-)\s*(?:ngay\s*)?(\d{4}-\d{2}-\d{2})/i);
  if (isoDates) {
    dates = [dayjs(isoDates[1]), dayjs(isoDates[2])];
  } else if (matchedContract) {
    dates = matchedContract.defaultDates;
  }

  const servicesFound = text.match(/CONT20_HANDLING|CONT40_HANDLING|STORAGE_DAY|TRUCK-TRIP|REEFER_PLUGIN/g) || [];

  return {
    title: text.includes("BIEN BAN") ? "Biên bản nghiệm thu / xác nhận sản lượng" : "Tài liệu sản lượng PDF",
    contractNumber: contractNumber || matchedContract?.contractNumber,
    contractId: matchedContract?.contractId,
    customerId: matchedContract?.customerId,
    dates,
    recordsCount: servicesFound.length,
  };
}

const serviceOptions = [
  {
    value: "CONT20_HANDLING",
    uom: "CONT20",
    name: "Bốc xếp cont 20ft",
    hint: "Đơn vị: Chiếc container 20ft",
  },
  {
    value: "CONT40_HANDLING",
    uom: "CONT40",
    name: "Bốc xếp cont 40ft",
    hint: "Đơn vị: Chiếc container 40ft",
  },
  {
    value: "STORAGE_DAY",
    uom: "CONT_DAY",
    name: "Lưu bãi container",
    hint: "Đơn vị: Cont x Ngày lưu bãi",
  },
  {
    value: "TRUCK-TRIP",
    uom: "TRIP",
    name: "Vận chuyển nội bộ",
    hint: "Đơn vị: Chuyến xe trung chuyển",
  },
  {
    value: "REEFER_PLUGIN",
    uom: "DAY",
    name: "Cắm điện cont lạnh",
    hint: "Đơn vị: Ngày cắm điện bảo quản",
  },
];

export function VolumePeriodPage() {
  const [params] = useSearchParams();
  const location = useLocation();
  const routeParams = useParams();
  const id = routeParams.periodId ?? params.get("periodId") ?? undefined;
  return id ? <VolumePeriodDetail periodId={id} /> : location.pathname.endsWith("/new") ? <CreatePeriod /> : <VolumeWorkspace />;
}

function VolumeWorkspace() {
  const [status, setStatus] = useState<"ALL" | PeriodStatus>("ALL");
  const [periodDates, setPeriodDates] = useState<[string | null, string | null]>([null, null]);
  const [contractSearch, setContractSearch] = useState("");
  const [customerSearch, setCustomerSearch] = useState("");
  const periods = useVolumePeriods(status === "ALL" ? undefined : { status });
  const activeContractsQuery = useActiveContracts();
  const contractLabels = useMemo(() => Object.fromEntries(
    (activeContractsQuery.data ?? []).map((contract) => [contract.contractId, contract.contractNumber]),
  ), [activeContractsQuery.data]);
  const customerLabels = useMemo(() => Object.fromEntries(
    (activeContractsQuery.data ?? []).map((contract) => [contract.customerId, contract.customerName]),
  ), [activeContractsQuery.data]);
  const filteredPeriods = useMemo(() => (periods.data ?? []).filter((period) => {
    const [from, to] = periodDates;
    const matchesDates = (!from || period.periodTo >= from) && (!to || period.periodFrom <= to);
    const contractLabel = period.contractNumber ?? contractLabels[period.contractId] ?? contractNames[period.contractId] ?? period.contractId;
    const customerLabel = period.customerName ?? customerLabels[period.customerId] ?? customerNames[period.customerId] ?? period.customerId;
    const matchesContract = contractLabel.toLocaleLowerCase().includes(contractSearch.trim().toLocaleLowerCase());
    const matchesCustomer = customerLabel.toLocaleLowerCase().includes(customerSearch.trim().toLocaleLowerCase());
    return matchesDates && matchesContract && matchesCustomer;
  }), [periods.data, periodDates, contractSearch, customerSearch, contractLabels, customerLabels]);
  const canRecord = usePermission("Volume.Record");

  return (
    <>
      <PageHeader
        title="Sản lượng"
        subtitle="Theo dõi và quản lý dữ liệu sản lượng khai thác cảng theo hợp đồng."
        extra={
          <Space>
            {!canRecord && (
              <Tag color="cyan" style={{ padding: "4px 10px", fontSize: 13 }}>
                Phòng Kinh doanh (Chế độ: Theo dõi & Chỉ đọc)
              </Tag>
            )}
            {canRecord && (
              <Link to="/volume/periods/new">
                <Button type="primary" icon={<PlusOutlined />}>Tạo kỳ</Button>
              </Link>
            )}
          </Space>
        }
      />
      {!canRecord && (
        <Alert
          type="info"
          showIcon
          style={{ marginBottom: 16 }}
          title="Quyền hạn của Nhân viên Kinh doanh"
          description="Bạn đang xem danh sách kỳ sản lượng của các khách hàng thuộc quản lý của phòng Kinh doanh để theo dõi tiến độ dịch vụ và doanh thu. Quyền sửa đổi, thêm bản ghi và chốt khóa kỳ thuộc trách nhiệm của phòng Khai thác."
        />
      )}
      <Card size="small" style={{ marginBottom: 16 }}>
        <Space wrap>
          <Typography.Text strong>Lọc trạng thái:</Typography.Text>
          <Select
            value={status}
            onChange={setStatus}
            options={[
              { value: "ALL", label: "Tất cả" },
              { value: "OPEN", label: "Đang mở" },
              { value: "REOPENED", label: "Đã mở lại" },
              { value: "LOCKED", label: "Đã khóa" },
            ]}
            style={{ width: 160 }}
          />
          <DatePicker.RangePicker
            format="DD/MM/YYYY"
            value={periodDates.map((date) => date ? dayjs(date) : null) as [Dayjs | null, Dayjs | null]}
            onChange={(dates) => setPeriodDates([dates?.[0]?.format("YYYY-MM-DD") ?? null, dates?.[1]?.format("YYYY-MM-DD") ?? null])}
            placeholder={["Từ ngày", "Đến ngày"]}
          />
          <Input allowClear value={contractSearch} onChange={(event) => setContractSearch(event.target.value)} placeholder="Mã hợp đồng" style={{ width: 190 }} />
          <Input allowClear value={customerSearch} onChange={(event) => setCustomerSearch(event.target.value)} placeholder="Tên khách hàng" style={{ width: 220 }} />
          <Button onClick={() => {
            setStatus("ALL");
            setPeriodDates([null, null]);
            setContractSearch("");
            setCustomerSearch("");
          }}>Xóa bộ lọc</Button>
          <Button icon={<ReloadOutlined />} onClick={() => void periods.refetch()}>Tải lại</Button>
        </Space>
      </Card>
      <Card size="small" title={`Danh sách kỳ (${filteredPeriods.length})`} loading={periods.isLoading}>
        {periods.isError ? <Alert type="error" showIcon title="Không tải được danh sách kỳ" description={errorMessage(periods.error)} /> : (
          <Table
            rowKey="id"
            size="middle"
            scroll={{ x: "max-content" }}
            dataSource={filteredPeriods}
            pagination={{ pageSize: 10 }}
            locale={{ emptyText: "Chưa có kỳ sản lượng" }}
            columns={[
              { title: "Từ ngày", dataIndex: "periodFrom", render: (v: string) => formatDate(v) },
              { title: "Đến ngày", dataIndex: "periodTo", render: (v: string) => formatDate(v) },
              {
                title: "Hợp đồng",
                dataIndex: "contractId",
                render: (_: string, row) => row.contractNumber ?? contractLabels[row.contractId] ?? contractNames[row.contractId] ?? row.contractId,
                ellipsis: true,
              },
              {
                title: "Khách hàng",
                dataIndex: "customerId",
                render: (_: string, row) => row.customerName ?? customerLabels[row.customerId] ?? customerNames[row.customerId] ?? row.customerId,
                ellipsis: true,
              },
              {
                title: "Trạng thái",
                render: (_: unknown, row) => (
                  <Tag color={row.status === "LOCKED" ? "green" : row.status === "REOPENED" ? "orange" : "blue"}>
                    {statusLabels[row.status]}
                  </Tag>
                ),
              },
              { title: "Lần khóa", dataIndex: "lockSeq", align: "center" },
              { title: "", render: (_: unknown, row) => <Link to={`/volume/periods/${row.id}`}><Button type="link">Mở chi tiết</Button></Link> },
            ]}
          />
        )}
      </Card>
    </>
  );
}

function CreatePeriod() {
  const { message } = App.useApp();
  const navigate = useNavigate();
  const [searchParams] = useSearchParams();
  const initialContractId = searchParams.get("contractId");
  const create = useCreateVolumePeriod();
  const activeContractsQuery = useActiveContracts();
  const [form] = Form.useForm<PeriodForm>();

  const contractOptions = useMemo(() => (activeContractsQuery.data && activeContractsQuery.data.length > 0)
    ? activeContractsQuery.data.map((c) => ({
        contractId: c.contractId,
        contractNumber: c.contractNumber,
        customerId: c.customerId,
        label: `${c.contractNumber} – ${c.customerName}`,
        defaultDates: [dayjs("2026-12-01"), dayjs("2026-12-31")] as [Dayjs, Dayjs],
      }))
    : availableContracts, [activeContractsQuery.data]);

  const fillContract = useCallback((item: (typeof contractOptions)[number]) => {
    form.setFieldsValue({
      contractId: item.contractId,
      customerId: item.customerId,
      dates: item.defaultDates,
    });
  }, [form]);

  useEffect(() => {
    if (initialContractId && contractOptions.length > 0) {
      const match = contractOptions.find((c) => c.contractId === initialContractId);
      if (match) {
        fillContract(match);
      }
    }
  }, [initialContractId, contractOptions, fillContract]);

  const [extractedInfo, setExtractedInfo] = useState<{
    title: string;
    contract: string;
    dates: string;
    recordsCount: number;
  } | null>(null);

  const applyParsedPdf = (parsed: ParsedPdfData, fileName: string) => {
    if (parsed.contractId) {
      form.setFieldsValue({
        contractId: parsed.contractId,
        customerId: parsed.customerId,
        dates: parsed.dates,
      });
      setExtractedInfo({
        title: `${fileName} – ${parsed.title}`,
        contract: availableContracts.find((c) => c.contractId === parsed.contractId)?.label || parsed.contractId,
        dates: parsed.dates ? `${parsed.dates[0].format("YYYY-MM-DD")} đến ${parsed.dates[1].format("YYYY-MM-DD")}` : "Tháng 12/2026",
        recordsCount: parsed.recordsCount,
      });
      message.success(`Đã trích xuất thông tin từ PDF "${fileName}" thành công!`);
    } else {
      message.warning("Đã đọc file PDF nhưng không tìm thấy số hợp đồng tương thích (ví dụ HD-2026-900101 hoặc HD-2026-900102).");
    }
  };

  const handlePdfUpload = (file: File) => {
    const reader = new FileReader();
    reader.onload = () => {
      const text = String(reader.result || "");
      const parsed = parsePdfVolumeText(text);
      applyParsedPdf(parsed, file.name);
    };
    reader.readAsText(file);
  };

  const submit = async (values: PeriodForm) => {
    try {
      const period = await create.mutateAsync({
        contractId: values.contractId,
        customerId: values.customerId,
        periodFrom: values.dates[0].format("YYYY-MM-DD"),
        periodTo: values.dates[1].format("YYYY-MM-DD"),
      });
      message.success("Đã tạo kỳ sản lượng.");
      navigate(`/volume?periodId=${encodeURIComponent(period.id)}`);
    } catch (error) {
      message.error(errorMessage(error));
    }
  };

  return (
    <>
      <PageHeader
        title="Sản lượng"
        subtitle="Tạo kỳ sản lượng và quản lý dữ liệu chốt kỳ."
        extra={
          <Button icon={<ArrowLeftOutlined />} onClick={() => navigate("/volume")}>
            Về danh sách sản lượng
          </Button>
        }
      />
      <Card title="Tạo kỳ sản lượng" style={{ maxWidth: 760 }}>
        <Card
          size="small"
          style={{ marginBottom: 16, backgroundColor: "#fafafa" }}
          title={
            <Space>
              <FilePdfOutlined style={{ color: "#ff4d4f", fontSize: 16 }} />
              <Typography.Text strong>Nhập thông tin tự động từ file PDF / Biên bản sản lượng</Typography.Text>
            </Space>
          }
          extra={
            <a href="/samples/bien_ban_san_luong_mau.pdf" download="bien_ban_san_luong_mau.pdf">
              <Button size="small" icon={<DownloadOutlined />}>Tải file PDF mẫu</Button>
            </a>
          }
        >
          <Space direction="vertical" style={{ width: "100%" }}>
            <Typography.Text type="secondary">
              Hệ thống hỗ trợ đọc tự động số hợp đồng, mã khách hàng và khoảng ngày của kỳ sản lượng từ file PDF biên bản nghiệm thu:
            </Typography.Text>
            <Space wrap>
              <Upload
                accept=".pdf"
                showUploadList={false}
                beforeUpload={(file) => {
                  handlePdfUpload(file);
                  return false;
                }}
              >
                <Button icon={<UploadOutlined />} type="default">Chọn file PDF từ máy tính</Button>
              </Upload>
            </Space>
            {extractedInfo && (
              <Alert
                type="success"
                showIcon
                message={`Đã đọc thành công thông tin từ PDF: ${extractedInfo.title}`}
                description={
                  <Space direction="vertical" style={{ marginTop: 4 }}>
                    <div>• Hợp đồng trích xuất: <b>{extractedInfo.contract}</b></div>
                    <div>• Khoảng thời gian kỳ: <b>{extractedInfo.dates}</b></div>
                    {extractedInfo.recordsCount > 0 && (
                      <div>• Tìm thấy <b>{extractedInfo.recordsCount} dịch vụ sản lượng</b> trong bảng kê của biên bản PDF.</div>
                    )}
                  </Space>
                }
              />
            )}
          </Space>
        </Card>

        <Alert
          type="info"
          showIcon
          style={{ marginBottom: 16 }}
          message="Lưu ý nghiệp vụ khi tạo kỳ sản lượng"
          description="Mỗi hợp đồng chỉ có một kỳ sản lượng trong cùng khoảng thời gian (không được chồng lấn) và phải nằm trong thời hạn hiệu lực của hợp đồng."
        />
        <Form form={form} layout="vertical" onFinish={submit}>
          <Form.Item name="contractId" label="Hợp đồng áp dụng" rules={[{ required: true, message: "Chọn hoặc nhập hợp đồng" }]}>
            <Select
              placeholder="Chọn hợp đồng trong danh mục"
              loading={activeContractsQuery.isLoading}
              options={contractOptions.map((c) => ({
                value: c.contractId,
                label: c.label,
              }))}
              onChange={(value) => {
                const found = contractOptions.find((c) => c.contractId === value);
                if (found) {
                  form.setFieldsValue({
                    customerId: found.customerId,
                    dates: found.defaultDates,
                  });
                }
              }}
            />
          </Form.Item>
          <Form.Item name="customerId" label="Mã khách hàng" rules={[{ required: true, message: "Mã khách hàng" }]}>
            <Input placeholder="Tự động điền theo hợp đồng đã chọn" readOnly />
          </Form.Item>
          <Form.Item
            name="dates"
            label="Khoảng thời gian kỳ sản lượng"
            rules={[{ required: true, message: "Chọn khoảng thời gian" }]}
            extra="Khoảng thời gian không được trùng lặp với các kỳ đã tạo trước đó của cùng hợp đồng."
          >
            <DatePicker.RangePicker style={{ width: "100%" }} format="YYYY-MM-DD" />
          </Form.Item>
          <Space>
            <Button type="primary" htmlType="submit" loading={create.isPending}>
              Tạo kỳ sản lượng
            </Button>
            <Button onClick={() => navigate("/volume")}>Hủy / Quay lại</Button>
          </Space>
        </Form>
      </Card>
    </>
  );
}

function VolumePeriodDetail({ periodId }: { periodId: string }) {
  const navigate = useNavigate();
  const { message } = App.useApp();
  const period = useVolumePeriod(periodId);
  const canRecord = usePermission("Volume.Record");
  const canImport = usePermission("Volume.Import");
  const canLock = usePermission("Volume.Lock");
  const canReopen = usePermission("Volume.ReopenPeriod");
  const canHold = usePermission("PaymentSheet.Submit");
  const hasAuditRead = usePermission("Audit.Read");
  const hasAuditReadAll = usePermission("Audit.ReadAll");
  const canReadAudit = hasAuditRead || hasAuditReadAll;
  const batch = useBatchVolumeRecords(periodId);
  const updateRecordMutation = useUpdateVolumeRecord(periodId);
  const deleteRecordMutation = useDeleteVolumeRecord(periodId);
  const uploadImport = useUploadVolumeImport(periodId);
  const commitImport = useCommitVolumeImport(periodId);
  const discardImport = useDiscardVolumeImport(periodId);
  const confirm = useConfirmVolumeRecords(periodId);
  const summary = useVolumeSummary(periodId);
  const lock = useLockVolumePeriod(periodId);
  const signPeriodMutation = useSignVolumePeriod(periodId);
  const reopen = useReopenVolumePeriod(periodId);
  const acquireHold = useAcquireVolumeHold(periodId);
  const releaseHold = useReleaseVolumeHold(periodId);
  const contractQuery = useContract(period.data?.contractId);
  const catalogQuery = useServices();

  const contractServices = useMemo(() => {
    const services = contractQuery.data?.services;
    if (services && services.length > 0) {
      return services.map((s) => {
        const hardcoded = serviceOptions.find((opt) => opt.value === s.serviceCode);
        const catalogItem = catalogQuery.data?.find((c) => c.code === s.serviceCode);
        return {
          value: s.serviceCode,
          name: hardcoded?.name || catalogItem?.name || s.serviceCode,
          uom: hardcoded?.uom || catalogItem?.uom || "ITEM",
          hint: hardcoded?.hint || (catalogItem ? `Đơn vị: ${catalogItem.uom}` : undefined),
        };
      });
    }
    return serviceOptions;
  }, [contractQuery.data?.services, catalogQuery.data]);

  const [recordForm] = Form.useForm<RecordForm>();
  const selectedRecordKind = Form.useWatch("recordKind", recordForm) ?? "REQUEST";
  const selectedServiceCode = Form.useWatch("serviceCode", recordForm);
  const currentService = contractServices.find((item) => item.value === selectedServiceCode);
  const requireInteger = isIntegerUom(currentService?.uom);
  const [holdForm] = Form.useForm<{ sheetId: string }>();
  const [reasonOpen, setReasonOpen] = useState(false);
  const [reconcileOpen, setReconcileOpen] = useState(false);
  const [reconcileNote, setReconcileNote] = useState("");
  const [importBatch, setImportBatch] = useState<VolumeImportBatch | null>(null);
  const [onlyDiscrepancies, setOnlyDiscrepancies] = useState(false);
  const [downloadingPdf, setDownloadingPdf] = useState(false);
  const [otpAction, setOtpAction] = useState<"sign" | "lock" | null>(null);
  const [editingRecord, setEditingRecord] = useState<VolumeRecord | null>(null);
  const [editForm] = Form.useForm<{
    serviceCode: string;
    occurredOn: Dayjs;
    quantity: number;
    note?: string;
  }>();
  const editServiceCode = Form.useWatch("serviceCode", editForm);
  const editService = contractServices.find((item) => item.value === editServiceCode);
  const editRequireInteger = isIntegerUom(editService?.uom ?? editingRecord?.uom);

  const openEditRecord = (record: VolumeRecord) => {
    setEditingRecord(record);
    editForm.setFieldsValue({
      serviceCode: record.serviceCode,
      occurredOn: dayjs(record.occurredOn),
      quantity: Number(record.quantity),
      note: record.note ?? "",
    });
  };

  const doSaveEditRecord = async () => {
    if (!editingRecord) return;
    try {
      const values = await editForm.validateFields();
      const matched = contractServices.find((item) => item.value === values.serviceCode);
      await updateRecordMutation.mutateAsync({
        recordId: editingRecord.id,
        record: {
          serviceCode: values.serviceCode,
          occurredOn: values.occurredOn.format("YYYY-MM-DD"),
          quantity: Number(values.quantity),
          uom: matched?.uom ?? editingRecord.uom,
          note: values.note?.trim() || undefined,
          customerReportedQuantity: editingRecord.customerReportedQuantity ?? undefined,
        },
        version: editingRecord.version ?? 0,
      });
      updateRecordMutation.resetKey();
      message.success("Đã cập nhật bản ghi sản lượng.");
      setEditingRecord(null);
    } catch (error) {
      if (error && typeof error === "object" && "errorFields" in error) return;
      message.error(errorMessage(error));
    }
  };

  const doDeleteRecord = async (recordId: string) => {
    try {
      await deleteRecordMutation.mutateAsync(recordId);
      deleteRecordMutation.resetKey();
      message.success("Đã xóa bản ghi sản lượng.");
    } catch (error) {
      message.error(errorMessage(error));
    }
  };

  if (period.isLoading) return <Spin />;
  if (period.isError || !period.data) {
    return <Card type="inner" title="Không tải được kỳ sản lượng">{errorMessage(period.error)}</Card>;
  }
  const data = period.data;
  const editable = data.status !== "LOCKED";
  const records = data.records ?? [];
  const pendingRecords = records.filter((record) => record.status === "PENDING_RECONCILE");
  const requestRecords = records.filter((record) => record.recordKind === "REQUEST");
  const linkedRequestIds = new Set(
    records
      .filter((record) => record.recordKind !== "REQUEST" && record.parentRecordId)
      .map((record) => record.parentRecordId!),
  );
  const unlinkedRequestRecords = requestRecords.filter((req) => !linkedRequestIds.has(req.id));
  const recordById = new Map<string, VolumeRecord>(records.map((r) => [r.id, r]));

  const pairCodeByRecordId = new Map<string, string>();
  requestRecords.forEach((req, idx) => {
    const code = `#YC-${String(idx + 1).padStart(2, "0")}`;
    pairCodeByRecordId.set(req.id, code);
  });
  for (const r of records) {
    if (r.recordKind !== "REQUEST" && r.parentRecordId && pairCodeByRecordId.has(r.parentRecordId)) {
      pairCodeByRecordId.set(r.id, pairCodeByRecordId.get(r.parentRecordId)!);
    }
  }

  const orderedRecords = (() => {
    const actualsByParent = new Map<string, VolumeRecord[]>();
    for (const r of records) {
      if (r.recordKind !== "REQUEST" && r.parentRecordId) {
        const list = actualsByParent.get(r.parentRecordId) ?? [];
        list.push(r);
        actualsByParent.set(r.parentRecordId, list);
      }
    }
    const list: VolumeRecord[] = [];
    for (const req of requestRecords) {
      list.push(req);
      const linked = actualsByParent.get(req.id) ?? [];
      list.push(...linked);
    }
    for (const r of records) {
      if (r.recordKind !== "REQUEST" && !r.parentRecordId) {
        list.push(r);
      }
    }
    return list;
  })();

  const reconciliationRows = (() => {
    const actualsByParent = new Map<string, VolumeRecord[]>();
    for (const r of records) {
      if (r.recordKind !== "REQUEST" && r.parentRecordId) {
        const list = actualsByParent.get(r.parentRecordId) ?? [];
        list.push(r);
        actualsByParent.set(r.parentRecordId, list);
      }
    }
    const rows: { key: string; request?: VolumeRecord; actual?: VolumeRecord }[] = [];
    for (const req of requestRecords) {
      const linked = actualsByParent.get(req.id) ?? [];
      if (linked.length === 0) {
        rows.push({ key: req.id, request: req });
      } else {
        for (const act of linked) {
          rows.push({ key: `${req.id}:${act.id}`, request: req, actual: act });
        }
      }
    }
    for (const r of records) {
      if (r.recordKind !== "REQUEST" && !r.parentRecordId) {
        rows.push({ key: r.id, actual: r });
      }
    }
    return rows;
  })();

  const pairDiff = (pair: { request?: VolumeRecord; actual?: VolumeRecord }): number | null => {
    if (pair.request && pair.actual) {
      return Number(pair.actual.quantity) - Number(pair.request.quantity);
    }
    return null;
  };

  const mismatchedPairs = reconciliationRows.filter((pair) => {
    const d = pairDiff(pair);
    return d !== null && d !== 0;
  });
  const displayedReconciliationRows = onlyDiscrepancies ? mismatchedPairs : reconciliationRows;

  const downloadVolumePdf = async () => {
    setDownloadingPdf(true);
    try {
      const blob = await fetchVolumePeriodPdf(data.id);
      const url = URL.createObjectURL(blob);
      window.open(url, "_blank", "noopener");
      window.setTimeout(() => URL.revokeObjectURL(url), 60_000);
    } catch (error) {
      message.error(errorMessage(error));
    } finally {
      setDownloadingPdf(false);
    }
  };

  const doSignPeriod = () => setOtpAction("sign");

  const confirmPending = async () => {
    try {
      const result = await confirm.mutateAsync({
        recordIds: pendingRecords.map((record) => record.id),
        note: reconcileNote.trim() || undefined,
      });
      confirm.resetKey();
      setReconcileOpen(false);
      setReconcileNote("");
      message.success(`Đã xác nhận đối soát ${result.confirmed} bản ghi.`);
    } catch (error) {
      message.error(errorMessage(error));
    }
  };

  const prefillActualFromRequest = (req: VolumeRecord) => {
    recordForm.setFieldsValue({
      recordKind: "ACTUAL",
      parentRecordId: req.id,
      serviceCode: req.serviceCode,
      uom: req.uom,
      occurredOn: dayjs(req.occurredOn),
      quantity: Number(req.quantity),
      source: "MANUAL",
    });
    document.getElementById("volume-record-form-card")?.scrollIntoView({ behavior: "smooth" });
  };

  const submitRecord = async (values: RecordForm) => {
    const qty = Number(values.quantity);
    if (isIntegerUom(values.uom) && !Number.isInteger(qty)) {
      message.error(`Đơn vị tính ${values.uom} chỉ cho phép nhập số nguyên dương, không chấp nhận số thập phân.`);
      return;
    }
    const kind = values.recordKind ?? "ACTUAL";
    const input: RecordRequest = {
      recordKind: kind,
      parentRecordId: kind === "ACTUAL" && values.parentRecordId ? values.parentRecordId : undefined,
      serviceCode: values.serviceCode,
      occurredOn: values.occurredOn.format("YYYY-MM-DD"),
      quantity: Number(values.quantity),
      uom: values.uom,
      source: values.source || "MANUAL",
      reference: values.reference?.trim() ? values.reference.trim() : undefined,
      note: values.note?.trim() ? values.note.trim() : undefined,
      status: "PENDING_RECONCILE",
    };
    try {
      const result = await batch.mutateAsync([input]);
      batch.resetKey();
      message.success(`Đã lưu: thêm ${result.inserted}, cập nhật ${result.updated}.`);
      recordForm.resetFields();
      recordForm.setFieldsValue({
        recordKind: "REQUEST",
        source: "MANUAL",
        quantity: 1,
        occurredOn: dayjs(data.periodFrom),
      });
    } catch (error) {
      message.error(errorMessage(error));
    }
  };

  const doLock = () => setOtpAction("lock");

  const doReopen = async (reason: string) => {
    try {
      await reopen.mutateAsync(reason);
      reopen.resetKey();
      setReasonOpen(false);
      message.success("Đã mở lại kỳ sản lượng.");
    } catch (error) {
      message.error(errorMessage(error));
    }
  };

  const submitHold = async (values: { sheetId: string }) => {
    try {
      await acquireHold.mutateAsync({ sheetId: values.sheetId, expectedLockSeq: data.lockSeq });
      acquireHold.resetKey();
      holdForm.resetFields();
      message.success("Đã giữ kỳ cho bảng thanh toán.");
    } catch (error) {
      message.error(errorMessage(error));
    }
  };

  const doRelease = async (sheetId: string) => {
    try {
      await releaseHold.mutateAsync(sheetId);
      releaseHold.resetKey();
      message.success("Đã nhả giữ kỳ.");
    } catch (error) {
      message.error(errorMessage(error));
    }
  };

  const uploadImportFile = async (file: File) => {
    try {
      const result = await uploadImport.mutateAsync(file);
      uploadImport.resetKey();
      setImportBatch(result);
      message.success(result.status === "VALIDATED"
        ? `Tệp hợp lệ: ${result.totalRows} dòng.`
        : `Tệp có ${result.errorRows} dòng lỗi; xem chi tiết trước khi nhập.`);
    } catch (error) {
      message.error(errorMessage(error));
    }
  };

  const commitImportBatch = async () => {
    if (!importBatch) return;
    try {
      const result = await commitImport.mutateAsync(importBatch.id);
      commitImport.resetKey();
      setImportBatch({ ...importBatch, status: "COMMITTED", committedAt: new Date().toISOString() });
      message.success(`Đã nhập ${result.inserted} dòng mới, cập nhật ${result.updated} dòng.`);
    } catch (error) {
      message.error(errorMessage(error));
    }
  };

  const discardImportBatch = async () => {
    if (!importBatch) return;
    try {
      await discardImport.mutateAsync(importBatch.id);
      discardImport.resetKey();
      setImportBatch(null);
      message.success("Đã hủy đợt nhập.");
    } catch (error) {
      message.error(errorMessage(error));
    }
  };

  return (
    <>
      <PageHeader
        title="Chi tiết kỳ sản lượng"
        subtitle={`${formatDate(data.periodFrom)} – ${formatDate(data.periodTo)}`}
        extra={
          <Space>
            <Button icon={<ArrowLeftOutlined />} onClick={() => navigate("/volume")}>
              Về danh sách sản lượng
            </Button>
            {!canRecord && (
              <Tag color="cyan" style={{ padding: "4px 8px" }}>
                Kinh doanh (Chỉ đọc)
              </Tag>
            )}
            <Button icon={<ReloadOutlined />} onClick={() => void period.refetch()}>
              Tải lại
            </Button>
            <Button
              icon={<FilePdfOutlined />}
              loading={downloadingPdf}
              onClick={() => void downloadVolumePdf()}
            >
              Biên bản ký (PDF)
            </Button>
            {data.status === "LOCKED" && !data.signedAt && canLock && (
              <Button
                icon={<SafetyCertificateOutlined />}
                loading={signPeriodMutation.isPending}
                onClick={doSignPeriod}
              >
                Ký xác nhận
              </Button>
            )}
            {canReadAudit && (
              <Link to={`/audit/VOLUME_PERIOD/${encodeURIComponent(data.id)}`}>
                <Button icon={<HistoryOutlined />}>Nhật ký Audit</Button>
              </Link>
            )}
            {data.status === "LOCKED" && canReopen && (
              <Button onClick={() => setReasonOpen(true)} loading={reopen.isPending}>
                Mở lại kỳ
              </Button>
            )}
            {editable && canRecord && pendingRecords.length > 0 && (
              <Button onClick={() => setReconcileOpen(true)} loading={confirm.isPending}>
                Xác nhận đối soát ({pendingRecords.length})
              </Button>
            )}
            {editable && canLock && (() => {
              const actualCount = records.filter((r) => r.recordKind !== "REQUEST").length;
              const pendingTotal = data.pendingCount ?? pendingRecords.length;
              const lockDisabledReason =
                actualCount === 0
                  ? "Cần có ít nhất 1 bản ghi sản lượng thực tế trước khi khóa & ký xác nhận kỳ"
                  : pendingTotal > 0
                    ? `Còn ${pendingTotal} bản ghi chờ đối soát — vui lòng bấm Xác nhận đối soát trước khi khóa & ký kỳ`
                    : undefined;
              return (
                <Tooltip title={lockDisabledReason}>
                  <Button
                    type="primary"
                    icon={<SafetyCertificateOutlined />}
                    onClick={doLock}
                    loading={lock.isPending}
                    disabled={Boolean(lockDisabledReason)}
                  >
                    Khóa &amp; Ký xác nhận
                  </Button>
                </Tooltip>
              );
            })()}
          </Space>
        }
      />
      {!canRecord && (
        <Alert
          type="info"
          showIcon
          style={{ marginBottom: 16 }}
          title="Chế độ theo dõi của Nhân viên Kinh doanh"
          description="Bạn đang theo dõi tiến độ sản lượng của hợp đồng này. Bạn có quyền xem số liệu, xem tổng hợp và vết kiểm toán (Audit), nhưng không thể chỉnh sửa bản ghi hoặc chốt khóa kỳ."
        />
      )}
      <Card size="small" title="Thông tin kỳ">
        <Descriptions column={{ xs: 1, sm: 2, lg: 4 }} size="small">
          <Descriptions.Item label="Hợp đồng">
            {contractQuery.data
              ? `${contractQuery.data.number} – ${contractQuery.data.title}`
              : (contractNames[data.contractId] ?? data.contractId)}
          </Descriptions.Item>
          <Descriptions.Item label="Khách hàng">
            {contractQuery.data?.customerName ?? customerNames[data.customerId] ?? data.customerId}
          </Descriptions.Item>
          <Descriptions.Item label="Trạng thái">
            <Tag color={data.status === "LOCKED" ? "green" : data.status === "REOPENED" ? "orange" : "blue"}>{statusLabels[data.status]}</Tag>
          </Descriptions.Item>
          <Descriptions.Item label="Lần khóa kỳ">{data.lockSeq}</Descriptions.Item>
          <Descriptions.Item label="Chờ đối soát">
            {data.pendingCount ?? records.filter((record) => record.status === "PENDING_RECONCILE").length}
          </Descriptions.Item>
          <Descriptions.Item label="Dòng chênh lệch">
            {mismatchedPairs.length > 0 ? (
              <Tag color="orange" icon={<WarningOutlined />}>
                {mismatchedPairs.length} cặp bị lệch
              </Tag>
            ) : (
              <Tag color="green" icon={<CheckCircleOutlined />}>
                Không có chênh lệch
              </Tag>
            )}
          </Descriptions.Item>
          <Descriptions.Item label="Chữ ký xác nhận">
            {data.signedAt ? (
              <Space direction="vertical" size={2}>
                <Tag color="green" icon={<SafetyCertificateOutlined />}>
                  {data.signedByName ?? "Đã ký xác nhận"}
                </Tag>
                <Typography.Text type="secondary" style={{ fontSize: 11 }}>
                  <DateTimeText value={data.signedAt} />
                  {data.signatureHash ? ` · SHA-256: ${data.signatureHash.slice(0, 10)}…` : ""}
                </Typography.Text>
              </Space>
            ) : (
              <Tag color="default">Chưa ký xác nhận</Tag>
            )}
          </Descriptions.Item>
          {data.lockedAt && <Descriptions.Item label="Khóa lúc"><DateTimeText value={data.lockedAt} /></Descriptions.Item>}
          {data.lastReopenReason && <Descriptions.Item label="Lý do mở lại">{data.lastReopenReason}</Descriptions.Item>}
        </Descriptions>
        {data.holds && data.holds.length > 0 && (
          <>
            <Divider style={{ margin: "12px 0" }} />
            <Typography.Text strong>Billing Hold đang hoạt động: </Typography.Text>
            {data.holds.filter((hold) => !hold.releasedAt).map((hold) => (
              <Typography.Text key={hold.sheetId} style={{ marginRight: 16 }}>
                Sheet {hold.sheetId} · lockSeq {hold.lockSeq}
                <Button type="link" size="small" loading={releaseHold.isPending} onClick={() => void doRelease(hold.sheetId)}>Nhả giữ</Button>
              </Typography.Text>
            ))}
          </>
        )}
      </Card>
      <Card size="small" title="Bản ghi sản lượng" style={{ marginTop: 16 }}>
        {records.length === 0 ? (
          <Empty description="Chưa có bản ghi" />
        ) : (
          <Table
            rowKey="id"
            size="small"
            dataSource={orderedRecords}
            pagination={{ pageSize: 10 }}
            columns={[
              {
                title: "Cặp",
                width: 90,
                render: (_, row) => {
                  const code = pairCodeByRecordId.get(row.id);
                  if (!code) return <Tag>Độc lập</Tag>;
                  return row.recordKind === "REQUEST" ? (
                    <Tag color="purple">{code}</Tag>
                  ) : (
                    <Tag color="cyan">↳ {code}</Tag>
                  );
                },
              },
              { title: "Dịch vụ", dataIndex: "serviceCode" },
              {
                title: "Bước ghi",
                render: (_, row) =>
                  row.recordKind === "REQUEST" ? (
                    <Tag color="purple">1. Yêu cầu KH</Tag>
                  ) : row.parentRecordId ? (
                    <Tag color="cyan">2. Thực tế</Tag>
                  ) : (
                    <Tag>Thực tế</Tag>
                  ),
              },
              { title: "Ngày", dataIndex: "occurredOn", width: 110, render: (v: string) => formatDate(v) },
              {
                title: "Số lượng",
                render: (_, row) => (
                  <Typography.Text strong>
                    {Number(row.quantity)} {row.uom}
                  </Typography.Text>
                ),
              },
              {
                title: "Trạng thái",
                dataIndex: "status",
                render: (status: string) => {
                  const cfg = recordStatusConfig[status] ?? { label: status, color: "default" };
                  return <Tag color={cfg.color}>{cfg.label}</Tag>;
                },
              },
              ...(canRecord && editable
                ? [
                    {
                      title: "Thao tác",
                      render: (_: unknown, row: VolumeRecord) =>
                        row.recordKind === "REQUEST" ? (
                          linkedRequestIds.has(row.id) ? (
                            <Tag color="default">Đã có SL thực tế</Tag>
                          ) : (
                            <Button
                              type="link"
                              size="small"
                              onClick={() => prefillActualFromRequest(row)}
                            >
                              Ghi SL thực tế
                            </Button>
                          )
                        ) : null,
                    },
                  ]
                : []),
            ]}
          />
        )}
      </Card>
      <Card
        size="small"
        title={
          <Space wrap>
            <span>Đối chiếu & Nhật ký sản lượng 2 bên (Yêu cầu KH ↔ Thực tế)</span>
            {mismatchedPairs.length > 0 && (
              <Tag color="orange" icon={<WarningOutlined />}>
                {mismatchedPairs.length} cặp chênh lệch
              </Tag>
            )}
          </Space>
        }
        extra={
          <Space wrap>
            <Space size={6}>
              <Typography.Text type="secondary" style={{ fontSize: 13 }}>
                Chỉ hiện dòng bị lệch
              </Typography.Text>
              <Switch
                size="small"
                checked={onlyDiscrepancies}
                onChange={setOnlyDiscrepancies}
              />
            </Space>
            {canReadAudit && (
              <Link to={`/audit/VOLUME_PERIOD/${encodeURIComponent(data.id)}`}>
                <Button size="small" icon={<HistoryOutlined />}>Nhật ký Audit</Button>
              </Link>
            )}
          </Space>
        }
        style={{ marginTop: 16 }}
      >
        <Typography.Paragraph type="secondary" style={{ marginBottom: 12 }}>
          Theo dõi liên kết giữa bản ghi Yêu cầu của khách hàng (Lần ghi 1) và Sản lượng thực tế cảng thực hiện (Lần ghi 2). Các cặp bị lệch số lượng sẽ tự động đánh dấu cảnh báo để xử lý trước khi ký khóa kỳ.
        </Typography.Paragraph>
        {mismatchedPairs.length > 0 && (
          <Alert
            type="warning"
            showIcon
            icon={<WarningOutlined />}
            style={{ marginBottom: 12 }}
            title={`Phát hiện ${mismatchedPairs.length} cặp sản lượng chênh lệch giữa Khách hàng yêu cầu và Thực tế cảng ghi nhận!`}
            description="Vui lòng rà soát các dòng đánh dấu cảnh báo bên dưới, kiểm tra phiếu giao nhận và xác nhận đối soát trước khi khóa kỳ tính tiền."
          />
        )}
        {displayedReconciliationRows.length === 0 ? (
          <Empty description={onlyDiscrepancies ? "Không có cặp nào bị lệch" : "Chưa có dữ liệu đối chiếu trong kỳ"} />
        ) : (
          <Table
            rowKey="key"
            size="small"
            tableLayout="fixed"
            pagination={{ pageSize: 10 }}
            dataSource={displayedReconciliationRows}
            onRow={(pair) => {
              const d = pairDiff(pair);
              return {
                style: d !== null && d !== 0 ? { backgroundColor: "#fffbe6", fontWeight: 500 } : undefined,
              };
            }}
            columns={[
              {
                title: "Dịch vụ & Ngày",
                width: editable && canRecord ? "19%" : "22%",
                render: (_, pair) => {
                  const ref = pair.actual ?? pair.request!;
                  const code = pair.request ? pairCodeByRecordId.get(pair.request.id) : undefined;
                  return (
                    <div style={{ wordBreak: "break-word" }}>
                      <div>
                        {code && <Tag color="purple" style={{ marginBottom: 2 }}>{code}</Tag>}
                      </div>
                      <Typography.Text strong style={{ fontSize: 13 }}>{ref.serviceCode}</Typography.Text>
                      <div>
                        <Typography.Text type="secondary" style={{ fontSize: 12 }}>
                          {formatDate(ref.occurredOn)} · {ref.uom}
                        </Typography.Text>
                      </div>
                    </div>
                  );
                },
              },
              {
                title: "1. Khách hàng yêu cầu",
                width: "21%",
                render: (_, pair) =>
                  pair.request ? (
                    <div style={{ wordBreak: "break-word" }}>
                      <Typography.Text strong style={{ color: "#722ed1" }}>
                        {Number(pair.request.quantity)} {pair.request.uom}
                      </Typography.Text>
                      <div style={{ fontSize: 12 }}>
                        <Typography.Text type="secondary">
                          {pair.request.createdByName || "Hệ thống"}
                        </Typography.Text>
                      </div>
                      {pair.request.createdAt && (
                        <div style={{ fontSize: 12 }}>
                          <Typography.Text type="secondary">
                            <DateTimeText value={pair.request.createdAt} />
                          </Typography.Text>
                        </div>
                      )}
                    </div>
                  ) : (
                    <Typography.Text type="secondary">Ghi nhận trực tiếp</Typography.Text>
                  ),
              },
              {
                title: "2. Thực tế cảng thực hiện",
                width: "21%",
                render: (_, pair) =>
                  pair.actual ? (
                    <div style={{ wordBreak: "break-word" }}>
                      <Typography.Text strong style={{ color: "#0958d9" }}>
                        {Number(pair.actual.quantity)} {pair.actual.uom}
                      </Typography.Text>
                      <div style={{ fontSize: 12 }}>
                        <Typography.Text type="secondary">
                          {pair.actual.createdByName || "Hệ thống"}
                        </Typography.Text>
                      </div>
                      {pair.actual.createdAt && (
                        <div style={{ fontSize: 12 }}>
                          <Typography.Text type="secondary">
                            <DateTimeText value={pair.actual.createdAt} />
                          </Typography.Text>
                        </div>
                      )}
                    </div>
                  ) : (
                    <Tag color="gold">Chờ thực hiện</Tag>
                  ),
              },
              {
                title: "Chênh lệch & Đối soát",
                width: editable && canRecord ? "25%" : "36%",
                render: (_, pair) => {
                  const diff = pairDiff(pair);
                  const uom = pair.actual?.uom ?? pair.request?.uom ?? "";
                  const target = pair.actual ?? pair.request!;
                  const signer = target.reconciledByName ?? target.confirmedByName;
                  const at = target.reconciledAt ?? target.confirmedAt;
                  return (
                    <div style={{ wordBreak: "break-word" }}>
                      <Space size={4} wrap style={{ marginBottom: 4 }}>
                        {diff !== null && (
                          diff === 0 ? (
                            <Tag color="green" icon={<CheckCircleOutlined />}>Khớp 100%</Tag>
                          ) : (
                            <Tag color="orange" icon={<WarningOutlined />} style={{ fontWeight: 600 }}>
                              Lệch {diff > 0 ? `+${Number(diff.toFixed(3))}` : Number(diff.toFixed(3))} {uom}
                            </Tag>
                          )
                        )}
                        {target.status === "CONFIRMED" ? (
                          <Tag color="green">Đã đối soát</Tag>
                        ) : (
                          <Tag color="gold">Chờ đối soát</Tag>
                        )}
                      </Space>
                      {target.status === "CONFIRMED" && signer && (
                        <div style={{ fontSize: 12 }}>
                          <Typography.Text type="secondary">Duyệt: {signer}</Typography.Text>
                        </div>
                      )}
                      {target.status === "CONFIRMED" && at && (
                        <div style={{ fontSize: 12 }}>
                          <Typography.Text type="secondary">
                            <DateTimeText value={at} />
                          </Typography.Text>
                        </div>
                      )}
                      {target.reconcileNote && (
                        <div style={{ fontSize: 12 }}>
                          <Typography.Text type="secondary">Ghi chú: {target.reconcileNote}</Typography.Text>
                        </div>
                      )}
                    </div>
                  );
                },
              },
              ...(editable && canRecord
                ? [
                    {
                      title: "Thao tác",
                      width: "14%",
                      render: (_: unknown, pair: { request?: VolumeRecord; actual?: VolumeRecord }) => {
                        const target = pair.actual ?? pair.request;
                        if (!target) return null;
                        return (
                          <Space size={4} wrap>
                            <Button
                              size="small"
                              icon={<EditOutlined />}
                              onClick={() => openEditRecord(target)}
                            >
                              Sửa
                            </Button>
                            <Popconfirm
                              title="Xóa bản ghi sản lượng?"
                              description={
                                pair.actual && pair.request
                                  ? "Thao tác này sẽ xóa bản ghi thực tế (Lần 2); bản ghi yêu cầu (Lần 1) vẫn được giữ lại để ghi nhận lại."
                                  : "Bản ghi sẽ bị xóa khỏi kỳ sản lượng hiện tại."
                              }
                              okText="Xóa"
                              cancelText="Hủy"
                              okButtonProps={{ danger: true, loading: deleteRecordMutation.isPending }}
                              onConfirm={() => void doDeleteRecord(target.id)}
                            >
                              <Button size="small" danger icon={<DeleteOutlined />}>
                                Xóa
                              </Button>
                            </Popconfirm>
                          </Space>
                        );
                      },
                    },
                  ]
                : []),
            ]}
          />
        )}
      </Card>
      <Card size="small" title="Tổng hợp sản lượng (Tính cước theo SL thực tế)" loading={summary.isLoading} style={{ marginTop: 16 }}>
        {summary.isError && <Alert type="error" showIcon title={errorMessage(summary.error)} />}
        {!summary.isError && <Table
          rowKey={(row) => `${row.serviceCode}:${row.uom}`}
          size="small"
          pagination={false}
          scroll={{ x: "max-content" }}
          dataSource={summary.data?.services ?? []}
          columns={[
            { title: "Dịch vụ", dataIndex: "serviceCode" },
            { title: "ĐVT", dataIndex: "uom" },
            { title: "Tổng", dataIndex: "total" },
          ]}
        />}
      </Card>
      {canImport && editable && (
        <Card size="small" title="Nhập sản lượng từ CSV / Excel" style={{ marginTop: 16 }}>
          <Space direction="vertical" style={{ width: "100%" }}>
            <Typography.Text type="secondary">
              Chọn tệp .csv hoặc .xlsx tối đa 10 MB. Hệ thống kiểm tra toàn bộ dữ liệu trước; chỉ đợt hợp lệ mới được ghi vào kỳ.
              Các dòng nhập sẽ ở trạng thái chờ đối soát.
            </Typography.Text>
            <Upload
              accept=".csv,.xlsx"
              maxCount={1}
              showUploadList={false}
              disabled={uploadImport.isPending}
              beforeUpload={(file) => {
                void uploadImportFile(file);
                return false;
              }}
            >
              <Button icon={<FileExcelOutlined />} loading={uploadImport.isPending}>Chọn tệp CSV / Excel</Button>
            </Upload>
            {importBatch && (
              <Card size="small" type="inner" title={`Đợt nhập: ${importBatch.fileName}`}>
                <Space direction="vertical" style={{ width: "100%" }}>
                  <Typography.Text>
                    Trạng thái:{" "}
                    <Tag
                      color={
                        importBatch.status === "VALIDATED" || importBatch.status === "COMMITTED"
                          ? "green"
                          : importBatch.status === "FAILED"
                            ? "error"
                            : "default"
                      }
                    >
                      {importBatch.status === "VALIDATED"
                        ? "Hợp lệ"
                        : importBatch.status === "FAILED"
                          ? "Thất bại"
                          : importBatch.status === "COMMITTED"
                            ? "Đã ghi vào kỳ"
                            : importBatch.status === "DISCARDED"
                              ? "Đã hủy"
                              : importBatch.status}
                    </Tag>
                    · {importBatch.totalRows} dòng · {importBatch.errorRows} lỗi
                  </Typography.Text>
                  {importBatch.errors.length > 0 && (
                    <Table
                      size="small"
                      rowKey={(error, idx) => `${error.row}:${error.column ?? error.field ?? ""}:${idx}`}
                      pagination={{ pageSize: 5 }}
                      scroll={{ x: "max-content" }}
                      dataSource={importBatch.errors}
                      columns={[
                        { title: "Dòng", dataIndex: "row", width: 70 },
                        {
                          title: "Cột",
                          key: "col",
                          width: 140,
                          render: (_, err) => {
                            const col = err.column ?? err.field ?? "";
                            const labels: Record<string, string> = {
                              serviceCode: "Mã dịch vụ",
                              occurredOn: "Ngày phát sinh",
                              quantity: "Số lượng",
                              customerReportedQuantity: "SL KH báo",
                              uom: "Đơn vị tính",
                              reference: "Số tham chiếu",
                              note: "Ghi chú",
                            };
                            return labels[col] ?? (col || "—");
                          },
                        },
                        { title: "Mã lỗi", dataIndex: "code", width: 185 },
                        { title: "Chi tiết", dataIndex: "message" },
                      ]}
                    />
                  )}
                  <Space>
                    {importBatch.status === "VALIDATED" && (
                      <Button type="primary" loading={commitImport.isPending} onClick={() => void commitImportBatch()}>
                        Ghi các dòng hợp lệ vào kỳ
                      </Button>
                    )}
                    {importBatch.status === "VALIDATED" || importBatch.status === "FAILED" ? (
                      <Button danger loading={discardImport.isPending} onClick={() => void discardImportBatch()}>
                        Hủy đợt nhập
                      </Button>
                    ) : null}
                  </Space>
                </Space>
              </Card>
            )}
          </Space>
        </Card>
      )}
      {canHold && (
        <Card size="small" title="Giữ kỳ cho bảng thanh toán (Bộ phận Kế toán / Billing)" style={{ marginTop: 16 }}>
          <Form form={holdForm} layout="inline" onFinish={submitHold}>
            <Form.Item name="sheetId" label="Mã bảng thanh toán" rules={[{ required: true, message: "Nhập mã bảng thanh toán" }]}>
              <Input placeholder="UUID bảng thanh toán" style={{ width: "100%", maxWidth: 320 }} />
            </Form.Item>
            <Button type="primary" htmlType="submit" loading={acquireHold.isPending} disabled={data.status !== "LOCKED"}>
              Giữ kỳ
            </Button>
            {data.status !== "LOCKED" && <Typography.Text type="secondary" style={{ marginLeft: 8 }}>Chỉ giữ được kỳ đã khóa.</Typography.Text>}
          </Form>
        </Card>
      )}
      {canRecord && editable && (
        <Card size="small" id="volume-record-form-card" title="Thêm bản ghi sản lượng mới (Quy trình 2 bước liên kết)" style={{ marginTop: 16 }}>
          <Form
            form={recordForm}
            layout="vertical"
            initialValues={{
              recordKind: "REQUEST",
              source: "MANUAL",
              quantity: 1,
              occurredOn: dayjs(data.periodFrom),
            }}
            onFinish={submitRecord}
          >
            <Row gutter={12}>
              <Col xs={24} md={selectedRecordKind === "ACTUAL" ? 12 : 24}>
                <Form.Item name="recordKind" label="Bước ghi nhận" rules={[{ required: true }]}>
                  <Select
                    options={[
                      { value: "REQUEST", label: "Bước 1: Ghi nhận sản lượng khách hàng yêu cầu (Chờ thực hiện)" },
                      { value: "ACTUAL", label: "Bước 2: Ghi nhận sản lượng thực tế đã thực hiện" },
                    ]}
                    onChange={(kind) => {
                      if (kind === "REQUEST") {
                        recordForm.setFieldValue("parentRecordId", undefined);
                      }
                    }}
                  />
                </Form.Item>
              </Col>
              {selectedRecordKind === "ACTUAL" && (
                <Col xs={24} md={12}>
                  <Form.Item
                    name="parentRecordId"
                    label="Liên kết bản ghi yêu cầu của KH (tùy chọn)"
                    tooltip="Chọn bản ghi yêu cầu tương ứng để liên kết 2 bản ghi trong nhật ký đối soát"
                  >
                    <Select
                      allowClear
                      showSearch
                      optionFilterProp="label"
                      placeholder="Chọn bản ghi Yêu cầu KH chưa thực hiện"
                      options={unlinkedRequestRecords.map((req) => ({
                        value: req.id,
                        label: `${pairCodeByRecordId.get(req.id) ?? ""} · ${req.serviceCode} · ${req.occurredOn} · Yêu cầu: ${Number(req.quantity)} ${req.uom}`,
                      }))}
                      onChange={(parentId) => {
                        const req = parentId ? recordById.get(parentId) : undefined;
                        if (req) {
                          recordForm.setFieldsValue({
                            serviceCode: req.serviceCode,
                            uom: req.uom,
                            occurredOn: dayjs(req.occurredOn),
                            quantity: Number(req.quantity),
                          });
                        }
                      }}
                    />
                  </Form.Item>
                </Col>
              )}
              <Col xs={24} md={8}>
                <Form.Item name="serviceCode" label="Mã dịch vụ" rules={[{ required: true, message: "Chọn mã dịch vụ" }]}>
                  <Select
                    showSearch
                    loading={contractQuery.isLoading}
                    optionFilterProp="label"
                    options={contractServices.map((option) => ({
                      value: option.value,
                      label: `${option.name} (${option.value})`,
                    }))}
                    placeholder={contractQuery.isLoading ? "Đang tải dịch vụ hợp đồng..." : "Chọn dịch vụ"}
                    onChange={(value) => {
                      const option = contractServices.find((item) => item.value === value);
                      if (option) recordForm.setFieldValue("uom", option.uom);
                    }}
                  />
                </Form.Item>
              </Col>
              <Col xs={24} md={8}>
                <Form.Item
                  name="occurredOn"
                  label="Ngày phát sinh"
                  tooltip={`Trong kỳ từ ${data.periodFrom} đến ${data.periodTo}`}
                  rules={[{ required: true, message: "Chọn ngày trong kỳ" }]}
                >
                  <DatePicker
                    style={{ width: "100%" }}
                    minDate={dayjs(data.periodFrom)}
                    maxDate={dayjs(data.periodTo)}
                    defaultPickerValue={dayjs(data.periodFrom)}
                    format="YYYY-MM-DD"
                  />
                </Form.Item>
              </Col>
              <Col xs={24} md={8}>
                <Form.Item
                  name="quantity"
                  label="Số lượng"
                  tooltip={
                    requireInteger
                      ? `${currentService?.hint ? `${currentService.hint} · ` : ""}Bắt buộc số nguyên dương (1, 2, 3...)`
                      : currentService?.hint
                  }
                  rules={[
                    {
                      required: true,
                      type: "number",
                      min: requireInteger ? 1 : 0.001,
                      message: requireInteger ? "Nhập số nguyên >= 1" : "Nhập số lượng > 0",
                    },
                    {
                      validator: (_, value) => {
                        if (requireInteger && value !== undefined && value !== null && !Number.isInteger(Number(value))) {
                          return Promise.reject(new Error(`Đơn vị ${currentService?.uom} chỉ cho phép nhập số nguyên dương`));
                        }
                        return Promise.resolve();
                      },
                    },
                  ]}
                >
                  <InputNumber
                    style={{ width: "100%" }}
                    min={requireInteger ? 1 : 0.001}
                    step={requireInteger ? 1 : 0.5}
                    precision={requireInteger ? undefined : 3}
                    placeholder={requireInteger ? "Nhập số nguyên (1, 2, 3...)" : "Nhập số lượng thực tế tại cảng"}
                    addonAfter={currentService?.uom}
                  />
                </Form.Item>
              </Col>
              <Col xs={24} md={8}>
                <Form.Item name="uom" label="Đơn vị tính (UOM)" rules={[{ required: true, message: "Chọn dịch vụ để lấy UOM" }]}>
                  <Input readOnly placeholder="Tự động theo dịch vụ" />
                </Form.Item>
              </Col>
              <Col xs={24} md={8}>
                <Form.Item name="source" label="Nguồn phát sinh">
                  <Select
                    options={[
                      { value: "MANUAL", label: "Nhập thủ công (MANUAL)" },
                      { value: "API", label: "Hệ thống tự động (API)" },
                    ]}
                  />
                </Form.Item>
              </Col>
              <Col xs={24} md={8}>
                <Form.Item
                  name="reference"
                  label="Số tham chiếu (tùy chọn)"
                  tooltip="Số vận đơn (B/L), số container hoặc mã phiếu EIR ngoài cổng bãi để tiện đối soát"
                >
                  <Input placeholder="Ví dụ: EIR-0012, MSKU123456" />
                </Form.Item>
              </Col>
              <Col xs={24}>
                <Form.Item name="note" label="Ghi chú nghiệp vụ (tùy chọn)">
                  <Input.TextArea rows={2} placeholder="Nhập ghi chú hoặc nguyên nhân nếu có" />
                </Form.Item>
              </Col>
            </Row>
            <Button type="primary" htmlType="submit" icon={<PlusOutlined />} loading={batch.isPending}>
              Lưu bản ghi
            </Button>
          </Form>
        </Card>
      )}
      <Modal
        open={reconcileOpen}
        title={`Xác nhận đối soát (${pendingRecords.length} bản ghi chờ duyệt)`}
        okText="Xác nhận đối soát"
        cancelText="Hủy"
        okButtonProps={{ loading: confirm.isPending }}
        onCancel={() => setReconcileOpen(false)}
        onOk={() => void confirmPending()}
      >
        <Typography.Paragraph>
          Hệ thống sẽ chuyển trạng thái các bản ghi chờ đối soát sang <strong>Đã xác nhận</strong> và ghi nhận nhật ký đối chiếu 2 bên (Yêu cầu KH ↔ Thực tế) vào Audit Log.
        </Typography.Paragraph>
        <Input.TextArea
          rows={3}
          value={reconcileNote}
          onChange={(e) => setReconcileNote(e.target.value)}
          placeholder="Ghi chú đối soát / lý do chênh lệch nếu có (tùy chọn)..."
        />
      </Modal>
      <Modal
        open={reasonOpen}
        title="Lý do mở lại kỳ"
        okText="Mở lại"
        cancelText="Hủy"
        okButtonProps={{ loading: reopen.isPending }}
        onCancel={() => setReasonOpen(false)}
        onOk={() => {
          const reason = (document.querySelector("#volume-reopen-reason") as HTMLTextAreaElement | null)?.value.trim() ?? "";
          if (reason.length < 10) {
            message.error("Lý do phải có ít nhất 10 ký tự.");
            return;
          }
          void doReopen(reason);
        }}
      >
        <Input.TextArea id="volume-reopen-reason" rows={4} placeholder="Nhập lý do nghiệp vụ..." />
        {errorCodeOf(reopen.error) === "VOL_PERIOD_HELD_BY_BILLING" && (
          <Typography.Text type="danger">Kỳ đang bị Billing Hold nên không thể mở lại.</Typography.Text>
        )}
      </Modal>
      <Modal
        open={editingRecord !== null}
        title={
          editingRecord?.recordKind === "REQUEST"
            ? "Chỉnh sửa sản lượng (Lần 1 · Yêu cầu KH)"
            : "Chỉnh sửa sản lượng (Lần 2 · Thực tế)"
        }
        okText="Lưu thay đổi"
        cancelText="Hủy"
        confirmLoading={updateRecordMutation.isPending}
        onCancel={() => setEditingRecord(null)}
        onOk={() => void doSaveEditRecord()}
        destroyOnHidden
      >
        {editingRecord?.status === "CONFIRMED" && (
          <Alert
            type="warning"
            showIcon
            style={{ marginBottom: 12 }}
            title="Nếu thay đổi số lượng, ngày hoặc dịch vụ, bản ghi sẽ tự động quay về trạng thái Chờ đối soát để xác nhận lại."
          />
        )}
        <Form form={editForm} layout="vertical">
          <Form.Item
            name="serviceCode"
            label="Dịch vụ"
            rules={[{ required: true, message: "Vui lòng chọn dịch vụ" }]}
          >
            <Select
              disabled={editingRecord?.recordKind === "ACTUAL" && Boolean(editingRecord?.parentRecordId)}
              options={contractServices.map((s) => ({
                value: s.value,
                label: `${s.value} — ${s.name} (${s.uom})`,
              }))}
            />
          </Form.Item>
          <Form.Item
            name="occurredOn"
            label="Ngày phát sinh"
            rules={[{ required: true, message: "Vui lòng chọn ngày phát sinh" }]}
          >
            <DatePicker
              format="DD/MM/YYYY"
              style={{ width: "100%" }}
              disabledDate={(current) =>
                Boolean(current && (current.isBefore(dayjs(data.periodFrom), "day") || current.isAfter(dayjs(data.periodTo), "day")))
              }
            />
          </Form.Item>
          <Form.Item
            name="quantity"
            label={`Số lượng (${editService?.uom ?? editingRecord?.uom ?? ""})`}
            rules={[
              {
                required: true,
                type: "number",
                min: editRequireInteger ? 1 : 0.001,
                message: editRequireInteger ? "Vui lòng nhập số nguyên >= 1" : "Vui lòng nhập số lượng > 0",
              },
              {
                validator: (_, value) => {
                  if (editRequireInteger && value !== undefined && value !== null && !Number.isInteger(Number(value))) {
                    return Promise.reject(new Error("Đơn vị tính này chỉ cho phép nhập số nguyên dương"));
                  }
                  return Promise.resolve();
                },
              },
            ]}
          >
            <InputNumber
              min={editRequireInteger ? 1 : 0.001}
              step={editRequireInteger ? 1 : 0.5}
              precision={editRequireInteger ? undefined : 3}
              style={{ width: "100%" }}
            />
          </Form.Item>
          <Form.Item name="note" label="Ghi chú">
            <Input.TextArea rows={2} placeholder="Ghi chú lý do điều chỉnh (tùy chọn)..." />
          </Form.Item>
        </Form>
      </Modal>
      <OtpSigningModal
        open={otpAction !== null}
        documentType="VOLUME_PERIOD"
        documentId={data.id}
        documentNumber={
          contractQuery.data
            ? `${contractQuery.data.number} (${data.periodFrom} - ${data.periodTo})`
            : `${data.periodFrom} - ${data.periodTo}`
        }
        title={
          otpAction === "lock"
            ? "Xác thực OTP để Khóa & Ký chốt kỳ sản lượng"
            : "Xác thực OTP để Ký xác nhận số liệu sản lượng"
        }
        description={
          otpAction === "lock"
            ? "Sau khi xác thực OTP và khóa kỳ, dữ liệu sản lượng sẽ bị cố định kèm chữ ký xác nhận trách nhiệm của bạn."
            : "Xác thực bằng mã OTP 6 số gửi về điện thoại để ghi nhận chữ ký xác nhận trách nhiệm lên Biên bản Sản lượng."
        }
        confirmLabel={otpAction === "lock" ? "Xác nhận OTP & Khóa kỳ" : "Xác nhận OTP & Ký"}
        onCancel={() => setOtpAction(null)}
        onVerified={async (challengeId) => {
          try {
            if (otpAction === "lock") {
              await lock.mutateAsync(challengeId);
              lock.resetKey();
              message.success("Đã xác thực OTP và khóa kỳ sản lượng.");
            } else {
              await signPeriodMutation.mutateAsync({ otpChallengeId: challengeId });
              signPeriodMutation.resetKey();
              message.success("Đã xác thực OTP và ký xác nhận chịu trách nhiệm số liệu sản lượng.");
            }
            setOtpAction(null);
          } catch (error) {
            message.error(errorMessage(error));
          }
        }}
      />
    </>
  );
}
